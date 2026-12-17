namespace HireFlow.Identity.Application.Interfaces;

public interface INotificationClient
{
    /// <summary>Returns whether the email was handed to a mail server.</summary>
    Task<bool> SendOtpEmailAsync(
        string email,
        string purpose,
        string otp,
        DateTimeOffset expiresAtUtc,
        CancellationToken cancellationToken = default);
}
