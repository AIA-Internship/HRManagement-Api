using System.Globalization;
using HRManagement.Domain.Interfaces;
using HRManagement.Application.Interfaces;
using HRManagement.Application.Features.Timesheet;
using HRManagement.Domain.Models.Payload.TimesheetDtos.Commands.Dto;
using HRManagement.Domain.Models.Response.Shared;
using HRManagement.Domain.Models.Tables;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace HRManagement.Application.Commands.Timesheet;

/// <summary>
/// Submits the employee's monthly timesheet for supervisor review.
/// </summary>
public class SubmitTimesheetCommand(SubmitTimesheetRequestDto requestDto)
    : IRequest<ApiResponse<string>>
{
    public SubmitTimesheetRequestDto RequestDto { get; } = requestDto;

    public class Handler(
        ITimesheetEntryRepository entryRepository,
        ITimesheetSubmissionRepository submissionRepository,
        IApplicationDbContext appDbContext,
        ICurrentUserService currentUserService,
        ITimesheetEmailService emailService,
        ILogger<Handler> logger)
        : IRequestHandler<SubmitTimesheetCommand, ApiResponse<string>>
    {
        public async Task<ApiResponse<string>> Handle(SubmitTimesheetCommand command, CancellationToken cancellationToken)
        {
            var employeeId = currentUserService.EmployeeId;
            var actionerId = currentUserService.UserId;
            var dto = command.RequestDto;

            var missingDays = await entryRepository.GetMissingEntryDatesAsync(employeeId, dto.Year, dto.Month);
            if (missingDays.Count > 0)
            {
                var missingDisplay = string.Join(", ", missingDays.Take(5).Select(d => d.ToString("dd MMM yyyy")));
                return TimesheetApiResponse.Failed<string>($"Pengajuan gagal karena terdapat {missingDays.Count} hari kerja tanpa entitas: {missingDisplay}.");
            }
 
            var existing = await submissionRepository.GetSubmissionAsync(employeeId, dto.Year, dto.Month);
            TimesheetSubmission submission;
            if (existing == null)
            {
                submission = new TimesheetSubmission(employeeId, dto.Year, dto.Month, actionerId);
                await submissionRepository.AddAsync(submission);
            }
            else
            {
                if (existing.Status == 1) return TimesheetApiResponse.Failed<string>("Timesheet sudah disetujui dan tidak dapat dikirim ulang.");
                existing.Resubmit(actionerId);
                await submissionRepository.UpdateAsync(existing);
                submission = existing;
            }

            await submissionRepository.SaveChangesAsync();
            if (existing != null)
            {
                await submissionRepository.SaveDayCommentsAsync(existing.Id, [], actionerId);
            }

            await TryNotifySupervisorsAsync(employeeId, actionerId, submission, cancellationToken);

            return TimesheetApiResponse.Success("Timesheet submitted successfully.", "Success");
        }

        private async Task TryNotifySupervisorsAsync(
            int employeeId,
            int actionerId,
            TimesheetSubmission submission,
            CancellationToken cancellationToken)
        {
            try
            {
                var employee = await appDbContext.Employee
                    .Include(e => e.EmploymentInformation)
                    .AsNoTracking()
                    .FirstOrDefaultAsync(e => e.Id == employeeId, cancellationToken);

                var supervisors = await ResolveSupervisorsAsync(employee, cancellationToken);
                var supervisorEmails = supervisors
                    .Select(SelectBestEmail)
                    .Where(email => !string.IsNullOrWhiteSpace(email))
                    .Select(email => email!)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();

                var employeeName = !string.IsNullOrWhiteSpace(employee?.FullName)
                    ? employee.FullName
                    : (currentUserService.Email ?? $"Employee #{employeeId}");
                var employeeEmail = !string.IsNullOrWhiteSpace(employee?.EmployeeEmail)
                    ? employee.EmployeeEmail
                    : (currentUserService.Email ?? string.Empty);

                var emailResult = await emailService.SendTimesheetSubmittedEmailAsync(
                    new TimesheetSubmittedEmailPayload(
                        SubmissionId: submission.Id,
                        EmployeeName: employeeName,
                        EmployeeEmail: employeeEmail,
                        Year: submission.Year,
                        Month: submission.Month,
                        SubmittedDate: submission.SubmittedDate,
                        SupervisorEmails: supervisorEmails),
                    cancellationToken);

                if (supervisors.Count == 0)
                {
                    return;
                }

                var periodLabel = submission.Year is >= 1900 and <= 2100 && submission.Month is >= 1 and <= 12
                    ? new DateTime(submission.Year, submission.Month, 1).ToString("MMMM yyyy", CultureInfo.InvariantCulture)
                    : $"{submission.Month}/{submission.Year}";
                var title = Truncate(employeeName, 200);
                var message = Truncate($"{periodLabel} timesheet waiting for approval", 500);
                var actionUrl = submission.Id > 0
                    ? $"/Timesheet/Supervisor/Review?id={submission.Id}"
                    : "/Timesheet/Supervisor/Report";

                foreach (var supervisor in supervisors)
                {
                    var recipientEmail = SelectBestEmail(supervisor);
                    appDbContext.Notifications.Add(new Notification(
                        module: "TIMESHEET",
                        type: "TIMESHEET_SUBMITTED",
                        recipientEmployeeId: supervisor.Id,
                        senderEmployeeId: employeeId,
                        referenceId: submission.Id,
                        title: title,
                        message: message,
                        actionUrl: actionUrl,
                        emailSent: emailResult.Sent,
                        emailRecipient: recipientEmail is null ? null : Truncate(recipientEmail, 256),
                        actionerId: actionerId));
                }

                await appDbContext.SaveChangesAsync(cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                logger.LogWarning(
                    ex,
                    "Timesheet submission {SubmissionId} succeeded, but supervisor notification failed.",
                    submission.Id);
            }
        }

        private async Task<List<Employee>> ResolveSupervisorsAsync(
            Employee? employee,
            CancellationToken cancellationToken)
        {
            if (employee?.EmploymentInformation?.SupervisorId is int supervisorId && supervisorId > 0)
            {
                var assignedSupervisor = await appDbContext.Employee
                    .AsNoTracking()
                    .FirstOrDefaultAsync(e => e.Id == supervisorId && e.IsActive && !e.IsDeleted, cancellationToken);

                if (assignedSupervisor is not null)
                {
                    return [assignedSupervisor];
                }
            }

            var activeSupervisors = await appDbContext.Employee
                .Include(e => e.Role)
                .AsNoTracking()
                .Where(e => e.IsActive && !e.IsDeleted && e.Role != null && e.Role.Name == "Supervisor")
                .ToListAsync(cancellationToken);

            var supervisorName = employee?.EmploymentInformation?.SupervisorName?.Trim();
            if (!string.IsNullOrWhiteSpace(supervisorName))
            {
                var matchedByName = activeSupervisors
                    .FirstOrDefault(s => string.Equals(s.FullName?.Trim(), supervisorName, StringComparison.OrdinalIgnoreCase));

                if (matchedByName is not null)
                {
                    return [matchedByName];
                }
            }

            return [];
        }

        private static string Truncate(string value, int maxLength) =>
            value.Length <= maxLength ? value : value[..maxLength];

        private static string? SelectBestEmail(Employee? employee)
        {
            if (employee is null) return null;
            if (!string.IsNullOrWhiteSpace(employee.EmployeeEmail)) return employee.EmployeeEmail.Trim();
            if (!string.IsNullOrWhiteSpace(employee.PersonalEmail)) return employee.PersonalEmail.Trim();
            return null;
        }
    }
}

// ─────────────────────────────────────────────────────────────────────────────

/// <summary>
/// Supervisor approves an intern's submitted monthly timesheet.
/// </summary>
public class ApproveTimesheetCommand(ApproveTimesheetRequestDto requestDto)
    : IRequest<ApiResponse<string>>
{
    public ApproveTimesheetRequestDto RequestDto { get; } = requestDto;

    public class Handler(
        ITimesheetSubmissionRepository submissionRepository,
        IApplicationDbContext appDbContext,
        ICurrentUserService currentUserService)
        : IRequestHandler<ApproveTimesheetCommand, ApiResponse<string>>
    {
        public async Task<ApiResponse<string>> Handle(ApproveTimesheetCommand command, CancellationToken cancellationToken)
        {
            var supervisorId = currentUserService.EmployeeId;
            var actionerId = currentUserService.UserId;
            var dto = command.RequestDto;

            var submission = await submissionRepository.GetByIdAsync(dto.SubmissionId);
            if (submission == null) return TimesheetApiResponse.Failed<string>("Submission not found.");

            // Security Check
            var intern = await appDbContext.Employee
                .Include(e => e.Role)
                .Include(e => e.EmploymentInformation)
                .AsNoTracking()
                .FirstOrDefaultAsync(e => e.Id == submission.EmployeeId, cancellationToken);
            if (!TimesheetApprovalScope.IsActiveEmployee(intern)) return TimesheetApiResponse.Failed<string>("Only active employees can be approved.");
            if (!await TimesheetSupervisorScope.CanSupervisorAccessEmployeeAsync(appDbContext, currentUserService, intern!.Id, cancellationToken))
                return TimesheetApiResponse.Failed<string>("Access denied. You can only review or approve timesheets for your assigned employees.");
            if (submission.Status != 0) return TimesheetApiResponse.Failed<string>("Only 'Waiting for Approval' can be approved.");

            var entries = await appDbContext.TimesheetEntries
                .AsNoTracking()
                .Where(e =>
                    e.EmployeeId == submission.EmployeeId &&
                    e.EntryDate.Year == submission.Year &&
                    e.EntryDate.Month == submission.Month &&
                    !e.IsDeleted)
                .ToListAsync(cancellationToken);
            var holidays = await appDbContext.TimesheetHolidays
                .AsNoTracking()
                .Where(h => h.HolidayDate.Year == submission.Year && !h.IsDeleted)
                .ToListAsync(cancellationToken);
            var comments = await submissionRepository.GetCommentsBySubmissionAsync(submission.Id);
            var expectedWorkingDays = TimesheetMonthlyApproval.GetExpectedWorkingDays(
                submission.Year,
                submission.Month,
                entries,
                holidays);
            if (!TimesheetMonthlyApproval.IsFullyApproved(expectedWorkingDays, comments))
            {
                return TimesheetApiResponse.Failed<string>("All required working days must be individually approved before the month can be approved.");
            }

            submission.Approve(supervisorId, actionerId);
            await submissionRepository.UpdateAsync(submission);
            await appDbContext.SaveChangesAsync(cancellationToken);

            return TimesheetApiResponse.Success("Timesheet approved successfully.", "Approved");
        }
    }
}

// ─────────────────────────────────────────────────────────────────────────────

/// <summary>
/// Supervisor gives revision feedback on an intern's submitted timesheet.
/// </summary>
public class GiveRevisionCommand(GiveRevisionRequestDto requestDto)
    : IRequest<ApiResponse<string>>
{
    public GiveRevisionRequestDto RequestDto { get; } = requestDto;

    public class Handler(
        ITimesheetSubmissionRepository submissionRepository,
        IApplicationDbContext appDbContext,
        ICurrentUserService currentUserService)
        : IRequestHandler<GiveRevisionCommand, ApiResponse<string>>
    {
        public async Task<ApiResponse<string>> Handle(GiveRevisionCommand command, CancellationToken cancellationToken)
        {
            var supervisorId = currentUserService.EmployeeId;
            var actionerId = currentUserService.UserId;
            var dto = command.RequestDto;

            var submission = await submissionRepository.GetByIdAsync(dto.SubmissionId);
            if (submission == null) return TimesheetApiResponse.Failed<string>("Submission not found.");

            // Security Check
            var intern = await appDbContext.Employee
                .Include(e => e.Role)
                .Include(e => e.EmploymentInformation)
                .AsNoTracking()
                .FirstOrDefaultAsync(e => e.Id == submission.EmployeeId, cancellationToken);
            if (!TimesheetApprovalScope.IsActiveEmployee(intern)) return TimesheetApiResponse.Failed<string>("Only active employees can be reviewed.");
            if (!await TimesheetSupervisorScope.CanSupervisorAccessEmployeeAsync(appDbContext, currentUserService, intern!.Id, cancellationToken))
                return TimesheetApiResponse.Failed<string>("Access denied. You can only review or approve timesheets for your assigned employees.");
            if (submission.Status != 0) return TimesheetApiResponse.Failed<string>("Revision can only be given to 'Waiting for Approval' status.");

            submission.GiveRevision(supervisorId, dto.OverallNote, actionerId);
            await submissionRepository.UpdateAsync(submission);
            await appDbContext.SaveChangesAsync(cancellationToken);

            if (dto.DayComments.Any())
            {
                var dayComments = dto.DayComments
                    .Where(dc => DateOnly.TryParseExact(dc.Date, "yyyy-MM-dd", out _))
                    .Select(dc => {
                        DateOnly.TryParseExact(dc.Date, "yyyy-MM-dd", out var parsedDate);
                        return new TimesheetDayComment(submission.Id, parsedDate, dc.Comment, actionerId);
                    }).ToList();

                await submissionRepository.SaveDayCommentsAsync(submission.Id, dayComments, actionerId);
            }

            return TimesheetApiResponse.Success("Revision note sent successfully.", "Need Revision");
        }
    }
}

// ─────────────────────────────────────────────────────────────────────────────

/// <summary>
/// Supervisor submits the review: evaluates day-level status and saves it.
/// If all required working days are [APPROVED], marks submission as Approved.
/// If any day has a revision remark, marks submission as Need Revision.
/// </summary>
public class SubmitSupervisorReviewCommand(SubmitSupervisorReviewRequestDto requestDto)
    : IRequest<ApiResponse<string>>
{
    public SubmitSupervisorReviewRequestDto RequestDto { get; } = requestDto;

    public class Handler(
        ITimesheetSubmissionRepository submissionRepository,
        IApplicationDbContext appDbContext,
        ICurrentUserService currentUserService)
        : IRequestHandler<SubmitSupervisorReviewCommand, ApiResponse<string>>
    {
        public async Task<ApiResponse<string>> Handle(SubmitSupervisorReviewCommand command, CancellationToken cancellationToken)
        {
            var supervisorId = currentUserService.EmployeeId;
            var actionerId = currentUserService.UserId;
            var dto = command.RequestDto;

            var submission = command.RequestDto.SubmissionId > 0
                ? await submissionRepository.GetByIdAsync(dto.SubmissionId)
                : await submissionRepository.GetSubmissionAsync(dto.EmployeeId, dto.Year, dto.Month);

            var employeeId = submission?.EmployeeId ?? dto.EmployeeId;
            var intern = await appDbContext.Employee
                .Include(e => e.Role)
                .Include(e => e.EmploymentInformation)
                .AsNoTracking()
                .FirstOrDefaultAsync(e => e.Id == employeeId, cancellationToken);
            if (!TimesheetApprovalScope.IsActiveEmployee(intern)) return TimesheetApiResponse.Failed<string>("Only active employees can be reviewed.");
            if (!await TimesheetSupervisorScope.CanSupervisorAccessEmployeeAsync(appDbContext, currentUserService, intern!.Id, cancellationToken))
                return TimesheetApiResponse.Failed<string>("Access denied. You can only review or approve timesheets for your assigned employees.");

            // Create a virtual submission only when none exists for that (employee, year, month)
            if (submission == null && dto.SubmissionId == 0)
            {
                submission = new TimesheetSubmission(employeeId, dto.Year, dto.Month, actionerId);
                await submissionRepository.AddAsync(submission);
                await appDbContext.SaveChangesAsync(cancellationToken);
            }
            
            if (submission == null) return TimesheetApiResponse.Failed<string>("Submission not found.");

            var existingComments = await submissionRepository.GetCommentsBySubmissionAsync(submission.Id);
            var commentsByDate = existingComments.ToDictionary(
                comment => comment.CommentDate,
                comment => new TimesheetDayComment(submission.Id, comment.CommentDate, comment.Comment, actionerId));
            foreach (var review in dto.ReviewedDays)
            {
                if (!DateOnly.TryParseExact(review.Date, "yyyy-MM-dd", out var date))
                {
                    continue;
                }

                if (string.IsNullOrWhiteSpace(review.Comment))
                {
                    commentsByDate.Remove(date);
                }
                else
                {
                    commentsByDate[date] = new TimesheetDayComment(submission.Id, date, review.Comment, actionerId);
                }
            }

            var reviewComments = commentsByDate.Values.ToList();
            bool needsRevision = reviewComments.Any(comment => comment.Comment != "[APPROVED]");
            var monthEntries = await appDbContext.TimesheetEntries
                .AsNoTracking()
                .Where(entry =>
                    entry.EmployeeId == submission.EmployeeId &&
                    entry.EntryDate.Year == submission.Year &&
                    entry.EntryDate.Month == submission.Month &&
                    !entry.IsDeleted)
                .ToListAsync(cancellationToken);
            var holidays = await appDbContext.TimesheetHolidays
                .AsNoTracking()
                .Where(holiday => holiday.HolidayDate.Year == submission.Year && !holiday.IsDeleted)
                .ToListAsync(cancellationToken);
            var expectedWorkingDays = TimesheetMonthlyApproval.GetExpectedWorkingDays(
                submission.Year,
                submission.Month,
                monthEntries,
                holidays);
            var fullyApproved = TimesheetMonthlyApproval.IsFullyApproved(expectedWorkingDays, reviewComments);

            if (needsRevision)
            {
                submission.GiveRevision(supervisorId, "See daily remarks for details.", actionerId);
            }
            else if (fullyApproved)
            {
                submission.Approve(supervisorId, actionerId);
            }
            else
            {
                submission.KeepWaitingForApproval(actionerId);
            }

            await submissionRepository.UpdateAsync(submission);
            await appDbContext.SaveChangesAsync(cancellationToken);

            if (reviewComments.Count > 0 || existingComments.Count > 0)
            {
                await submissionRepository.SaveDayCommentsAsync(submission.Id, reviewComments, actionerId);
            }

            var resultMessage = needsRevision
                ? "Revision requested."
                : fullyApproved
                    ? "The full monthly timesheet has been approved."
                    : "Review saved. The monthly timesheet remains pending until every working day is approved.";
            return TimesheetApiResponse.Success(resultMessage, resultMessage);
        }
    }

}

internal static class TimesheetApprovalScope
{
    public static bool IsActiveEmployee(Employee? employee) =>
        employee is { IsActive: true, IsDeleted: false } &&
        string.Equals(employee.Role?.Name, "Employee", StringComparison.OrdinalIgnoreCase);
}
