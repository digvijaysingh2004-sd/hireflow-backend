using System.Net;
using System.Net.Http.Json;
using BuildingBlocks.Infrastructure.Email;
using FluentAssertions;
using HireFlow.Identity.Application.DTOs;
using HireFlow.Identity.Application.Interfaces;
using HireFlow.Identity.Domain.Entities;
using HireFlow.Identity.Infrastructure.Persistence;
using HireFlow.Identity.Infrastructure.Security;
using HireFlow.Identity.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace HireFlow.Identity.UnitTests;

public class IdentityServiceTests
{
    private const string AdminEmail = "admin@hireflow.local";
    private readonly string _databaseName = Guid.NewGuid().ToString();
    private readonly PasswordHasher _hasher = new();

    private IdentityDbContext CreateDb() =>
        new(new DbContextOptionsBuilder<IdentityDbContext>().UseInMemoryDatabase(_databaseName).Options);

    private static IConfiguration Config(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.ToDictionary(v => v.Key, v => (string?)v.Value)).Build();

    private static IHostEnvironment Env(string name) => Mock.Of<IHostEnvironment>(e => e.EnvironmentName == name);

    private async Task SeedAsync(string environment, params (string Key, string Value)[] settings)
    {
        await using var provider = new ServiceCollection()
            .AddLogging()
            .AddDbContext<IdentityDbContext>(o => o.UseInMemoryDatabase(_databaseName))
            .AddSingleton<IPasswordHasher>(_hasher)
            .AddSingleton(Config(settings))
            .AddSingleton(Env(environment))
            .BuildServiceProvider();
        await IdentityDbSeeder.SeedAsync(provider);
    }

    [Fact]
    public async Task Seeder_InProduction_CreatesNoDemoUsersByDefault()
    {
        await SeedAsync("Production");

        using var db = CreateDb();
        db.Users.Should().BeEmpty();
        db.Roles.Should().HaveCount(4);
    }

    [Fact]
    public async Task Seeder_InProduction_NeverCreatesAdminWithPublishedPassword()
    {
        await SeedAsync("Production", ("Seed:DemoUsers", "true"));

        using var db = CreateDb();
        db.Users.Should().HaveCount(3).And.NotContain(u => u.Email == AdminEmail);
    }

    [Fact]
    public async Task Seeder_InProduction_ReplacesPublishedAdminPasswordOnce()
    {
        await SeedAsync("Development");
        await SeedAsync("Production", ("Seed:AdminPassword", "First-Secret-1"));
        await SeedAsync("Production", ("Seed:AdminPassword", "Second-Secret-2"));

        using var db = CreateDb();
        var admin = db.Users.Single(u => u.Email == AdminEmail);
        _hasher.VerifyPassword("Admin123!", admin.PasswordHash).Should().BeFalse();
        _hasher.VerifyPassword("First-Secret-1", admin.PasswordHash).Should().BeTrue("later restarts must not reset a changed password");
    }

    [Fact]
    public async Task Seeder_InProduction_DeactivatesAccountsWithPublishedPasswords_UntilConfigured()
    {
        await SeedAsync("Development");
        Guid adminId;
        using (var db = CreateDb())
        {
            adminId = db.Users.Single(u => u.Email == AdminEmail).Id;
            db.RefreshTokens.Add(new RefreshToken { UserId = adminId, TokenHash = "hash", ExpiresAtUtc = DateTimeOffset.UtcNow.AddDays(1) });
            await db.SaveChangesAsync();
        }

        // Configuring the published password must not count as replacing it
        await SeedAsync("Production", ("Seed:AdminPassword", "Admin123!"));
        using (var db = CreateDb())
        {
            db.Users.Should().HaveCount(4).And.OnlyContain(u => !u.IsActive);
            db.RefreshTokens.Single().RevokedAtUtc.Should().NotBeNull();
        }

        await SeedAsync("Production", ("Seed:AdminPassword", "First-Secret-1"), ("Seed:DemoUsers", "true"));
        using (var db = CreateDb())
        {
            db.Users.Should().OnlyContain(u => u.IsActive);
            _hasher.VerifyPassword("First-Secret-1", db.Users.Single(u => u.Id == adminId).PasswordHash).Should().BeTrue();
        }
    }

