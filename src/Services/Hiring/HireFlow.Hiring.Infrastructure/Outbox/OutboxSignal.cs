using HireFlow.Hiring.Domain.Entities;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace HireFlow.Hiring.Infrastructure.Outbox;

/// <summary>
/// Wakes the dispatcher when an outbox message is saved, so it does not have to poll the database.
/// Constant polling would keep a serverless PostgreSQL database from ever suspending.
/// </summary>
public sealed class OutboxSignal : SaveChangesInterceptor
{
    private readonly SemaphoreSlim _signal = new(0, 1);

    public Task WaitAsync(TimeSpan timeout, CancellationToken cancellationToken) => _signal.WaitAsync(timeout, cancellationToken);

    public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        if (eventData.Context?.ChangeTracker.Entries<OutboxMessage>().Any(e => e.Entity.AttemptCount == 0) == true)
        {
            try
            {
                _signal.Release();
            }
            catch (SemaphoreFullException)
            {
                // A wake-up is already pending
            }
        }

        return base.SavedChangesAsync(eventData, result, cancellationToken);
    }
}
