namespace HireFlow.Hiring.Application.DTOs;

public record PagedResult<T>(
    IReadOnlyList<T> Items,
    int Page,
    int PageSize,
    int TotalCount,
    int TotalPages,
    bool HasNextPage
)
{
    public static PagedResult<T> Create(IReadOnlyList<T> items, int page, int pageSize, int totalCount)
    {
        var totalPages = (int)Math.Ceiling(totalCount / (double)pageSize);
        return new PagedResult<T>(
            items,
            page,
            pageSize,
            totalCount,
            totalPages,
            page < totalPages
        );
    }
}

// Company DTOs
public record CreateCompanyRequest(
    string Name,
    string? Website,
    string? Description
);

public record UpdateCompanyRequest(
    string Name,
    string? Website,
    string? Description
);

public record CompanyDto(
    Guid Id,
    string Name,
    string Slug,
    string? Website,
    string? Description,
    Guid CreatedByUserId,
    DateTimeOffset CreatedAtUtc,
    int ActiveJobsCount
);

// Job DTOs
public record CreateJobRequest(
    Guid CompanyId,
    string Title,
    string Description,
    string? Requirements,
    string? Location,
    string EmploymentType,
    short? ExperienceMinYears,
    short? ExperienceMaxYears,
    decimal? SalaryMin,
    decimal? SalaryMax,
    string? Currency,
    string[]? Skills,
    DateTimeOffset? ClosingAtUtc,
    string? Department = null,
    string? WorkMode = null
);

public record UpdateJobRequest(
    string Title,
    string Description,
    string? Requirements,
    string? Location,
    string EmploymentType,
    short? ExperienceMinYears,
    short? ExperienceMaxYears,
    decimal? SalaryMin,
    decimal? SalaryMax,
    string? Currency,
    string[]? Skills,
    DateTimeOffset? ClosingAtUtc,
    string? Department = null,
    string? WorkMode = null,
    long? RowVersion = null
);

public record JobDto(
    Guid Id,
    Guid CompanyId,
    string CompanyName,
    string Title,
    string Slug,
    string Description,
    string? Requirements,
    string? Location,
    string EmploymentType,
    string Status,
    short? ExperienceMinYears,
    short? ExperienceMaxYears,
    decimal? SalaryMin,
    decimal? SalaryMax,
    string Currency,
    string[] Skills,
    Guid CreatedByUserId,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    DateTimeOffset? PublishedAtUtc,
    DateTimeOffset? ClosingAtUtc,
    DateTimeOffset? ClosedAtUtc,
    string? Department = null,
    string? WorkMode = null,
    long RowVersion = 0
);

public record JobListQuery(
    int Page = 1,
    int PageSize = 10,
    string? Search = null,
    string? Status = null,
    Guid? CompanyId = null,
    string? Location = null,
    string? EmploymentType = null,
    string? WorkMode = null,
    string? Sort = null
);

public record PublishJobRequest(bool Publish = true);

public record CloseJobRequest(string? Reason);

public record JobStatisticsDto(
    Guid JobId,
    string JobTitle,
    int TotalApplications,
    Dictionary<string, int> ApplicationsByStatus
);

// Application DTOs
public record CandidateIdentity(Guid UserId, string? Email = null, string? Name = null);

public record ApplyJobRequest(
    string? ResumeUrl,
    string? CoverNote
);

public record WithdrawApplicationRequest(string? Reason);

public record UpdateApplicationStatusRequest(
    string Status,
    string? Comment,
    long? RowVersion = null
);

public record JobApplicationDto(
    Guid Id,
    Guid JobId,
    string JobTitle,
    string CompanyName,
    Guid CandidateUserId,
    string? ResumeUrl,
    string? CoverNote,
    string Status,
    DateTimeOffset AppliedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    string? CandidateName = null,
    string? CandidateEmail = null,
    long RowVersion = 0
);

public record ApplicationStatusHistoryDto(
    Guid Id,
    Guid ApplicationId,
    string? FromStatus,
    string ToStatus,
    Guid ChangedByUserId,
    string? Comment,
    DateTimeOffset ChangedAtUtc
);

// Interview DTOs
public record ScheduleInterviewRequest(
    DateTimeOffset StartsAtUtc,
    DateTimeOffset EndsAtUtc,
    string? MeetingUrl,
    string? Notes
);

public record RescheduleInterviewRequest(
    DateTimeOffset StartsAtUtc,
    DateTimeOffset EndsAtUtc,
    string? MeetingUrl,
    string? Notes,
    long? RowVersion = null
);

public record UpdateInterviewStatusRequest(
    string Status,
    string? Notes
);

public record InterviewDto(
    Guid Id,
    Guid ApplicationId,
    Guid CandidateUserId,
    string JobTitle,
    string CompanyName,
    Guid ScheduledByUserId,
    DateTimeOffset StartsAtUtc,
    DateTimeOffset EndsAtUtc,
    string? MeetingUrl,
    string Status,
    string? Notes,
    DateTimeOffset CreatedAtUtc,
    string? CandidateName = null,
    string? CandidateEmail = null,
    long RowVersion = 0
);

// Dashboard DTOs
public record DashboardSummaryDto(
    int ActiveJobs,
    int NewApplications,
    int PendingReviews,
    int ShortlistedApplications,
    int ScheduledInterviews,
    int OffersMade,
    int HiredCandidates,
    IReadOnlyDictionary<string, int> ApplicationsByStatus
);

// Audit Log DTOs
public record AuditLogDto(
    Guid Id,
    Guid? ActorUserId,
    string Action,
    string EntityType,
    string? EntityId,
    string? OldValuesJson,
    string? NewValuesJson,
    string? CorrelationId,
    string? IpAddress,
    DateTimeOffset CreatedAtUtc
);
