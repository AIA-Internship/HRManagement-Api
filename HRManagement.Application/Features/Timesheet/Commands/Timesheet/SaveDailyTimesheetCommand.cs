using System.Globalization;
using HRManagement.Application.Features.Timesheet;
using HRManagement.Application.Interfaces;
using HRManagement.Domain.Models.Payload.TimesheetDtos.Commands.Dto;
using HRManagement.Domain.Models.Response.Shared;
using HRManagement.Domain.Models.Tables;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace HRManagement.Application.Commands.Timesheet;

/// <summary>
/// Saves (creates or replaces) all timesheet entry rows for a specific day.
/// Used by entry, edit, and bundle-entry flows.
/// </summary>
public class SaveDailyTimesheetCommand(SaveDailyTimesheetRequestDto requestDto)
    : IRequest<ApiResponse<string>>
{
    public SaveDailyTimesheetRequestDto RequestDto { get; } = requestDto;

    public class Handler(
        ITimesheetEntryRepository entryRepository,
        ITimesheetSubmissionRepository submissionRepository,
        IApplicationDbContext appDbContext,
        ICurrentUserService currentUserService,
        ITimesheetEmailService emailService,
        ILogger<Handler> logger)
        : IRequestHandler<SaveDailyTimesheetCommand, ApiResponse<string>>
    {
        public async Task<ApiResponse<string>> Handle(
            SaveDailyTimesheetCommand command,
            CancellationToken cancellationToken)
        {
            var employeeId = currentUserService.EmployeeId;
            var actionerId = currentUserService.UserId;
            var dto = command.RequestDto;
            var entryDate = DateOnly.ParseExact(dto.Date, "yyyy-MM-dd");
            var dayType = dto.DayType.Trim().ToLowerInvariant();

            var submission = await submissionRepository.GetSubmissionAsync(employeeId, entryDate.Year, entryDate.Month);
            var existingComments = new List<TimesheetDayComment>();
            if (submission is not null)
            {
                existingComments = await submissionRepository.GetCommentsBySubmissionAsync(submission.Id);
                var monthEntries = await entryRepository.GetEntriesByMonthAsync(employeeId, entryDate.Year, entryDate.Month);
                var holidays = await appDbContext.TimesheetHolidays
                    .AsNoTracking()
                    .Where(h => h.HolidayDate.Year == entryDate.Year && !h.IsDeleted)
                    .ToListAsync(cancellationToken);

                var effectiveStatus = TimesheetMonthlyApproval.GetEffectiveStatus(
                    submission.Status,
                    entryDate.Year,
                    entryDate.Month,
                    monthEntries,
                    holidays,
                    existingComments);

                if (submission.Status == 1 || effectiveStatus == 1)
                {
                    return TimesheetApiResponse.Failed<string>("Timesheet for this month has already been approved and cannot be edited.");
                }

                if (existingComments.Any(c => c.CommentDate == entryDate && c.Comment == "[APPROVED]"))
                {
                    return TimesheetApiResponse.Failed<string>("Entries for this date have already been approved and cannot be edited.");
                }
            }

            List<TimesheetEntry> entries;

            if (dayType == "working")
            {
                entries = dto.Entries.Select(row => new TimesheetEntry(
                    employeeId: employeeId,
                    entryDate: entryDate,
                    durationMinutes: row.DurationMinutes,
                    projectId: row.ProjectId,
                    applicationUsed: row.ApplicationUsed,
                    taskDescription: row.TaskDescription,
                    projectLeadId: row.ProjectLeadId,
                    location: row.Location,
                    actionerId: actionerId,
                    dayType: "working"
                )).ToList();
            }
            else
            {
                // Create a single placeholder entry for Holiday/Off to preserve the day status in DB
                // Using ProjectId = 1 (Standard) as a placeholder if DayType != working
                entries = new List<TimesheetEntry> {
                    new TimesheetEntry(
                        employeeId: employeeId,
                        entryDate: entryDate,
                        durationMinutes: 0,
                        projectId: 1, // Placeholder
                        applicationUsed: "SYSTEM",
                        taskDescription: dayType == "holiday" ? "Public Holiday" : "Day Off",
                        projectLeadId: 1, // Placeholder
                        location: 0,
                        actionerId: actionerId,
                        dayType: dayType
                    )
                };
            }

            await entryRepository.SaveDailyEntriesAsync(employeeId, entryDate, entries, actionerId);

            // Clear any revision remark on the edited date so the day automatically returns to "Needs Approval" (FTD FR-0003).
            if (submission is not null && existingComments.Any(c => c.CommentDate == entryDate && c.Comment != "[APPROVED]"))
            {
                var trackedComments = await appDbContext.TimesheetDayComments
                    .Where(c => c.SubmissionId == submission.Id && !c.IsDeleted)
                    .ToListAsync(cancellationToken);

                foreach (var rev in trackedComments.Where(c => c.CommentDate == entryDate && c.Comment != "[APPROVED]"))
                {
                    rev.SetDelete(actionerId);
                }

                var hasRemainingRevision = trackedComments.Any(c => !c.IsDeleted && c.Comment != "[APPROVED]");
                if (!hasRemainingRevision && submission.Status == 2)
                {
                    submission.KeepWaitingForApproval(actionerId);
                    await submissionRepository.UpdateAsync(submission);
                }

                await appDbContext.SaveChangesAsync(cancellationToken);
            }

            if (entries.Count > 0)
            {
                await TryNotifyAssignedSupervisorAsync(employeeId, actionerId, entryDate, submission, cancellationToken);
            }

            return TimesheetApiResponse.Success("Timesheet saved successfully.", "Success");
        }

        private async Task TryNotifyAssignedSupervisorAsync(
            int employeeId,
            int actionerId,
            DateOnly entryDate,
            TimesheetSubmission? submission,
            CancellationToken cancellationToken)
        {
            try
            {
                var employee = await appDbContext.Employee
                    .Include(e => e.EmploymentInformation)
                    .AsNoTracking()
                    .FirstOrDefaultAsync(e => e.Id == employeeId, cancellationToken);

                var supervisor = await ResolveAssignedSupervisorAsync(employee, cancellationToken);
                if (supervisor is null)
                {
                    return;
                }

                var actionUrl = submission is not null && submission.Id > 0
                    ? $"/Timesheet/Supervisor/Review?id={submission.Id}"
                    : $"/Timesheet/Supervisor/Review?employeeId={employeeId}&month={entryDate.Month}&year={entryDate.Year}";

                var hasUnreadNotification = await appDbContext.Notifications
                    .AsNoTracking()
                    .AnyAsync(n =>
                        !n.IsDeleted &&
                        !n.IsRead &&
                        n.Module == "TIMESHEET" &&
                        n.RecipientEmployeeId == supervisor.Id &&
                        n.SenderEmployeeId == employeeId &&
                        n.ActionUrl == actionUrl,
                        cancellationToken);

                if (hasUnreadNotification)
                {
                    return;
                }

                var employeeName = !string.IsNullOrWhiteSpace(employee?.FullName)
                    ? employee.FullName
                    : (currentUserService.Email ?? $"Employee #{employeeId}");
                var employeeEmail = !string.IsNullOrWhiteSpace(employee?.EmployeeEmail)
                    ? employee.EmployeeEmail
                    : (currentUserService.Email ?? string.Empty);
                var supervisorEmail = !string.IsNullOrWhiteSpace(supervisor.EmployeeEmail)
                    ? supervisor.EmployeeEmail.Trim()
                    : supervisor.PersonalEmail?.Trim();

                var emailSent = false;
                if (!string.IsNullOrWhiteSpace(supervisorEmail))
                {
                    var emailResult = await emailService.SendTimesheetSubmittedEmailAsync(
                        new TimesheetSubmittedEmailPayload(
                            SubmissionId: submission?.Id ?? 0,
                            EmployeeName: employeeName,
                            EmployeeEmail: employeeEmail,
                            Year: entryDate.Year,
                            Month: entryDate.Month,
                            SubmittedDate: DateTime.UtcNow.AddHours(7),
                            SupervisorEmails: [supervisorEmail]),
                        cancellationToken);
                    emailSent = emailResult.Sent;
                }

                var periodLabel = new DateTime(entryDate.Year, entryDate.Month, 1)
                    .ToString("MMMM yyyy", CultureInfo.InvariantCulture);
                var title = employeeName.Length <= 200 ? employeeName : employeeName[..200];
                var message = $"{periodLabel} timesheet updated ({entryDate:d MMM}) — waiting for approval";
                if (message.Length > 500) message = message[..500];

                appDbContext.Notifications.Add(new Notification(
                    module: "TIMESHEET",
                    type: "TIMESHEET_SUBMITTED",
                    recipientEmployeeId: supervisor.Id,
                    senderEmployeeId: employeeId,
                    referenceId: submission?.Id,
                    title: title,
                    message: message,
                    actionUrl: actionUrl,
                    emailSent: emailSent,
                    emailRecipient: supervisorEmail is null ? null : (supervisorEmail.Length <= 256 ? supervisorEmail : supervisorEmail[..256]),
                    actionerId: actionerId));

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
                    "Daily timesheet save for employee {EmployeeId} on {EntryDate} succeeded, but supervisor notification failed.",
                    employeeId,
                    entryDate);
            }
        }

        private async Task<Employee?> ResolveAssignedSupervisorAsync(
            Employee? employee,
            CancellationToken cancellationToken)
        {
            var empInfo = employee?.EmploymentInformation;
            if (empInfo is null)
            {
                return null;
            }

            if (empInfo.SupervisorId is int supervisorId && supervisorId > 0)
            {
                var assigned = await appDbContext.Employee
                    .AsNoTracking()
                    .FirstOrDefaultAsync(e => e.Id == supervisorId && e.IsActive && !e.IsDeleted, cancellationToken);
                if (assigned is not null)
                {
                    return assigned;
                }
            }

            var supervisorName = empInfo.SupervisorName?.Trim();
            if (!string.IsNullOrWhiteSpace(supervisorName))
            {
                var activeSupervisors = await appDbContext.Employee
                    .Include(e => e.Role)
                    .AsNoTracking()
                    .Where(e => e.IsActive && !e.IsDeleted && e.Role != null && e.Role.Name == "Supervisor")
                    .ToListAsync(cancellationToken);

                return activeSupervisors.FirstOrDefault(s =>
                    string.Equals(s.FullName?.Trim(), supervisorName, StringComparison.OrdinalIgnoreCase));
            }

            return null;
        }
    }
}
