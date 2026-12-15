namespace HireFlow.Hiring.Domain.Entities;

/// <summary>
/// An email to send through the Notification service. It is saved in the same transaction as the change it reports,
/// so it is neither lost when Notification is down nor sent for a change that was rolled back.
/// </summary>
public class OutboxMessage
{
    public const int MaxAttempts = 10;

    public Guid Id { get; set; } = Guid.NewGuid();
    public string TemplateKey { get; set; } = string.Empty;
    public string RecipientEmail { get; set; } = string.Empty;
    public string PayloadJson { get; set; } = "{}";
    public int AttemptCount { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset NextAttemptAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? SentAtUtc { get; set; }
    public string? LastError { get; set; }
}
