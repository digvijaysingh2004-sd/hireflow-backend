using System.Globalization;
using System.Text.Json;
using HireFlow.Hiring.Domain.Entities;
using HireFlow.Hiring.Infrastructure.Persistence;

namespace HireFlow.Hiring.Infrastructure.Outbox;

/// <summary>
/// Queues emails to candidates. The caller saves them together with its own changes.
/// Applications must be loaded with their job and company.
/// </summary>
internal static class CandidateEmails
{
    public static void QueueSubmitted(this HiringDbContext context, JobApplication application) =>
        Queue(context, application, "ApplicationSubmitted");

    public static void QueueStatusChanged(this HiringDbContext context, JobApplication application) =>
        Queue(context, application, "ApplicationStatusChanged", ("status", application.Status switch
        {
            "UnderReview" => "Under review",
            "InterviewScheduled" => "Interview stage",
            var status => status
        }));

    public static void QueueInterview(this HiringDbContext context, Interview interview, string templateKey) =>
        Queue(context, interview.Application, templateKey,
            ("startsAt", FormatUtc(interview.StartsAtUtc)),
            ("endsAt", FormatUtc(interview.EndsAtUtc)),
            ("meetingUrl", string.IsNullOrWhiteSpace(interview.MeetingUrl) ? "The recruiter will share it with you" : interview.MeetingUrl));

    private static void Queue(HiringDbContext context, JobApplication application, string templateKey, params (string Key, string Value)[] extra)
    {
        // Applications made before candidate details were stored have no address
        if (string.IsNullOrWhiteSpace(application.CandidateEmail)) return;

        var payload = new Dictionary<string, string>
        {
            ["candidateName"] = string.IsNullOrWhiteSpace(application.CandidateName) ? "there" : application.CandidateName,
            ["jobTitle"] = application.Job.Title,
            ["companyName"] = application.Job.Company.Name
        };
        foreach (var (key, value) in extra) payload[key] = value;

        context.OutboxMessages.Add(new OutboxMessage
        {
            TemplateKey = templateKey,
            RecipientEmail = application.CandidateEmail,
            PayloadJson = JsonSerializer.Serialize(payload)
        });
    }

    private static string FormatUtc(DateTimeOffset value) =>
        value.UtcDateTime.ToString("ddd, d MMM yyyy HH:mm 'UTC'", CultureInfo.InvariantCulture);
}
