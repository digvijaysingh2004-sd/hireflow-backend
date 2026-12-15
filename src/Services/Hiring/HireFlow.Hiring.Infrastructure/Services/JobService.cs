using System.Text.Json;
using System.Text.RegularExpressions;
using BuildingBlocks.Infrastructure.Caching;
using HireFlow.Hiring.Application.Common;
using HireFlow.Hiring.Application.DTOs;
using HireFlow.Hiring.Application.Interfaces;
using HireFlow.Hiring.Domain.Entities;
using HireFlow.Hiring.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HireFlow.Hiring.Infrastructure.Services;

public class JobService : IJobService
{
    private readonly HiringDbContext _dbContext;
    private readonly ICacheService _cacheService;

    public JobService(HiringDbContext dbContext, ICacheService cacheService)
    {
        _dbContext = dbContext;
        _cacheService = cacheService;
    }

    public async Task<Result<Guid>> CreateJobAsync(CreateJobRequest request, Guid currentUserId, CancellationToken cancellationToken = default)
    {
        var targetCompanyId = request.CompanyId;
        var company = targetCompanyId != Guid.Empty
            ? await _dbContext.Companies.FirstOrDefaultAsync(c => c.Id == targetCompanyId, cancellationToken)
            : await _dbContext.Companies.FirstOrDefaultAsync(cancellationToken);

        if (company == null)
        {
            company = new Company
            {
                Name = "HireFlow Technologies",
                Slug = "hireflow-technologies",
                Website = "https://hireflow.local",
                Description = "Default organization",
                CreatedByUserId = currentUserId,
                CreatedAtUtc = DateTimeOffset.UtcNow,
                UpdatedAtUtc = DateTimeOffset.UtcNow
            };
            _dbContext.Companies.Add(company);
            await _dbContext.SaveChangesAsync(cancellationToken);
        }

        targetCompanyId = company.Id;

        var slug = GenerateSlug(request.Title);
        var baseSlug = slug;
        var counter = 1;
        while (await _dbContext.Jobs.AnyAsync(j => j.Slug == slug, cancellationToken))
        {
            slug = $"{baseSlug}-{counter++}";
        }

        var job = new Job
        {
            CompanyId = targetCompanyId,
            Title = request.Title.Trim(),
            Slug = slug,
            Description = request.Description.Trim(),
            Requirements = request.Requirements?.Trim(),
            Department = request.Department?.Trim(),
            Location = request.Location?.Trim(),
            EmploymentType = request.EmploymentType.Trim(),
            WorkMode = request.WorkMode?.Trim(),
            ExperienceMinYears = request.ExperienceMinYears,
            ExperienceMaxYears = request.ExperienceMaxYears,
            SalaryMin = request.SalaryMin,
            SalaryMax = request.SalaryMax,
            Currency = NormalizeCurrency(request.Currency) ?? "USD",
            Skills = NormalizeSkills(request.Skills) ?? [],
            Status = "Draft",
            CreatedByUserId = currentUserId,
            ClosingAtUtc = request.ClosingAtUtc,
            CreatedAtUtc = DateTimeOffset.UtcNow,
            UpdatedAtUtc = DateTimeOffset.UtcNow
        };

        _dbContext.Jobs.Add(job);
        _dbContext.AuditLogs.Add(new AuditLog
        {
            ActorUserId = currentUserId,
            Action = "JobCreated",
            EntityType = "Job",
            EntityId = job.Id.ToString(),
            CreatedAtUtc = DateTimeOffset.UtcNow
        });

        await _dbContext.SaveChangesAsync(cancellationToken);
        await _cacheService.RemoveByPrefixAsync("jobs:paged:", cancellationToken);
        return Result<Guid>.Success(job.Id, 201);
    }

