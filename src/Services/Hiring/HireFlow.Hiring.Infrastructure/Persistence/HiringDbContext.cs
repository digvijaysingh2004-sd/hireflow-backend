using HireFlow.Hiring.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace HireFlow.Hiring.Infrastructure.Persistence;

public class HiringDbContext : DbContext
{
    public HiringDbContext(DbContextOptions<HiringDbContext> options) : base(options)
    {
    }

    public DbSet<Company> Companies => Set<Company>();
    public DbSet<Job> Jobs => Set<Job>();
    public DbSet<JobApplication> Applications => Set<JobApplication>();
    public DbSet<ApplicationStatusHistory> ApplicationStatusHistories => Set<ApplicationStatusHistory>();
    public DbSet<Interview> Interviews => Set<Interview>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        // RowVersion is a concurrency token, so it must change on every update to detect conflicting edits
        foreach (var entry in ChangeTracker.Entries().Where(e => e.State == EntityState.Modified))
        {
            if (entry.Metadata.FindProperty(nameof(Job.RowVersion)) != null)
            {
                var version = entry.Property(nameof(Job.RowVersion));
                version.CurrentValue = (long)version.OriginalValue! + 1;
            }
        }

        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(HiringDbContext).Assembly);
    }
}
