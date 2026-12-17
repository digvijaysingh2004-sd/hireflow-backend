using System.Net;
using System.Net.Http.Json;
using System.Net.Mail;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace BuildingBlocks.Infrastructure.Email;

public interface IEmailSender
{
    /// <summary>Sends an HTML email. Reports delivery problems in the result instead of throwing.</summary>
    Task<(bool Success, string? ErrorMessage)> SendEmailAsync(string toEmail, string subject, string body, CancellationToken cancellationToken = default);
}

public static class EmailRegistration
{
    /// <summary>
    /// Sends through Brevo's HTTPS API when Brevo:ApiKey is set, otherwise through SMTP.
    /// Hosts such as Render's free plan block the SMTP ports, so SMTP cannot work there.
    /// </summary>
    public static IServiceCollection AddEmailSender(this IServiceCollection services, IConfiguration configuration)
    {
        if (string.IsNullOrWhiteSpace(configuration["Brevo:ApiKey"]))
        {
            services.AddTransient<IEmailSender, SmtpEmailSender>();
        }
        else
        {
            services.AddHttpClient<IEmailSender, BrevoEmailSender>(client => client.Timeout = TimeSpan.FromSeconds(15));
        }

        return services;
    }

    // Unset values are empty strings in appsettings.json, so they must be skipped like missing ones
    internal static string? FirstValue(this IConfiguration configuration, params string[] keys) =>
        keys.Select(key => configuration[key]?.Trim()).FirstOrDefault(value => !string.IsNullOrEmpty(value));

    internal static (string Email, string Name) Sender(this IConfiguration configuration) => (
        configuration.FirstValue("Smtp:SenderEmail", "Smtp:FromAddress", "Smtp:Username") ?? "no-reply@hireflow.local",
        configuration.FirstValue("Smtp:SenderName", "Smtp:FromName") ?? "HireFlow");
}

public class BrevoEmailSender(HttpClient httpClient, IConfiguration configuration, ILogger<BrevoEmailSender> logger) : IEmailSender
{
    public async Task<(bool Success, string? ErrorMessage)> SendEmailAsync(string toEmail, string subject, string body, CancellationToken cancellationToken = default)
    {
        var sender = configuration.Sender();
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.brevo.com/v3/smtp/email")
            {
                Content = JsonContent.Create(new
                {
                    sender = new { name = sender.Name, email = sender.Email },
                    to = new[] { new { email = toEmail.Trim() } },
                    subject,
                    htmlContent = body
                })
            };
            request.Headers.Add("api-key", configuration["Brevo:ApiKey"]!.Trim());

            using var response = await httpClient.SendAsync(request, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                logger.LogInformation("Email sent via Brevo to {ToEmail}", toEmail);
                return (true, null);
            }

            var details = await response.Content.ReadAsStringAsync(cancellationToken);
            var error = $"Brevo returned {(int)response.StatusCode}: {(details.Length > 500 ? details[..500] : details)}";
            logger.LogError("Failed to send email to {ToEmail}. {Error}", toEmail, error);
            return (false, error);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to send email to {ToEmail} via Brevo", toEmail);
            return (false, ex.Message);
        }
    }
}

public class SmtpEmailSender(IConfiguration configuration, ILogger<SmtpEmailSender> logger) : IEmailSender
{
    private static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(15);

    public async Task<(bool Success, string? ErrorMessage)> SendEmailAsync(string toEmail, string subject, string body, CancellationToken cancellationToken = default)
    {
        var host = configuration.FirstValue("Smtp:Host") ?? "localhost";
        var port = int.TryParse(configuration["Smtp:Port"], out var p) ? p : 587;
        var sender = configuration.Sender();
        var username = configuration.FirstValue("Smtp:Username");
        var password = configuration.FirstValue("Smtp:Password");
        var enableSsl = configuration.GetValue<bool?>("Smtp:EnableSsl") ?? (port == 587 || port == 465 || host.Contains("gmail.com"));

        // SmtpClient.Timeout does not apply to SendMailAsync, so a blocked port would hang for minutes
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(SendTimeout);

        try
        {
            using var client = new SmtpClient(host, port) { EnableSsl = enableSsl };
            if (username != null && password != null)
            {
                client.UseDefaultCredentials = false;
                client.Credentials = new NetworkCredential(username, password);
            }

            using var message = new MailMessage
            {
                From = new MailAddress(sender.Email, sender.Name),
                Subject = subject,
                Body = body,
                IsBodyHtml = true
            };
            message.To.Add(toEmail);

            await client.SendMailAsync(message, timeout.Token);
            logger.LogInformation("Email sent via SMTP ({Host}) to {ToEmail}", host, toEmail);
            return (true, null);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            var error = $"{host}:{port} did not respond within {SendTimeout.TotalSeconds:0} seconds. The host may block SMTP ports; set Brevo:ApiKey to send over HTTPS.";
            logger.LogError(ex, "Failed to send email to {ToEmail}. {Error}", toEmail, error);
            return (false, error);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to send email to {ToEmail} via {Host}:{Port}", toEmail, host, port);
            return (false, ex.Message);
        }
    }
}
