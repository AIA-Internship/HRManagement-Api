using HRManagement.Domain.Interfaces;
using HRManagement.Application.Interfaces;
using HRManagement.Application.Features.Timesheet;
using HRManagement.Domain.Models.Payload.TimesheetDtos.Queries.Dto;
using HRManagement.Domain.Models.Response.Shared;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HRManagement.Application.Queries.Timesheet;

// ── Active Submission Status ──────────────────────────────────────────────────

/// <summary>
/// Returns the current active submission status for a given month.
/// </summary>
public class GetSubmissionStatusQuery(int year, int month)
    : IRequest<ApiResponse<SubmissionStatusDto>>
{
    public int Year { get; } = year;
    public int Month { get; } = month;

    public class Handler(
        ITimesheetSubmissionRepository submissionRepository,
        ITimesheetEntryRepository entryRepository,
        IApplicationDbContext appDbContext,
        ICurrentUserService currentUserService)
        : IRequestHandler<GetSubmissionStatusQuery, ApiResponse<SubmissionStatusDto>>
    {
        public async Task<ApiResponse<SubmissionStatusDto>> Handle(
            GetSubmissionStatusQuery request,
            CancellationToken cancellationToken)
        {
            var employeeId = currentUserService.EmployeeId;
            var submission = await submissionRepository.GetSubmissionAsync(employeeId, request.Year, request.Month);
            var status = submission?.Status ?? -1;
            if (submission is not null)
            {
                var entries = await entryRepository.GetEntriesByMonthAsync(employeeId, request.Year, request.Month);
                var holidays = await appDbContext.TimesheetHolidays
                    .AsNoTracking()
                    .Where(h => h.HolidayDate.Year == request.Year && !h.IsDeleted)
                    .ToListAsync(cancellationToken);
                var comments = await submissionRepository.GetCommentsBySubmissionAsync(submission.Id);
                status = TimesheetMonthlyApproval.GetEffectiveStatus(
                    submission.Status,
                    request.Year,
                    request.Month,
                    entries,
                    holidays,
                    comments);
            }

            var result = submission == null
                ? new SubmissionStatusDto { Year = request.Year, Month = request.Month, Status = "Not Submitted" }
                : new SubmissionStatusDto
                {
                    SubmissionId = submission.Id,
                    Year = submission.Year,
                    Month = submission.Month,
                    Status = MapStatus(status),
                    SubmittedDate = submission.SubmittedDate.ToString("yyyy-MM-dd HH:mm"),
                    ReviewedDate = submission.ReviewedDate?.ToString("yyyy-MM-dd HH:mm"),
                    RevisionNote = submission.RevisionNote
                };
 
            return TimesheetApiResponse.Success("Submission status retrieved successfully.", result);
        }
 
        private static string MapStatus(int status) => status switch
        {
            0 => "Waiting for Approval",
            1 => "Approved",
            2 => "Need Revision",
            _ => "Not Submitted"
        };
    }
}
 
// ── Submission History ────────────────────────────────────────────────────────
 
/// <summary>
/// Returns the full submission history for the logged-in employee.
/// </summary>
public class GetSubmissionHistoryQuery : IRequest<ApiResponse<List<SubmissionHistoryItemDto>>>
{
    public class Handler(
        ITimesheetSubmissionRepository submissionRepository,
        IApplicationDbContext appDbContext,
        ICurrentUserService currentUserService)
        : IRequestHandler<GetSubmissionHistoryQuery, ApiResponse<List<SubmissionHistoryItemDto>>>
    {
        public async Task<ApiResponse<List<SubmissionHistoryItemDto>>> Handle(
            GetSubmissionHistoryQuery request,
            CancellationToken cancellationToken)
        {
            var employeeId = currentUserService.EmployeeId;
            var submissions = await submissionRepository.GetSubmissionsByEmployeeAsync(employeeId);
            var submissionIds = submissions.Select(s => s.Id).ToList();
            var years = submissions.Select(s => s.Year).Distinct().ToList();
            var entries = await appDbContext.TimesheetEntries
                .AsNoTracking()
                .Where(e => e.EmployeeId == employeeId && years.Contains(e.EntryDate.Year) && !e.IsDeleted)
                .ToListAsync(cancellationToken);
            var holidays = await appDbContext.TimesheetHolidays
                .AsNoTracking()
                .Where(h => years.Contains(h.HolidayDate.Year) && !h.IsDeleted)
                .ToListAsync(cancellationToken);
            var comments = await appDbContext.TimesheetDayComments
                .AsNoTracking()
                .Where(c => submissionIds.Contains(c.SubmissionId) && !c.IsDeleted)
                .ToListAsync(cancellationToken);

            var result = submissions.Select(s => new SubmissionHistoryItemDto
            {
                SubmissionId = s.Id,
                Year = s.Year,
                Month = s.Month,
                SubmittedDate = s.SubmittedDate.ToString("yyyy-MM-dd HH:mm"),
                Status = MapStatus(TimesheetMonthlyApproval.GetEffectiveStatus(
                    s.Status,
                    s.Year,
                    s.Month,
                    entries.Where(e => e.EntryDate.Year == s.Year && e.EntryDate.Month == s.Month),
                    holidays.Where(h => h.HolidayDate.Year == s.Year),
                    comments.Where(c => c.SubmissionId == s.Id))),
                RevisionNote = s.RevisionNote
            }).ToList();

            return TimesheetApiResponse.Success("Submission history retrieved successfully.", result);
        }

        private static string MapStatus(int status) => status switch
        {
            0 => "Waiting for Approval",
            1 => "Approved",
            2 => "Need Revision",
            _ => "Unknown"
        };
    }
}


