using HireFlow.Hiring.Application.Interfaces;
using HireFlow.Hiring.Infrastructure.Outbox;
using HireFlow.Hiring.Infrastructure.Persistence;
using HireFlow.Hiring.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace HireFlow.Hiring.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddHiringInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("HiringDatabase")
            ?? configuration["HIRING_DB_CONNECTION"];
        var useInMemory = configuration["EF_PROVIDER"] == "InMemory" || string.IsNullOrEmpty(connectionString);

        services.AddDbContext<HiringDbContext>((provider, options) =>
        {
            options.AddInterceptors(provider.GetRequiredService<OutboxSignal>());

            if (useInMemory)
            {
                options.UseInMemoryDatabase("hireflow_hiring_test");
            }
            else
            {
                options.UseNpgsql(connectionString, npgsqlOptions =>
                {
                    npgsqlOptions.MigrationsAssembly(typeof(HiringDbContext).Assembly.FullName);
                    npgsqlOptions.EnableRetryOnFailure(maxRetryCount: 3);
                });
            }
        });

        // Emails to candidates, delivered by the Notification service
        services.AddSingleton<OutboxSignal>();
        services.AddHttpClient<INotificationSender, NotificationSender>(client =>
            client.Timeout = TimeSpan.FromSeconds(55)); // a sleeping Notification instance takes a while to start
        services.AddHostedService<OutboxDispatcher>();

        // Register application services
        services.AddScoped<ICompanyService, CompanyService>();
        services.AddScoped<IJobService, JobService>();
        services.AddScoped<IApplicationService, ApplicationService>();
        services.AddScoped<IInterviewService, InterviewService>();
        services.AddScoped<IDashboardService, DashboardService>();
        services.AddScoped<IAuditService, AuditService>();

        return services;
    }
}
