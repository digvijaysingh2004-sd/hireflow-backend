using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using HireFlow.Hiring.Application.DTOs;
using HireFlow.Hiring.Domain;
using HireFlow.Hiring.Domain.Entities;
using HireFlow.Hiring.Infrastructure.Outbox;
using HireFlow.Hiring.Infrastructure.Persistence;
using HireFlow.Hiring.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace HireFlow.Hiring.UnitTests;

public class OutboxAndConcurrencyTests
{
    private readonly string _databaseName = Guid.NewGuid().ToString();
    private readonly Guid _staffId = Guid.NewGuid();

    private HiringDbContext CreateDb() =>
        new(new DbContextOptionsBuilder<HiringDbContext>().UseInMemoryDatabase(_databaseName).Options);

    private async Task<Guid> AddApplicationAsync(string status = "Submitted", string? email = "asha@example.com")
    {
        using var db = CreateDb();
        var application = new JobApplication
        {
            Job = new Job { Title = "Engineer", Status = "Published", Company = new Company { Name = "Acme" } },
            CandidateUserId = Guid.NewGuid(),
            CandidateEmail = email,
            Status = status
        };
        db.Applications.Add(application);
        await db.SaveChangesAsync();
        return application.Id;
    }

    [Theory]
    [InlineData("Submitted", "UnderReview", true)]
    [InlineData("Submitted", "Offered", true)]
    [InlineData("InterviewScheduled", "Rejected", true)]
    [InlineData("Offered", "Hired", true)]
    [InlineData("Shortlisted", "Hired", false)]
    [InlineData("Offered", "Shortlisted", false)]
    [InlineData("Submitted", "Withdrawn", false)]
    [InlineData("Rejected", "Hired", false)]
    [InlineData("Hired", "Rejected", false)]
    [InlineData("Withdrawn", "UnderReview", false)]
    public void CanStaffMove_FollowsThePipeline(string from, string to, bool expected) =>
        ApplicationStatuses.CanStaffMove(from, to).Should().Be(expected);

    [Fact]
    public async Task SimultaneousUpdates_SecondOneFailsInsteadOfOverwriting()
    {
        var id = await AddApplicationAsync();
        using var first = CreateDb();
        using var second = CreateDb();
        var a = await first.Applications.SingleAsync(x => x.Id == id);
        var b = await second.Applications.SingleAsync(x => x.Id == id);

        a.Status = "UnderReview";
        await first.SaveChangesAsync();
        b.Status = "Rejected";

        await second.Invoking(x => x.SaveChangesAsync()).Should().ThrowAsync<DbUpdateConcurrencyException>();
    }

