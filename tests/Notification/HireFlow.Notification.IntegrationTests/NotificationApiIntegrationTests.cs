using System.Net;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace HireFlow.Notification.IntegrationTests;

public class NotificationApiIntegrationTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;

    public NotificationApiIntegrationTests(WebApplicationFactory<Program> factory)
    {
        _factory = factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("EF_PROVIDER", "InMemory");
            // appsettings.Development.json can point at real services, which tests must not use
            builder.UseSetting("Redis:ConnectionString", "");
            builder.UseSetting("Smtp:Username", "");
            builder.UseSetting("Brevo:ApiKey", "");
        });
    }

    [Fact]
    public async Task LiveHealthEndpoint_Returns200Ok()
    {
        var client = _factory.CreateClient();

        var response = await client.GetAsync("/health/live");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData("Development", "shared-key", null, HttpStatusCode.Unauthorized)]
    [InlineData("Development", "shared-key", "wrong-key", HttpStatusCode.Unauthorized)]
    [InlineData("Development", "shared-key", "shared-key", HttpStatusCode.OK)]
    [InlineData("Development", "", null, HttpStatusCode.OK)]
    [InlineData("Production", "", null, HttpStatusCode.Unauthorized)]
    public async Task InternalEndpoints_RequireSharedKey(string environment, string configuredKey, string? sentKey, HttpStatusCode expected)
    {
        var client = _factory.WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(environment);
            builder.UseSetting("InternalApi:Key", configuredKey);
            builder.UseSetting("Jwt:SigningKey", new string('k', 40));
        }).CreateClient();
        if (sentKey != null) client.DefaultRequestHeaders.Add("X-Internal-Api-Key", sentKey);

        var response = await client.GetAsync("/api/v1/internal/outbox");

        response.StatusCode.Should().Be(expected);

        if (expected == HttpStatusCode.Unauthorized)
        {
            var emailResponse = await client.PostAsync("/api/v1/internal/notifications/email", null);
            emailResponse.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        }
    }

    [Fact]
    public async Task RootEndpoint_Returns200Ok()
    {
        var client = _factory.CreateClient();

        var response = await client.GetAsync("/");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }
}
