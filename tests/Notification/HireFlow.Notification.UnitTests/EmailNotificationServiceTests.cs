using BuildingBlocks.Infrastructure.Email;
using FluentAssertions;
using HireFlow.Notification.Application.DTOs;
using HireFlow.Notification.Application.Interfaces;
using HireFlow.Notification.Domain.Entities;
using HireFlow.Notification.Infrastructure.Persistence;
using HireFlow.Notification.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace HireFlow.Notification.UnitTests;

public class EmailNotificationServiceTests : IDisposable
{
    private readonly NotificationDbContext _db = new(new DbContextOptionsBuilder<NotificationDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
    private readonly Mock<IEmailSender> _sender = new();
    private readonly EmailNotificationService _service;

    public EmailNotificationServiceTests() =>
        _service = new EmailNotificationService(_db, _sender.Object, NullLogger<EmailNotificationService>.Instance);

    public void Dispose() => _db.Dispose();

    private void DeliveryReturns(bool sent) =>
        _sender.Setup(s => s.SendEmailAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((sent, sent ? null : "SMTP down"));

    private static SendEmailNotificationRequest Request(string key, params (string Key, string Value)[] payload) =>
        new(Guid.NewGuid(), "InterviewScheduled", "asha@example.com", payload.ToDictionary(p => p.Key, p => p.Value), key);

    [Fact]
    public async Task RepeatedKey_ResendsAfterFailure_ButNotAfterSuccess()
    {
        DeliveryReturns(false);
        (await _service.SendEmailAsync(Request("key-1"))).Value!.Status.Should().Be("Failed");

        DeliveryReturns(true);
        (await _service.SendEmailAsync(Request("key-1"))).Value!.Status.Should().Be("Sent");
        (await _service.SendEmailAsync(Request("key-1"))).Value!.Status.Should().Be("Sent");

        _sender.Invocations.Should().HaveCount(2);
        _db.Notifications.Single().AttemptCount.Should().Be(2);
    }

    [Fact]
    public async Task PayloadValues_CannotAddHtmlOrHeaderLines()
    {
        DeliveryReturns(true);
        await NotificationDbSeeder.SeedAsync(_db, NullLogger.Instance);

        await _service.SendEmailAsync(Request("key-2",
            ("candidateName", "<a href='https://evil.example'>Asha</a>"), ("jobTitle", "Engineer\r\nBcc: x@example.com"), ("companyName", "{{candidateName}}")));

        var email = _db.Notifications.Single();
        email.Body.Should().Contain("&lt;a href=").And.NotContain("<a href");
        email.Body.Should().Contain("<strong>{{candidateName}}</strong>", "values are not rendered as templates");
        email.Subject.Should().NotContainAny("\r", "\n");
    }

    [Fact]
    public async Task Seeder_AddsNewTemplates_AndKeepsEditedOnes()
    {
        _db.Templates.Add(new EmailTemplate { TemplateKey = "InterviewScheduled", SubjectTemplate = "Custom", BodyTemplate = "Edited by an admin", Locale = "en-US" });
        await _db.SaveChangesAsync();

        await NotificationDbSeeder.SeedAsync(_db, NullLogger.Instance);
        await NotificationDbSeeder.SeedAsync(_db, NullLogger.Instance);

        _db.Templates.Should().HaveCount(6);
        _db.Templates.Single(t => t.TemplateKey == "InterviewScheduled").BodyTemplate.Should().Be("Edited by an admin");
    }
}
