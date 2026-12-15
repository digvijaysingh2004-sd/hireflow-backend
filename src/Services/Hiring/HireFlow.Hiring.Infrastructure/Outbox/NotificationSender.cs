using System.Net.Http.Json;
using System.Text.Json;
using HireFlow.Hiring.Domain.Entities;
using Microsoft.Extensions.Configuration;

namespace HireFlow.Hiring.Infrastructure.Outbox;

public interface INotificationSender
{
    /// <summary>Sends the email, or throws if it was not delivered.</summary>
    Task SendAsync(OutboxMessage message, CancellationToken cancellationToken);
}

public class NotificationSender(HttpClient httpClient, IConfiguration configuration) : INotificationSender
{
    public async Task SendAsync(OutboxMessage message, CancellationToken cancellationToken)
    {
        var baseUrl = configuration["Notification:BaseUrl"] ?? "http://localhost:5289";
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl.TrimEnd('/')}/api/v1/internal/notifications/email")
        {
            Content = JsonContent.Create(new
            {
                eventId = message.Id,
                templateKey = message.TemplateKey,
                recipientEmail = message.RecipientEmail,
                payload = JsonSerializer.Deserialize<Dictionary<string, string>>(message.PayloadJson),
                // Notification sends each key once, so a retry after a lost response does not send a second email
                idempotencyKey = $"hiring-{message.Id}"
            })
        };

        var key = configuration["InternalApi:Key"];
        if (!string.IsNullOrWhiteSpace(key))
        {
            request.Headers.Add("X-Internal-Api-Key", key.Trim());
        }

        using var response = await httpClient.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();

        // Notification also answers 202 when the mail server rejected the email
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken);
        var status = body.GetProperty("data").GetProperty("status").GetString();
        if (status != "Sent")
        {
            throw new InvalidOperationException($"Notification service reported delivery status '{status}'.");
        }
    }
}
