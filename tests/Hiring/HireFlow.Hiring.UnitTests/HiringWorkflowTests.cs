using BuildingBlocks.Infrastructure.Caching;
using FluentAssertions;
using HireFlow.Hiring.Application.DTOs;
using HireFlow.Hiring.Domain.Entities;
using HireFlow.Hiring.Infrastructure.Persistence;
using HireFlow.Hiring.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Xunit;

namespace HireFlow.Hiring.UnitTests;

public class HiringWorkflowTests : IDisposable
{
    private readonly HiringDbContext _db = new(new DbContextOptionsBuilder<HiringDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
    private readonly JobService _jobs;
    private readonly ApplicationService _applications;
    private readonly Guid _ownerId = Guid.NewGuid();
    private readonly Guid _candidateId = Guid.NewGuid();

    public HiringWorkflowTests()
    {
        _jobs = new JobService(_db, new MemoryCacheService(new MemoryCache(new MemoryCacheOptions())));
        _applications = new ApplicationService(_db);
    }

    public void Dispose() => _db.Dispose();

    private async Task<Guid> CreateJobAsync(string title = "Backend Engineer", string? location = "Remote", bool publish = false)
    {
        var request = new CreateJobRequest(Guid.Empty, title, "Build APIs", "5 years of .NET", location, "FullTime",
            2, 5, 100, 200, "inr", [" C# ", "c#", "", "Docker"], null, "Engineering", "Hybrid");
        var jobId = (await _jobs.CreateJobAsync(request, _ownerId)).Value;
        if (publish) (await _jobs.PublishJobAsync(jobId, _ownerId, false)).IsSuccess.Should().BeTrue();
        return jobId;
    }

    private async Task<Guid> ApplyAsync(Guid jobId) =>
        (await _applications.ApplyJobAsync(jobId, new ApplyJobRequest(null, null), new CandidateIdentity(_candidateId))).Value;

    [Fact]
    public async Task CreateJob_PersistsAllSubmittedFields()
    {
        var jobId = await CreateJobAsync();
        _db.ChangeTracker.Clear();

        var job = (await _jobs.GetJobByIdAsync(jobId)).Value!;

        job.Requirements.Should().Be("5 years of .NET");
        job.Department.Should().Be("Engineering");
        job.WorkMode.Should().Be("Hybrid");
        job.Currency.Should().Be("INR");
        job.Skills.Should().Equal("C#", "Docker");
    }

    [Fact]
    public async Task PublishUnpublishAndClose_ByAnotherRecruiter_AreForbidden()
    {
        var jobId = await CreateJobAsync();
        var otherRecruiter = Guid.NewGuid();

        (await _jobs.PublishJobAsync(jobId, otherRecruiter, false)).StatusCode.Should().Be(403);
        (await _jobs.UnpublishJobAsync(jobId, otherRecruiter, false)).StatusCode.Should().Be(403);
        (await _jobs.CloseJobAsync(jobId, null, otherRecruiter, false)).StatusCode.Should().Be(403);
        (await _jobs.PublishJobAsync(jobId, otherRecruiter, true)).IsSuccess.Should().BeTrue("admins can manage any job");
    }

    [Fact]
    public async Task Unpublish_RevertsPublishedJobToDraft_ButNotClosedJob()
    {
        var jobId = await CreateJobAsync(publish: true);

        (await _jobs.UnpublishJobAsync(jobId, _ownerId, false)).IsSuccess.Should().BeTrue();
        (await _jobs.GetJobByIdAsync(jobId)).Value!.Status.Should().Be("Draft");

        await _jobs.CloseJobAsync(jobId, "Position filled", _ownerId, false);
        (await _jobs.UnpublishJobAsync(jobId, _ownerId, false)).StatusCode.Should().Be(400);
        (await _jobs.GetJobByIdAsync(jobId)).Value!.ClosedAtUtc.Should().NotBeNull();
        _db.AuditLogs.Single(a => a.Action == "JobClosed").NewValuesJson.Should().Contain("Position filled");
    }

    [Fact]
    public async Task GetJobs_AppliesFiltersAndSort()
    {
        await CreateJobAsync("Zebra Keeper", "Pune", publish: true);
        await CreateJobAsync("Accountant", "Pune", publish: true);
        await CreateJobAsync("Baker", "Delhi", publish: true);

        var byTitle = await _jobs.GetJobsPagedAsync(new JobListQuery(Location: "pune", WorkMode: "Hybrid", EmploymentType: "FullTime", Sort: "title"));
        byTitle.Value!.Items.Select(j => j.Title).Should().Equal("Accountant", "Zebra Keeper");

        var newest = await _jobs.GetJobsPagedAsync(new JobListQuery(Sort: "-publishedAt"));
        newest.Value!.Items.Select(j => j.Title).Should().Equal("Baker", "Accountant", "Zebra Keeper");

        (await _jobs.GetJobsPagedAsync(new JobListQuery(WorkMode: "Onsite"))).Value!.TotalCount.Should().Be(0);
    }

    [Fact]
    public async Task ScheduleInterview_MovesApplicationToInterviewScheduled_AndShowsOnDashboard()
    {
        var applicationId = await ApplyAsync(await CreateJobAsync(publish: true));
        var dashboard = new DashboardService(_db);

        var before = (await dashboard.GetDashboardSummaryAsync(null, null)).Value!;
        before.ActiveJobs.Should().Be(1);
        before.NewApplications.Should().Be(1);
        before.PendingReviews.Should().Be(1);

        var start = DateTimeOffset.UtcNow.AddDays(1);
        await new InterviewService(_db).ScheduleInterviewAsync(applicationId,
            new ScheduleInterviewRequest(start, start.AddHours(1), null, null), _ownerId);

        (await _applications.GetApplicationByIdAsync(applicationId, _candidateId, false)).Value!.Status.Should().Be("InterviewScheduled");
        var after = (await dashboard.GetDashboardSummaryAsync(null, null)).Value!;
        after.PendingReviews.Should().Be(0);
        after.ScheduledInterviews.Should().Be(1);
        after.ApplicationsByStatus.Should().Contain("InterviewScheduled", 1);

        var lastWeek = await dashboard.GetDashboardSummaryAsync(null, DateTimeOffset.UtcNow.AddDays(-7));
        lastWeek.Value!.NewApplications.Should().Be(0);
    }

    [Fact]
    public async Task WithdrawApplication_RecordsReason_AndStatusFilterApplies()
    {
        var applicationId = await ApplyAsync(await CreateJobAsync(publish: true));

        await _applications.WithdrawApplicationAsync(applicationId, "Accepted another offer", _candidateId);

        var history = (await _applications.GetApplicationHistoryAsync(applicationId, _candidateId, false)).Value!;
        history.Should().Contain(h => h.ToStatus == "Withdrawn" && h.Comment == "Accepted another offer");
        (await _applications.GetCandidateApplicationsAsync(_candidateId, 1, 10, "Withdrawn")).Value!.TotalCount.Should().Be(1);
        (await _applications.GetCandidateApplicationsAsync(_candidateId, 1, 10, "Submitted")).Value!.TotalCount.Should().Be(0);
    }
}
