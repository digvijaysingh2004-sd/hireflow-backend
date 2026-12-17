using System.Net;
using System.Text.Json;
using BuildingBlocks.Infrastructure.Email;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace HireFlow.Notification.UnitTests;

public class EmailSenderTests
{
    private static IConfiguration Config(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.ToDictionary(v => v.Key, v => (string?)v.Value)).Build();

    [Theory]
    [InlineData("", typeof(SmtpEmailSender))]
    [InlineData("key", typeof(BrevoEmailSender))]
    public void Registration_UsesBrevoOnlyWhenKeyIsSet(string apiKey, Type expected)
    {
        var configuration = Config(("Brevo:ApiKey", apiKey));
        using var provider = new ServiceCollection().AddLogging().AddSingleton(configuration).AddEmailSender(configuration).BuildServiceProvider();

        provider.GetRequiredService<IEmailSender>().Should().BeOfType(expected);
    }

    [Fact]
    public async Task Brevo_SendsExpectedRequest_AndSkipsEmptySenderEmail()
    {
        var handler = new StubHandler(HttpStatusCode.Created, "{\"messageId\":\"1\"}");
        var sender = new BrevoEmailSender(new HttpClient(handler),
            Config(("Brevo:ApiKey", "key"), ("Smtp:SenderEmail", ""), ("Smtp:Username", "team@example.com")), NullLogger<BrevoEmailSender>.Instance);

        var (success, error) = await sender.SendEmailAsync("asha@example.com", "Code", "<b>123456</b>");

        success.Should().BeTrue();
        error.Should().BeNull();
        handler.Uri.Should().Be("https://api.brevo.com/v3/smtp/email");
        handler.ApiKey.Should().Be("key");
        var body = JsonDocument.Parse(handler.Body!).RootElement;
        body.GetProperty("sender").GetProperty("email").GetString().Should().Be("team@example.com");
        body.GetProperty("to")[0].GetProperty("email").GetString().Should().Be("asha@example.com");
        body.GetProperty("subject").GetString().Should().Be("Code");
        body.GetProperty("htmlContent").GetString().Should().Be("<b>123456</b>");
    }

    [Fact]
    public async Task Brevo_ReportsRejection()
    {
        var sender = new BrevoEmailSender(new HttpClient(new StubHandler(HttpStatusCode.Unauthorized, "Key not found")),
            Config(("Brevo:ApiKey", "bad")), NullLogger<BrevoEmailSender>.Instance);

        var (success, error) = await sender.SendEmailAsync("asha@example.com", "Code", "body");

        success.Should().BeFalse();
        error.Should().Contain("401").And.Contain("Key not found");
    }

    [Fact]
    public async Task Smtp_GivesUp_WhenServerNeverAnswers()
    {
        // Accepts the connection but never sends an SMTP greeting
        var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var sender = new SmtpEmailSender(Config(("Smtp:Host", "127.0.0.1"), ("Smtp:Port", port.ToString())), NullLogger<SmtpEmailSender>.Instance);

            var (success, error) = await sender.SendEmailAsync("asha@example.com", "Code", "body").WaitAsync(TimeSpan.FromSeconds(25));

            success.Should().BeFalse();
            error.Should().Contain("did not respond");
        }
        finally
        {
            listener.Stop();
        }
    }

    private sealed class StubHandler(HttpStatusCode status, string response) : HttpMessageHandler
    {
        public string? Uri { get; private set; }
        public string? ApiKey { get; private set; }
        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Uri = request.RequestUri!.ToString();
            ApiKey = request.Headers.GetValues("api-key").Single();
            Body = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(status) { Content = new StringContent(response) };
        }
    }
}
