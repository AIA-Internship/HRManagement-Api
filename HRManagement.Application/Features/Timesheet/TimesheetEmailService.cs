using System.Globalization;
using System.Net;
using System.Net.Mail;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace HRManagement.Application.Features.Timesheet;

public sealed record TimesheetSubmittedEmailPayload(
    int SubmissionId,
    string EmployeeName,
    string EmployeeEmail,
    int Year,
    int Month,
    DateTime SubmittedDate,
    IReadOnlyList<string> SupervisorEmails);

public sealed record TimesheetEmailSendResult(
    bool Sent,
    bool Simulated,
    IReadOnlyList<string> Recipients,
    string Subject,
    string Detail);

public interface ITimesheetEmailService
{
    Task<TimesheetEmailSendResult> SendTimesheetSubmittedEmailAsync(
        TimesheetSubmittedEmailPayload payload,
        CancellationToken cancellationToken = default);
}

public sealed class TimesheetEmailService(
    IConfiguration configuration,
    ILogger<TimesheetEmailService> logger) : ITimesheetEmailService
{
    public async Task<TimesheetEmailSendResult> SendTimesheetSubmittedEmailAsync(
        TimesheetSubmittedEmailPayload payload,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(payload);

        var recipients = (payload.SupervisorEmails ?? [])
            .Select(email => (email ?? string.Empty).Trim())
            .Where(email => !string.IsNullOrWhiteSpace(email) && email.Contains('@', StringComparison.Ordinal))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var periodLabel = FormatPeriodLabel(payload.Year, payload.Month);
        var subject = $"[AIA Timesheet] Approval Required: {payload.EmployeeName} ({periodLabel})";

        if (recipients.Count == 0)
        {
            logger.LogWarning(
                "[TimesheetEmail] No valid supervisor recipient email found for submission {SubmissionId} ({EmployeeName}, {Period}).",
                payload.SubmissionId,
                payload.EmployeeName,
                periodLabel);

            return new TimesheetEmailSendResult(
                Sent: false,
                Simulated: false,
                Recipients: recipients,
                Subject: subject,
                Detail: "No valid supervisor email recipients found.");
        }

        var smtpSection = configuration.GetSection("AppSetting:SmtpSettings");
        var server = smtpSection["Server"]?.Trim();
        var port = int.TryParse(smtpSection["Port"], out var parsedPort) && parsedPort > 0 ? parsedPort : 587;
        var senderName = string.IsNullOrWhiteSpace(smtpSection["SenderName"])
            ? "AIA Timesheet System"
            : smtpSection["SenderName"]!.Trim();
        var senderEmail = smtpSection["SenderEmail"]?.Trim();
        var password = smtpSection["Password"];
        var useSsl = !bool.TryParse(smtpSection["SSL"], out var parsedSsl) || parsedSsl;
        var defaultCredentials = bool.TryParse(smtpSection["DefaultCredentials"], out var parsedDefaultCreds) && parsedDefaultCreds;

        var reviewUrl = BuildReviewUrl(payload.SubmissionId);

        if (string.IsNullOrWhiteSpace(server) ||
            string.IsNullOrWhiteSpace(senderEmail) ||
            (!defaultCredentials && string.IsNullOrWhiteSpace(password)))
        {
            logger.LogInformation(
                "[TimesheetEmail] SMTP credentials not configured; email notification simulated. To={Recipients}, Subject={Subject}, ReviewUrl={ReviewUrl}",
                string.Join(", ", recipients),
                subject,
                reviewUrl);

            return new TimesheetEmailSendResult(
                Sent: false,
                Simulated: true,
                Recipients: recipients,
                Subject: subject,
                Detail: "SMTP credentials not configured; email simulated in logs.");
        }

        try
        {
            using var mailMessage = BuildSubmittedMailMessage(payload with { SupervisorEmails = recipients }, senderEmail, senderName);
            using var client = new SmtpClient(server, port)
            {
                Timeout = 10_000,
                EnableSsl = useSsl,
                UseDefaultCredentials = defaultCredentials
            };

            if (!defaultCredentials)
            {
                client.Credentials = new NetworkCredential(senderEmail, password);
            }

            await client.SendMailAsync(mailMessage, cancellationToken);

            logger.LogInformation(
                "[TimesheetEmail] Sent submission notification for {EmployeeName} ({Period}) to {Recipients}.",
                payload.EmployeeName,
                periodLabel,
                string.Join(", ", recipients));

            return new TimesheetEmailSendResult(
                Sent: true,
                Simulated: false,
                Recipients: recipients,
                Subject: subject,
                Detail: "Email notification sent.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(
                ex,
                "[TimesheetEmail] Failed to send email notification for submission {SubmissionId} to {Recipients}.",
                payload.SubmissionId,
                string.Join(", ", recipients));

            return new TimesheetEmailSendResult(
                Sent: false,
                Simulated: false,
                Recipients: recipients,
                Subject: subject,
                Detail: ex.Message);
        }
    }

    public MailMessage BuildSubmittedMailMessage(
        TimesheetSubmittedEmailPayload payload,
        string senderEmail,
        string senderName)
    {
        ArgumentNullException.ThrowIfNull(payload);

        var periodLabel = FormatPeriodLabel(payload.Year, payload.Month);
        var subject = $"[AIA Timesheet] Approval Required: {payload.EmployeeName} ({periodLabel})";
        var reviewUrl = BuildReviewUrl(payload.SubmissionId);

        var encodedEmployee = WebUtility.HtmlEncode(payload.EmployeeName);
        var encodedEmployeeEmail = WebUtility.HtmlEncode(payload.EmployeeEmail);
        var encodedPeriod = WebUtility.HtmlEncode(periodLabel);
        var encodedSubmittedAt = WebUtility.HtmlEncode(payload.SubmittedDate.ToString("dd MMM yyyy HH:mm", CultureInfo.InvariantCulture) + " WIB");
        var encodedReviewUrl = WebUtility.HtmlEncode(reviewUrl);

        var htmlBody = $"""
            <!DOCTYPE html>
            <html lang="en">
            <head><meta charset="utf-8" /></head>
            <body style="margin:0;padding:24px;background-color:#F4F6F9;font-family:Arial,Helvetica,sans-serif;color:#181C32;">
              <div style="max-width:600px;margin:0 auto;background:#FFFFFF;border-radius:12px;overflow:hidden;border:1px solid #EAECF0;">
                <div style="background:#D31145;padding:20px 28px;color:#FFFFFF;">
                  <div style="font-size:12px;font-weight:700;letter-spacing:1px;text-transform:uppercase;opacity:0.9;">AIA Timesheet Management</div>
                  <h2 style="margin:6px 0 0 0;font-size:20px;font-weight:700;">Timesheet Approval Required</h2>
                </div>
                <div style="padding:28px;">
                  <p style="margin:0 0 16px 0;font-size:14px;line-height:1.6;">
                    An employee has submitted a monthly timesheet and is waiting for your review.
                  </p>
                  <table style="width:100%;border-collapse:collapse;margin:16px 0 24px 0;font-size:14px;">
                    <tr>
                      <td style="padding:10px 12px;background:#F8FAFC;border:1px solid #EAECF0;font-weight:700;width:36%;">Employee</td>
                      <td style="padding:10px 12px;border:1px solid #EAECF0;">{encodedEmployee}{(string.IsNullOrWhiteSpace(encodedEmployeeEmail) ? string.Empty : $" ({encodedEmployeeEmail})")}</td>
                    </tr>
                    <tr>
                      <td style="padding:10px 12px;background:#F8FAFC;border:1px solid #EAECF0;font-weight:700;">Period</td>
                      <td style="padding:10px 12px;border:1px solid #EAECF0;">{encodedPeriod}</td>
                    </tr>
                    <tr>
                      <td style="padding:10px 12px;background:#F8FAFC;border:1px solid #EAECF0;font-weight:700;">Submitted At</td>
                      <td style="padding:10px 12px;border:1px solid #EAECF0;">{encodedSubmittedAt}</td>
                    </tr>
                  </table>
                  <div style="text-align:left;">
                    <a href="{encodedReviewUrl}" style="display:inline-block;background:#D31145;color:#FFFFFF;text-decoration:none;font-weight:700;font-size:14px;padding:12px 24px;border-radius:8px;">
                      Review Timesheet
                    </a>
                  </div>
                  <p style="margin:20px 0 0 0;font-size:12px;color:#7E8299;">
                    Direct link: <a href="{encodedReviewUrl}" style="color:#D31145;">{encodedReviewUrl}</a>
                  </p>
                </div>
              </div>
            </body>
            </html>
            """;

        var message = new MailMessage
        {
            From = new MailAddress(senderEmail, senderName),
            Subject = subject,
            Body = htmlBody,
            IsBodyHtml = true
        };

        foreach (var recipient in payload.SupervisorEmails)
        {
            var cleaned = (recipient ?? string.Empty).Trim();
            if (!string.IsNullOrWhiteSpace(cleaned) && cleaned.Contains('@', StringComparison.Ordinal))
            {
                message.To.Add(cleaned);
            }
        }

        return message;
    }

    private string BuildReviewUrl(int submissionId)
    {
        var baseUrl = configuration["AppSetting:BaseUrl:Frontend"];
        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            baseUrl = configuration["AppSetting:Jwt:AudienceWeb"];
        }
        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            baseUrl = "https://localhost:5070";
        }

        var trimmed = baseUrl.Trim().TrimEnd('/');
        return submissionId > 0
            ? $"{trimmed}/Timesheet/Supervisor/Review?id={submissionId}"
            : $"{trimmed}/Timesheet/Supervisor/Report";
    }

    private static string FormatPeriodLabel(int year, int month)
    {
        if (year is >= 1900 and <= 2100 && month is >= 1 and <= 12)
        {
            return new DateTime(year, month, 1).ToString("MMMM yyyy", CultureInfo.InvariantCulture);
        }

        return $"{month}/{year}";
    }
}