    public async Task<Result<PagedResult<JobDto>>> GetJobsPagedAsync(
        JobListQuery request,
        CancellationToken cancellationToken = default)
    {
        var page = Math.Max(1, request.Page);
        var pageSize = Math.Clamp(request.PageSize, 1, 100);

        var query = _dbContext.Jobs
            .Include(j => j.Company)
            .AsNoTracking()
            .AsQueryable();

        if (!string.IsNullOrWhiteSpace(request.Status))
        {
            var status = request.Status.Trim();
            query = query.Where(j => j.Status == status);
        }

        if (request.CompanyId.HasValue)
        {
            query = query.Where(j => j.CompanyId == request.CompanyId.Value);
        }

        if (!string.IsNullOrWhiteSpace(request.Location))
        {
            var location = request.Location.Trim().ToLower();
            query = query.Where(j => j.Location != null && j.Location.ToLower().Contains(location));
        }

        if (!string.IsNullOrWhiteSpace(request.EmploymentType))
        {
            var employmentType = request.EmploymentType.Trim();
            query = query.Where(j => j.EmploymentType == employmentType);
        }

        if (!string.IsNullOrWhiteSpace(request.WorkMode))
        {
            var workMode = request.WorkMode.Trim();
            query = query.Where(j => j.WorkMode == workMode);
        }

        if (!string.IsNullOrWhiteSpace(request.Search))
        {
            var s = request.Search.Trim().ToLower();
            query = query.Where(j => j.Title.ToLower().Contains(s) || 
                                     j.Description.ToLower().Contains(s) || 
                                     (j.Location != null && j.Location.ToLower().Contains(s)));
        }

        var totalCount = await query.CountAsync(cancellationToken);
        var entities = await ApplySort(query, request.Sort)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        var items = entities.Select(MapToDto).ToList();

        return Result<PagedResult<JobDto>>.Success(PagedResult<JobDto>.Create(items, page, pageSize, totalCount));
    }

    public async Task<Result<JobDto>> GetJobByIdAsync(Guid jobId, CancellationToken cancellationToken = default)
    {
        var cacheKey = $"job:{jobId}";
        var cachedJob = await _cacheService.GetAsync<JobDto>(cacheKey, cancellationToken);
        if (cachedJob != null)
        {
            return Result<JobDto>.Success(cachedJob);
        }

        var job = await _dbContext.Jobs
            .Include(j => j.Company)
            .AsNoTracking()
            .FirstOrDefaultAsync(j => j.Id == jobId, cancellationToken);

        if (job == null)
        {
            return Result<JobDto>.Failure("Job not found.", 404);
        }

        var dto = MapToDto(job);
        await _cacheService.SetAsync(cacheKey, dto, TimeSpan.FromMinutes(10), cancellationToken);
        return Result<JobDto>.Success(dto);
    }

    public async Task<Result<JobDto>> UpdateJobAsync(
        Guid jobId, 
        UpdateJobRequest request, 
        Guid currentUserId, 
        bool isAdmin, 
        CancellationToken cancellationToken = default)
    {
        var job = await _dbContext.Jobs
            .Include(j => j.Company)
            .FirstOrDefaultAsync(j => j.Id == jobId, cancellationToken);

        if (job == null)
        {
            return Result<JobDto>.Failure("Job not found.", 404);
        }

        if (job.CreatedByUserId != currentUserId && !isAdmin)
        {
            return Result<JobDto>.Failure("You do not have permission to update this job.", 403);
        }

        if (request.RowVersion.HasValue && request.RowVersion != job.RowVersion)
        {
            return Result<JobDto>.Failure("This job was changed by someone else. Reload it and try again.", 409);
        }

        job.Title = request.Title.Trim();
        job.Description = request.Description.Trim();
        job.Requirements = request.Requirements?.Trim();
        job.Department = request.Department?.Trim();
        job.Location = request.Location?.Trim();
        job.EmploymentType = request.EmploymentType.Trim();
        job.WorkMode = request.WorkMode?.Trim();
        job.ExperienceMinYears = request.ExperienceMinYears;
        job.ExperienceMaxYears = request.ExperienceMaxYears;
        job.SalaryMin = request.SalaryMin;
        job.SalaryMax = request.SalaryMax;
        job.Currency = NormalizeCurrency(request.Currency) ?? job.Currency;
        job.Skills = NormalizeSkills(request.Skills) ?? job.Skills;
        job.ClosingAtUtc = request.ClosingAtUtc;
        job.UpdatedAtUtc = DateTimeOffset.UtcNow;

        _dbContext.AuditLogs.Add(new AuditLog
        {
            ActorUserId = currentUserId,
            Action = "JobUpdated",
            EntityType = "Job",
            EntityId = job.Id.ToString(),
            CreatedAtUtc = DateTimeOffset.UtcNow
        });

        await _dbContext.SaveChangesAsync(cancellationToken);
        await _cacheService.RemoveAsync($"job:{jobId}", cancellationToken);
        await _cacheService.RemoveByPrefixAsync("jobs:paged:", cancellationToken);
        return Result<JobDto>.Success(MapToDto(job));
    }