    [Fact]
    public async Task StaleRowVersion_IsRejected()
    {
        var id = await AddApplicationAsync();
        using var db = CreateDb();
        var service = new ApplicationService(db);

        (await service.UpdateApplicationStatusAsync(id, new UpdateApplicationStatusRequest("UnderReview", null, 1), _staffId)).IsSuccess.Should().BeTrue();
        (await service.UpdateApplicationStatusAsync(id, new UpdateApplicationStatusRequest("Rejected", null, 1), _staffId)).StatusCode.Should().Be(409);
        (await service.UpdateApplicationStatusAsync(id, new UpdateApplicationStatusRequest("Rejected", null, 2), _staffId)).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task ScheduleInterview_ForRejectedApplication_IsRefused()
    {
        var id = await AddApplicationAsync("Rejected");
        using var db = CreateDb();
        var start = DateTimeOffset.UtcNow.AddDays(1);

        var result = await new InterviewService(db).ScheduleInterviewAsync(id, new ScheduleInterviewRequest(start, start.AddHours(1), null, null), _staffId);

        result.StatusCode.Should().Be(409);
        db.OutboxMessages.Should().BeEmpty();
    }

    [Fact]
    public async Task DeleteCompany_IsRefusedWhileItHasApplicationsOrPublishedJobs()
    {
        await AddApplicationAsync();
        using var db = CreateDb();
        var companies = ActivatorUtilities.CreateInstance<CompanyService>(new ServiceCollection().AddSingleton(db).BuildServiceProvider());
        var job = await db.Jobs.Include(j => j.Applications).SingleAsync();

        (await companies.DeleteCompanyAsync(job.CompanyId, _staffId, true)).StatusCode.Should().Be(409);
        job.Status = "Closed";
        await db.SaveChangesAsync();
        (await companies.DeleteCompanyAsync(job.CompanyId, _staffId, true)).StatusCode.Should().Be(409, "its applications must be kept");
        db.Applications.RemoveRange(job.Applications);
        await db.SaveChangesAsync();
        (await companies.DeleteCompanyAsync(job.CompanyId, _staffId, true)).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task StatusChange_WithoutCandidateEmail_QueuesNothing()
    {
        var id = await AddApplicationAsync(email: null);
        using var db = CreateDb();

        var result = await new ApplicationService(db).UpdateApplicationStatusAsync(id, new UpdateApplicationStatusRequest("UnderReview", null), _staffId);

        result.IsSuccess.Should().BeTrue();
        db.OutboxMessages.Should().BeEmpty();
    }

    [Fact]
    public async Task Dispatcher_RetriesFailedEmailWithSameKey_ThenStops()
    {
        var id = await AddApplicationAsync();
        using (var db = CreateDb())
        {
            await new ApplicationService(db).UpdateApplicationStatusAsync(id, new UpdateApplicationStatusRequest("UnderReview", null), _staffId);
        }

        var notification = new StubNotificationService { Status = "Failed" };
        var dispatcher = CreateDispatcher(notification);

        var retryAt = await dispatcher.DispatchDueAsync(CancellationToken.None);
        retryAt.Should().BeAfter(DateTimeOffset.UtcNow);
        await dispatcher.DispatchDueAsync(CancellationToken.None);
        notification.IdempotencyKeys.Should().HaveCount(1, "the retry is not due yet");

        using (var db = CreateDb())
        {
            var message = await db.OutboxMessages.SingleAsync();
            message.LastError.Should().Contain("Failed");
            message.NextAttemptAtUtc = DateTimeOffset.UtcNow.AddSeconds(-1);
            await db.SaveChangesAsync();
        }

        notification.Status = "Sent";
        (await dispatcher.DispatchDueAsync(CancellationToken.None)).Should().BeNull();
        await dispatcher.DispatchDueAsync(CancellationToken.None);

        notification.IdempotencyKeys.Should().HaveCount(2);
        notification.IdempotencyKeys.Distinct().Should().HaveCount(1);
        notification.LastBody.GetProperty("payload").GetProperty("status").GetString().Should().Be("Under review");
        using var check = CreateDb();
        (await check.OutboxMessages.SingleAsync()).Should().BeEquivalentTo(new { AttemptCount = 2, LastError = (string?)null });
    }

    private OutboxDispatcher CreateDispatcher(StubNotificationService notification)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["InternalApi:Key"] = "shared-key" }).Build();
        var provider = new ServiceCollection()
            .AddDbContext<HiringDbContext>(o => o.UseInMemoryDatabase(_databaseName))
            .AddSingleton<INotificationSender>(new NotificationSender(new HttpClient(notification), configuration))
            .BuildServiceProvider();
        return new OutboxDispatcher(provider.GetRequiredService<IServiceScopeFactory>(), new OutboxSignal(), NullLogger<OutboxDispatcher>.Instance);
    }

    private sealed class StubNotificationService : HttpMessageHandler
    {
        public string Status { get; set; } = "Sent";
        public List<string> IdempotencyKeys { get; } = [];
        public JsonElement LastBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Headers.GetValues("X-Internal-Api-Key").Single() != "shared-key") return new(HttpStatusCode.Unauthorized);

            LastBody = await request.Content!.ReadFromJsonAsync<JsonElement>(cancellationToken);
            IdempotencyKeys.Add(LastBody.GetProperty("idempotencyKey").GetString()!);
            return new HttpResponseMessage(HttpStatusCode.Accepted)
            {
                Content = JsonContent.Create(new { data = new { notificationId = Guid.NewGuid(), status = Status } })
            };
        }
    }
}