    [Fact]
    public async Task ResendOtp_WithFrontendPurpose_SendsCodeThatVerifiesEmail()
    {
        await SeedAsync("Production");
        using var db = CreateDb();
        var sentCodes = new List<string>();
        var notifications = new Mock<INotificationClient>();
        notifications.Setup(n => n.SendOtpEmailAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()))
            .Callback((string _, string _, string otp, DateTimeOffset _, CancellationToken _) => sentCodes.Add(otp))
            .ReturnsAsync(true);
        var logger = new ListLogger<AuthService>();
        var auth = new AuthService(db, _hasher, new TokenService(Config(("Jwt:SigningKey", new string('k', 40))), Env("Production")), notifications.Object, Env("Production"), logger);

        await auth.RegisterAsync(new RegisterRequest("new@example.com", "SecurePass123!", "New", "User"));
        await auth.ResendOtpAsync(new ResendOtpRequest("new@example.com", "EmailVerification"));
        var result = await auth.VerifyEmailAsync(new VerifyEmailRequest("new@example.com", sentCodes.Last()));

        sentCodes.Should().HaveCount(2);
        result.IsSuccess.Should().BeTrue();
        logger.Messages.Should().NotContain(m => sentCodes.Any(m.Contains), "OTP codes must not be logged in production");
    }

    [Fact]
    public async Task AdminActions_AreAuditedAsTheAdmin()
    {
        await SeedAsync("Development");
        using var db = CreateDb();
        var adminId = db.Users.Single(u => u.Email == AdminEmail).Id;
        var targetId = db.Users.Single(u => u.Email == "candidate@hireflow.local").Id;
        var service = new UserService(db, _hasher, NullLogger<UserService>.Instance);

        await service.UpdateUserStatusAsync(targetId, false, adminId);
        await service.UpdateUserRolesAsync(targetId, ["Recruiter"], adminId);
        await service.DeleteUserAsync(targetId, adminId);

        var logs = db.AuditLogs.Where(a => a.EntityId == targetId.ToString()).ToList();
        logs.Select(l => l.Action).Should().BeEquivalentTo("UserDeactivated", "UserRolesUpdated", "UserDeleted");
        logs.Should().OnlyContain(l => l.ActorUserId == adminId);
    }

    [Theory]
    [InlineData("Sent", false)]
    [InlineData("Failed", true)]
    public async Task NotificationClient_SendsInternalKey_AndFallsBackOnlyWhenDeliveryFailed(string status, bool expectFallback)
    {
        var handler = new StubHandler(status);
        var sender = new Mock<IEmailSender>();
        sender.Setup(s => s.SendEmailAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync((true, null));
        var client = new NotificationClient(new HttpClient(handler), Config(("InternalApi:Key", "shared-key")), sender.Object, NullLogger<NotificationClient>.Instance);

        await client.SendOtpEmailAsync("a@example.com", "Registration", "123456", DateTimeOffset.UtcNow);

        handler.ReceivedKey.Should().Be("shared-key");
        sender.Verify(s => s.SendEmailAsync("a@example.com", It.IsAny<string>(), It.Is<string>(b => b.Contains("123456")), It.IsAny<CancellationToken>()),
            expectFallback ? Times.Once() : Times.Never());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Register_ReportsWhetherTheCodeWasSent(bool delivered)
    {
        await SeedAsync("Production");
        using var db = CreateDb();
        var notifications = new Mock<INotificationClient>();
        notifications.Setup(n => n.SendOtpEmailAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(delivered);
        var auth = new AuthService(db, _hasher, new TokenService(Config(("Jwt:SigningKey", new string('k', 40))), Env("Production")), notifications.Object, Env("Production"), NullLogger<AuthService>.Instance);

        var result = await auth.RegisterAsync(new RegisterRequest("new@example.com", "SecurePass123!", "New", "User"));

        result.StatusCode.Should().Be(201);
        result.Value!.EmailSent.Should().Be(delivered);
    }

    private sealed class StubHandler(string status) : HttpMessageHandler
    {
        public string? ReceivedKey { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            ReceivedKey = request.Headers.GetValues("X-Internal-Api-Key").Single();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Accepted)
            {
                Content = JsonContent.Create(new { data = new { notificationId = Guid.NewGuid(), status } })
            });
        }
    }

    private sealed class ListLogger<T> : ILogger<T>
    {
        public List<string> Messages { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Messages.Add(formatter(state, exception));
    }
}
