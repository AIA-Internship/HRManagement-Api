using HRManagement.Application.Features.Timesheet;
using HRManagement.Application.Interfaces;
using HRManagement.Domain.Models.Payload.TimesheetDtos.Commands.Dto;
using HRManagement.Domain.Models.Response.Shared;
using HRManagement.Domain.Models.Tables;
using MediatR;
using Microsoft.EntityFrameworkCore;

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
        ICurrentUserService currentUserService)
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
            if (submission is not null)
            {
                var comments = await submissionRepository.GetCommentsBySubmissionAsync(submission.Id);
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
                    comments);

                if (submission.Status == 1 || effectiveStatus == 1)
                {
                    return TimesheetApiResponse.Failed<string>("Timesheet for this month has already been approved and cannot be edited.");
                }

                if (comments.Any(c => c.CommentDate == entryDate && c.Comment == "[APPROVED]"))
                {
                    return TimesheetApiResponse.Failed<string>("Entries for this date have already been approved and cannot be edited.");
                }

                if (submission.Status == 0 && submission.ReviewedBy is null && comments.Count == 0)
                {
                    return TimesheetApiResponse.Failed<string>("Timesheet for this month has been submitted for approval and cannot be edited until reviewed.");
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

            return TimesheetApiResponse.Success("Timesheet saved successfully.", "Success");
        }
    }
}