    public async Task<Result<bool>> PublishJobAsync(Guid jobId, Guid currentUserId, bool isAdmin, CancellationToken cancellationToken = default)
    {
        var job = await _dbContext.Jobs
            .FirstOrDefaultAsync(j => j.Id == jobId, cancellationToken);

        if (job == null)
        {
            return Result<bool>.Failure("Job not found.", 404);
        }

        if (job.CreatedByUserId != currentUserId && !isAdmin)
        {
            return Result<bool>.Failure("You do not have permission to publish this job.", 403);
        }

        job.Status = "Published";
        job.PublishedAtUtc = DateTimeOffset.UtcNow;
        job.ClosedAtUtc = null;
        job.UpdatedAtUtc = DateTimeOffset.UtcNow;

        _dbContext.AuditLogs.Add(new AuditLog
        {
            ActorUserId = currentUserId,
            Action = "JobPublished",
            EntityType = "Job",
            EntityId = jobId.ToString(),
            CreatedAtUtc = DateTimeOffset.UtcNow
        });

        await _dbContext.SaveChangesAsync(cancellationToken);
        await _cacheService.RemoveAsync($"job:{jobId}", cancellationToken);
        await _cacheService.RemoveByPrefixAsync("jobs:paged:", cancellationToken);
        return Result<bool>.Success(true);
    }

    public async Task<Result<bool>> UnpublishJobAsync(Guid jobId, Guid currentUserId, bool isAdmin, CancellationToken cancellationToken = default)
    {
        var job = await _dbContext.Jobs
            .FirstOrDefaultAsync(j => j.Id == jobId, cancellationToken);

        if (job == null)
        {
            return Result<bool>.Failure("Job not found.", 404);
        }

        if (job.CreatedByUserId != currentUserId && !isAdmin)
        {
            return Result<bool>.Failure("You do not have permission to unpublish this job.", 403);
        }

        if (job.Status == "Draft")
        {
            return Result<bool>.Success(true);
        }

        if (job.Status != "Published")
        {
            return Result<bool>.Failure("Only published jobs can be reverted to draft.", 400);
        }

        job.Status = "Draft";
        job.PublishedAtUtc = null;
        job.UpdatedAtUtc = DateTimeOffset.UtcNow;

        _dbContext.AuditLogs.Add(new AuditLog
        {
            ActorUserId = currentUserId,
            Action = "JobUnpublished",
            EntityType = "Job",
            EntityId = jobId.ToString(),
            CreatedAtUtc = DateTimeOffset.UtcNow
        });

        await _dbContext.SaveChangesAsync(cancellationToken);
        await _cacheService.RemoveAsync($"job:{jobId}", cancellationToken);
        await _cacheService.RemoveByPrefixAsync("jobs:paged:", cancellationToken);
        return Result<bool>.Success(true);
    }

    public async Task<Result<bool>> CloseJobAsync(Guid jobId, string? reason, Guid currentUserId, bool isAdmin, CancellationToken cancellationToken = default)
    {
        var job = await _dbContext.Jobs
            .FirstOrDefaultAsync(j => j.Id == jobId, cancellationToken);

        if (job == null)
        {
            return Result<bool>.Failure("Job not found.", 404);
        }

        if (job.CreatedByUserId != currentUserId && !isAdmin)
        {
            return Result<bool>.Failure("You do not have permission to close this job.", 403);
        }

        job.Status = "Closed";
        job.ClosedAtUtc = DateTimeOffset.UtcNow;
        job.UpdatedAtUtc = DateTimeOffset.UtcNow;

        _dbContext.AuditLogs.Add(new AuditLog
        {
            ActorUserId = currentUserId,
            Action = "JobClosed",
            EntityType = "Job",
            EntityId = jobId.ToString(),
            NewValuesJson = string.IsNullOrWhiteSpace(reason) ? null : JsonSerializer.Serialize(new { reason = reason.Trim() }),
            CreatedAtUtc = DateTimeOffset.UtcNow
        });

        await _dbContext.SaveChangesAsync(cancellationToken);
        await _cacheService.RemoveAsync($"job:{jobId}", cancellationToken);
        await _cacheService.RemoveByPrefixAsync("jobs:paged:", cancellationToken);
        return Result<bool>.Success(true);
    }

