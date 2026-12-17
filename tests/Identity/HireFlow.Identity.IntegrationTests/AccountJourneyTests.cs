using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using FluentAssertions;
using HireFlow.Identity.Application.DTOs;
using HireFlow.Identity.Application.Interfaces;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace HireFlow.Identity.IntegrationTests;

public class AccountJourneyTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;
    private readonly RecordingNotificationClient _codes = new();

    public AccountJourneyTests(WebApplicationFactory<Program> factory)
    {
        _factory = factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("EF_PROVIDER", "InMemory");
            builder.UseSetting("Redis:ConnectionString", "");
            builder.ConfigureTestServices(services => services.AddSingleton<INotificationClient>(_codes));
        });
    }

    [Fact]
    public async Task Candidate_RegistersVerifiesLogsInAndResetsPassword()
    {
        var client = _factory.CreateClient();
        var email = $"journey_{Guid.NewGuid():N}@example.com";

        await PostAsync(client, "register", new { email, password = "SecurePass123!", firstName = "Asha", lastName = "Sharma", role = "Candidate" }, HttpStatusCode.Created);
        await PostAsync(client, "verify-email", new { email, otp = _codes.Last });
        var login = await PostAsync(client, "login", new { email, password = "SecurePass123!" });
        var tokens = await login.Content.ReadFromJsonAsync<AuthResponse>();

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokens!.AccessToken);
        (await client.GetAsync("/api/v1/auth/me")).StatusCode.Should().Be(HttpStatusCode.OK);

        await PostAsync(client, "forgot-password", new { email });
        await PostAsync(client, "reset-password", new { email, otp = _codes.Last, newPassword = "EvenBetter456!" });
        await PostAsync(client, "login", new { email, password = "SecurePass123!" }, HttpStatusCode.Unauthorized);
        await PostAsync(client, "login", new { email, password = "EvenBetter456!" });
    }

    [Fact]
    public async Task ForgotPassword_IsLimitedPerEmail()
    {
        var client = _factory.CreateClient();
        for (var i = 0; i < 5; i++) await PostAsync(client, "forgot-password", new { email = "victim@example.com" });

        await PostAsync(client, "forgot-password", new { email = " VICTIM@example.com" }, HttpStatusCode.TooManyRequests);
        await PostAsync(client, "forgot-password", new { email = "other@example.com" });
    }

    [Fact]
    public async Task ForgotPassword_ChangingForwardedHeader_DoesNotAvoidTheLimit()
    {
        var client = _factory.CreateClient();
        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 11; i++)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/forgot-password") { Content = JsonContent.Create(new { email = $"user{i}@example.com" }) };
            request.Headers.Add("X-Forwarded-For", $"198.51.100.{i}");
            statuses.Add((await client.SendAsync(request)).StatusCode);
        }

        statuses.Take(10).Should().OnlyContain(s => s == HttpStatusCode.OK);
        statuses.Last().Should().Be(HttpStatusCode.TooManyRequests);
    }

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string endpoint, object body, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var response = await client.PostAsJsonAsync($"/api/v1/auth/{endpoint}", body);
        response.StatusCode.Should().Be(expected, "{0} returned {1}", endpoint, await response.Content.ReadAsStringAsync());
        return response;
    }

    private sealed class RecordingNotificationClient : INotificationClient
    {
        public string Last { get; private set; } = "";

        public Task<bool> SendOtpEmailAsync(string email, string purpose, string otp, DateTimeOffset expiresAtUtc, CancellationToken cancellationToken = default)
        {
            Last = otp;
            return Task.FromResult(true);
        }
    }
}
