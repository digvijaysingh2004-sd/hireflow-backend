using System.Collections.Concurrent;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using BuildingBlocks.Infrastructure.Security;
using FluentAssertions;
using HireFlow.Hiring.Application.DTOs;
using HireFlow.Hiring.Application.Interfaces;
using HireFlow.Hiring.Domain.Entities;
using HireFlow.Hiring.Infrastructure.Outbox;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace HireFlow.Hiring.IntegrationTests;

/// <summary>
/// Runs the whole hiring process over HTTP, the way the frontend does.
/// </summary>
public class HiringJourneyTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;
    private readonly RecordingSender _emails = new();

    public HiringJourneyTests(WebApplicationFactory<Program> factory)
    {
        _factory = factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("EF_PROVIDER", "InMemory");
            builder.UseSetting("Redis:ConnectionString", "");
            builder.ConfigureTestServices(services => services.AddSingleton<INotificationSender>(_emails));
        });
    }

    [Fact]
    public async Task CandidateAndRecruiter_CompleteTheHiringProcess()
    {
        var recruiter = CreateClient("Recruiter", "recruiter@example.com", "Rita", "Recruiter");
        var candidate = CreateClient("Candidate", "asha@example.com", "Asha", "Sharma");
        var visitor = _factory.CreateClient();

        // A draft is hidden until it is published
        var jobId = await CreateJobAsync(recruiter);
        (await visitor.GetAsync($"/api/v1/jobs/{jobId}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await candidate.GetAsync($"/api/v1/jobs/{jobId}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await recruiter.GetAsync($"/api/v1/jobs/{jobId}")).StatusCode.Should().Be(HttpStatusCode.OK);
        await PatchAsync(recruiter, $"/api/v1/jobs/{jobId}/publish", new { publish = true });
        (await visitor.GetAsync($"/api/v1/jobs/{jobId}")).StatusCode.Should().Be(HttpStatusCode.OK);

        // Apply once
        var applied = await PostAsync(candidate, $"/api/v1/jobs/{jobId}/applications", new { coverNote = "Hello" });
        applied.StatusCode.Should().Be(HttpStatusCode.Created);
        var applicationId = await ReadIdAsync(applied);
        (await PostAsync(candidate, $"/api/v1/jobs/{jobId}/applications", new { })).StatusCode.Should().Be(HttpStatusCode.Conflict);

        var listed = await recruiter.GetFromJsonAsync<PagedResult<JobApplicationDto>>("/api/v1/applications?pageSize=100");
        listed!.Items.Single(a => a.Id == applicationId).Should().BeEquivalentTo(
            new { CandidateName = "Asha Sharma", CandidateEmail = "asha@example.com" });
        (await candidate.GetAsync("/api/v1/applications")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // Interview
        var start = DateTimeOffset.UtcNow.AddDays(2);
        var scheduled = await PostAsync(recruiter, $"/api/v1/applications/{applicationId}/interviews",
            new { startsAtUtc = start, endsAtUtc = start.AddHours(1), meetingUrl = "https://meet.example.com/a" });
        var interviewId = await ReadIdAsync(scheduled);
        await PatchAsync(recruiter, $"/api/v1/interviews/{interviewId}",
            new { startsAtUtc = start.AddDays(1), endsAtUtc = start.AddDays(1).AddHours(1) });
        await PatchAsync(recruiter, $"/api/v1/interviews/{interviewId}/status", new { status = "Nonsense" }, HttpStatusCode.BadRequest);
        await PatchAsync(recruiter, $"/api/v1/interviews/{interviewId}/status", new { status = "Completed", notes = "Strong" });

        // Offer and hire, but not out of order
        var statusUrl = $"/api/v1/applications/{applicationId}/status";
        await PatchAsync(recruiter, statusUrl, new { status = "Hired" }, HttpStatusCode.Conflict);
        await PatchAsync(recruiter, statusUrl, new { status = "Offered" });
        await PatchAsync(recruiter, statusUrl, new { status = "Hired" });
        await PatchAsync(recruiter, statusUrl, new { status = "Rejected" }, HttpStatusCode.Conflict);

        var mine = await candidate.GetFromJsonAsync<JobApplicationDto>($"/api/v1/me/applications/{applicationId}");
        mine!.Status.Should().Be("Hired");
        var history = await candidate.GetFromJsonAsync<ApplicationStatusHistoryDto[]>($"/api/v1/applications/{applicationId}/history");
        history!.Select(h => h.ToStatus).Should().Equal("Submitted", "InterviewScheduled", "Offered", "Hired");

        (await recruiter.DeleteAsync($"/api/v1/jobs/{jobId}")).StatusCode.Should().Be(HttpStatusCode.Conflict);

        // Each step emailed the candidate, sent by the background dispatcher
        string[] expected = ["ApplicationSubmitted", "InterviewScheduled", "InterviewRescheduled", "ApplicationStatusChanged", "ApplicationStatusChanged"];
        for (var i = 0; i < 100 && _emails.Sent.Count < expected.Length; i++) await Task.Delay(50);
        _emails.Sent.Select(m => m.TemplateKey).Should().BeEquivalentTo(expected);
        _emails.Sent.Should().OnlyContain(m => m.RecipientEmail == "asha@example.com" && m.PayloadJson.Contains("Asha Sharma"));
    }

    [Fact]
    public async Task UnhandledErrors_ReturnProblemDetailsWithoutInternals()
    {
        var conflict = await GetCompaniesWhenServiceThrows(new DbUpdateConcurrencyException("secret detail"));
        conflict.StatusCode.Should().Be(HttpStatusCode.Conflict);

        var error = await GetCompaniesWhenServiceThrows(new InvalidOperationException("secret detail"));
        error.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        error.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        var text = await error.Content.ReadAsStringAsync();
        text.Should().NotContain("secret detail");
        JsonDocument.Parse(text).RootElement.GetProperty("message").GetString().Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task Apply_WithScriptLinkAsResume_IsRejected()
    {
        var candidate = CreateClient("Candidate", "asha@example.com", "Asha", "Sharma");

        var response = await PostAsync(candidate, $"/api/v1/jobs/{Guid.NewGuid()}/applications", new { resumeUrl = "javascript:alert(1)" });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    private Task<HttpResponseMessage> GetCompaniesWhenServiceThrows(Exception exception) =>
        _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
                services.AddScoped<ICompanyService>(_ => throw exception)))
            .CreateClient().GetAsync("/api/v1/companies");

    private HttpClient CreateClient(string role, string email, string firstName, string lastName)
    {
        var key = JwtSigningKey.Resolve(
            _factory.Services.GetRequiredService<IConfiguration>(),
            _factory.Services.GetRequiredService<IHostEnvironment>());
        var configuration = _factory.Services.GetRequiredService<IConfiguration>();
        var handler = new JwtSecurityTokenHandler();

        // Same claims as TokenService in Identity
        var token = handler.CreateToken(new SecurityTokenDescriptor
        {
            Subject = new ClaimsIdentity(
            [
                new Claim("sub", Guid.NewGuid().ToString()),
                new Claim("email", email),
                new Claim("given_name", firstName),
                new Claim("family_name", lastName),
                new Claim(ClaimTypes.Role, role)
            ]),
            Issuer = configuration["Jwt:Issuer"],
            Audience = configuration["Jwt:Audience"],
            Expires = DateTime.UtcNow.AddMinutes(5),
            SigningCredentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256)
        });

        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", handler.WriteToken(token));
        return client;
    }

    private static async Task<Guid> CreateJobAsync(HttpClient recruiter)
    {
        var response = await recruiter.PostAsJsonAsync("/api/v1/jobs", new
        {
            companyId = Guid.Parse("c0000000-0000-0000-0000-000000000001"),
            title = "Backend Engineer",
            description = "Build APIs",
            employmentType = "FullTime"
        });
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return await ReadIdAsync(response);
    }

    private static async Task<Guid> ReadIdAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

    private static Task<HttpResponseMessage> PostAsync(HttpClient client, string url, object body)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        return client.SendAsync(request);
    }

    private static async Task PatchAsync(HttpClient client, string url, object body, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var response = await client.PatchAsJsonAsync(url, body);
        response.StatusCode.Should().Be(expected, "{0} with {1} returned {2}", url, JsonSerializer.Serialize(body), await response.Content.ReadAsStringAsync());
    }

    private sealed class RecordingSender : INotificationSender
    {
        public ConcurrentQueue<OutboxMessage> Sent { get; } = new();

        public Task SendAsync(OutboxMessage message, CancellationToken cancellationToken)
        {
            Sent.Enqueue(message);
            return Task.CompletedTask;
        }
    }
}