    public async Task<Result<bool>> DeleteJobAsync(Guid jobId, Guid currentUserId, bool isAdmin, CancellationToken cancellationToken = default)
    {
        var job = await _dbContext.Jobs
            .FirstOrDefaultAsync(j => j.Id == jobId, cancellationToken);

        if (job == null)
        {
            return Result<bool>.Failure("Job not found.", 404);
        }

        if (job.CreatedByUserId != currentUserId && !isAdmin)
        {
            return Result<bool>.Failure("You do not have permission to delete this job.", 403);
        }

        if (await _dbContext.Applications.AnyAsync(a => a.JobId == jobId, cancellationToken))
        {
            return Result<bool>.Failure("This job has applications, so it cannot be deleted. Close it instead.", 409);
        }

        _dbContext.Jobs.Remove(job);
        _dbContext.AuditLogs.Add(new AuditLog
        {
            ActorUserId = currentUserId,
            Action = "JobDeleted",
            EntityType = "Job",
            EntityId = jobId.ToString(),
            CreatedAtUtc = DateTimeOffset.UtcNow
        });

        await _dbContext.SaveChangesAsync(cancellationToken);
        await _cacheService.RemoveAsync($"job:{jobId}", cancellationToken);
        await _cacheService.RemoveByPrefixAsync("jobs:paged:", cancellationToken);
        return Result<bool>.Success(true);
    }

    public async Task<Result<JobStatisticsDto>> GetJobStatisticsAsync(Guid jobId, CancellationToken cancellationToken = default)
    {
        var job = await _dbContext.Jobs
            .Include(j => j.Applications)
            .AsNoTracking()
            .FirstOrDefaultAsync(j => j.Id == jobId, cancellationToken);

        if (job == null)
        {
            return Result<JobStatisticsDto>.Failure("Job not found.", 404);
        }

        var counts = job.Applications
            .GroupBy(a => a.Status)
            .ToDictionary(g => g.Key, g => g.Count());

        var dto = new JobStatisticsDto(
            job.Id,
            job.Title,
            job.Applications.Count,
            counts
        );

        return Result<JobStatisticsDto>.Success(dto);
    }

    private static JobDto MapToDto(Job j) => new(
        j.Id,
        j.CompanyId,
        j.Company?.Name ?? string.Empty,
        j.Title,
        j.Slug,
        j.Description,
        j.Requirements,
        j.Location,
        j.EmploymentType,
        j.Status,
        j.ExperienceMinYears,
        j.ExperienceMaxYears,
        j.SalaryMin,
        j.SalaryMax,
        j.Currency,
        j.Skills,
        j.CreatedByUserId,
        j.CreatedAtUtc,
        j.UpdatedAtUtc,
        j.PublishedAtUtc,
        j.ClosingAtUtc,
        j.ClosedAtUtc,
        j.Department,
        j.WorkMode,
        j.RowVersion
    );

    private static IQueryable<Job> ApplySort(IQueryable<Job> query, string? sort) => sort?.Trim() switch
    {
        // Unpublished jobs have no publish date, so keep them after the published ones either way.
        "-publishedAt" => query.OrderBy(j => j.PublishedAtUtc == null)
            .ThenByDescending(j => j.PublishedAtUtc)
            .ThenByDescending(j => j.CreatedAtUtc),
        "publishedAt" => query.OrderBy(j => j.PublishedAtUtc == null)
            .ThenBy(j => j.PublishedAtUtc)
            .ThenBy(j => j.CreatedAtUtc),
        "title" => query.OrderBy(j => j.Title).ThenByDescending(j => j.CreatedAtUtc),
        _ => query.OrderByDescending(j => j.CreatedAtUtc)
    };

    private static string? NormalizeCurrency(string? currency) =>
        string.IsNullOrWhiteSpace(currency) ? null : currency.Trim().ToUpperInvariant();

    private static string[]? NormalizeSkills(string[]? skills) =>
        skills?
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

    private static string GenerateSlug(string text)
    {
        var clean = Regex.Replace(text.ToLowerInvariant(), @"[^a-z0-9\s-]", "");
        return Regex.Replace(clean, @"\s+", "-").Trim('-');
    }
}
