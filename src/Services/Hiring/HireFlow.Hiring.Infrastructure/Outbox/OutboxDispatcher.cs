using HireFlow.Hiring.Domain.Entities;
using HireFlow.Hiring.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace HireFlow.Hiring.Infrastructure.Outbox;

/// <summary>
/// Sends queued emails in the background and retries failed ones with increasing delays.
/// </summary>
public class OutboxDispatcher(
    IServiceScopeFactory scopeFactory,
    OutboxSignal signal,
    ILogger<OutboxDispatcher> logger) : BackgroundService
{
    private const int BatchSize = 20;
    private static readonly TimeSpan MaxIdle = TimeSpan.FromHours(6);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            TimeSpan wait;
            try
            {
                var next = await DispatchDueAsync(stoppingToken);
                wait = next == null ? MaxIdle : next.Value - DateTimeOffset.UtcNow;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                // An exception that escapes would stop the whole service
                logger.LogError(ex, "Could not process the email outbox.");
                wait = TimeSpan.FromMinutes(5);
            }

            try
            {
                await signal.WaitAsync(wait < TimeSpan.Zero ? TimeSpan.Zero : wait > MaxIdle ? MaxIdle : wait, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>
    /// Sends the messages that are due. Returns when the next one is due, or null if none are waiting.
    /// </summary>
    public async Task<DateTimeOffset?> DispatchDueAsync(CancellationToken cancellationToken)
    {
        using var scope = scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<HiringDbContext>();
        var sender = scope.ServiceProvider.GetRequiredService<INotificationSender>();

        var waiting = context.OutboxMessages.Where(m => m.SentAtUtc == null && m.AttemptCount < OutboxMessage.MaxAttempts);
        var now = DateTimeOffset.UtcNow;
        var due = await waiting
            .Where(m => m.NextAttemptAtUtc <= now)
            .OrderBy(m => m.NextAttemptAtUtc)
            .Take(BatchSize)
            .ToListAsync(cancellationToken);

        foreach (var message in due)
        {
            // Claim the message first. If another instance claimed it, the concurrency check on AttemptCount fails.
            message.AttemptCount++;
            message.NextAttemptAtUtc = DateTimeOffset.UtcNow + RetryDelay(message.AttemptCount);
            try
            {
                await context.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateConcurrencyException)
            {
                context.Entry(message).State = EntityState.Detached;
                continue;
            }

            try
            {
                await sender.SendAsync(message, cancellationToken);
                message.SentAtUtc = DateTimeOffset.UtcNow;
                message.LastError = null;
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                message.LastError = ex.Message.Length > 1000 ? ex.Message[..1000] : ex.Message;
                var level = message.AttemptCount >= OutboxMessage.MaxAttempts ? LogLevel.Error : LogLevel.Warning;
                logger.Log(level, ex, "Email {MessageId} ({TemplateKey}) failed on attempt {Attempt} of {MaxAttempts}.",
                    message.Id, message.TemplateKey, message.AttemptCount, OutboxMessage.MaxAttempts);
            }

            await context.SaveChangesAsync(cancellationToken);
        }

        return await waiting.MinAsync(m => (DateTimeOffset?)m.NextAttemptAtUtc, cancellationToken);
    }

    // 1, 2, 4, 8... minutes, up to 6 hours
    private static TimeSpan RetryDelay(int attempt) => TimeSpan.FromMinutes(Math.Min(Math.Pow(2, attempt - 1), 360));
}
