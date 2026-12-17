using System.Net.Http.Json;
using System.Text.Json;
using BuildingBlocks.Infrastructure.Email;
using HireFlow.Identity.Application.Interfaces;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace HireFlow.Identity.Infrastructure.Services;

public class NotificationClient : INotificationClient
{
    private readonly HttpClient _httpClient;
    private readonly IConfiguration _configuration;
    private readonly IEmailSender _emailSender;
    private readonly ILogger<NotificationClient> _logger;

    public NotificationClient(
        HttpClient httpClient,
        IConfiguration configuration,
        IEmailSender emailSender,
        ILogger<NotificationClient> logger)
    {
        _httpClient = httpClient;
        _configuration = configuration;
        _emailSender = emailSender;
        _logger = logger;
    }

    public async Task<bool> SendOtpEmailAsync(
        string email,
        string purpose,
        string otp,
        DateTimeOffset expiresAtUtc,
        CancellationToken cancellationToken = default)
    {
        var notificationBaseUrl = _configuration["Notification:BaseUrl"]
            ?? _configuration["NOTIFICATION_API_BASE_URL"]
            ?? "http://localhost:5289";

        try
        {
            var payload = new
            {
                recipientEmail = email,
                purpose = purpose,
                otp = otp,
                expiresAtUtc = expiresAtUtc
            };

            var endpoint = $"{notificationBaseUrl.TrimEnd('/')}/api/v1/internal/notifications/otp";
            _logger.LogInformation("Sending OTP notification to Notification Service at {Endpoint} for {Email}", endpoint, email);

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(5)); // fast timeout so the fallback still runs if Notification API is not running

            using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
            {
                Content = JsonContent.Create(payload)
            };

            var internalApiKey = _configuration["InternalApi:Key"];
            if (!string.IsNullOrWhiteSpace(internalApiKey))
            {
                request.Headers.Add("X-Internal-Api-Key", internalApiKey.Trim());
            }

            using var response = await _httpClient.SendAsync(request, cts.Token);
            if (response.IsSuccessStatusCode)
            {
                // The service also answers 202 when delivery failed, so check the reported status
                var body = await response.Content.ReadFromJsonAsync<JsonElement>(cts.Token);
                var deliveryStatus = body.GetProperty("data").GetProperty("status").GetString();
                if (deliveryStatus != "Failed")
                {
                    _logger.LogInformation("OTP notification accepted by Notification Service for {Email} with status {Status}", email, deliveryStatus);
                    return true;
                }

                _logger.LogWarning("Notification service could not deliver the OTP email. Sending it directly.");
            }
            else
            {
                var errorContent = await response.Content.ReadAsStringAsync(cancellationToken);
                _logger.LogWarning("Notification service returned status {StatusCode}: {Error}. Sending it directly.",
                    response.StatusCode, errorContent);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not reach Notification service at {BaseUrl} ({Message}). Sending it directly.",
                notificationBaseUrl, ex.Message);
        }

        return await SendDirectlyAsync(email, purpose, otp, expiresAtUtc, cancellationToken);
    }

    private async Task<bool> SendDirectlyAsync(
        string email,
        string purpose,
        string otp,
        DateTimeOffset expiresAtUtc,
        CancellationToken cancellationToken)
    {
        var subject = $"Your HireFlow Verification Code: {otp}";
        var body = $@"<html>
<body style='font-family: Arial, sans-serif; line-height: 1.6; color: #333;'>
  <div style='max-width: 600px; margin: 0 auto; padding: 20px; border: 1px solid #e2e8f0; border-radius: 8px;'>
    <h2 style='color: #2563eb;'>HireFlow Verification</h2>
    <p>Purpose: <strong>{purpose}</strong></p>
    <p>Your one-time verification code is:</p>
    <div style='font-size: 32px; font-weight: bold; letter-spacing: 4px; color: #1d4ed8; padding: 12px; background: #eff6ff; border-radius: 6px; text-align: center; margin: 16px 0;'>
      {otp}
    </div>
    <p>This code will expire at: <strong>{expiresAtUtc:yyyy-MM-dd HH:mm:ss} UTC</strong>.</p>
    <p style='color: #64748b; font-size: 13px;'>If you did not request this code, please ignore this email.</p>
  </div>
</body>
</html>";

        var (sent, error) = await _emailSender.SendEmailAsync(email, subject, body, cancellationToken);
        if (!sent)
        {
            _logger.LogError("The {Purpose} code for {Email} was not delivered by any route: {Error}", purpose, email, error);
        }

        return sent;
    }
}
