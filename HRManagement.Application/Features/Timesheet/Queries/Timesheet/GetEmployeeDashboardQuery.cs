using HRManagement.Application.Features.Timesheet;
using HRManagement.Domain.Interfaces;
using HRManagement.Application.Interfaces;
using HRManagement.Domain.Models.Payload.TimesheetDtos.Queries.Dto;
using HRManagement.Domain.Models.Response.Shared;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HRManagement.Application.Queries.Timesheet;

/// <summary>
/// Returns the dashboard data for the currently logged-in employee (intern).
/// </summary>
public class GetEmployeeDashboardQuery : IRequest<ApiResponse<DashboardResponseDto>>
{
    public class Handler(
        ITimesheetEntryRepository entryRepository,
        ITimesheetSubmissionRepository submissionRepository,
        ITodoTaskRepository todoRepository,
        IApplicationDbContext appDbContext,
        ICurrentUserService currentUserService)
        : IRequestHandler<GetEmployeeDashboardQuery, ApiResponse<DashboardResponseDto>>
    {
        public async Task<ApiResponse<DashboardResponseDto>> Handle(
            GetEmployeeDashboardQuery request,
            CancellationToken cancellationToken)
        {
            var employeeId = currentUserService.EmployeeId;
            var today = DateTime.UtcNow.AddHours(7);
            var year = today.Year;
            var month = today.Month;
 
            // 1. Sequentially fetch data to avoid DbContext concurrency issues
            var employee = await appDbContext.Employee.FindAsync(new object[] { employeeId }, cancellationToken);
            var employmentInfo = await appDbContext.EmploymentInformation.FirstOrDefaultAsync(ei => ei.EmployeeId == employeeId, cancellationToken);
            var submission = await submissionRepository.GetSubmissionAsync(employeeId, year, month);
            var monthlyEntries = await entryRepository.GetEntriesByMonthAsync(employeeId, year, month);
            var missingDates = await entryRepository.GetMissingEntryDatesAsync(employeeId, year, month);
            var todoTasks = await todoRepository.GetTodoTasksByEmployeeAsync(employeeId);

            // 2. Days until end of month (submission deadline)
            var lastDay = new DateTime(year, month, DateTime.DaysInMonth(year, month));
            var daysUntilDeadline = (lastDay.Date - today.Date).Days;

            // 3. Determine approved entries & effective submission status (FTD FR-0001)
            var submissionComments = submission is not null
                ? await submissionRepository.GetCommentsBySubmissionAsync(submission.Id)
                : [];
            var effectiveStatus = submission?.Status ?? -1;
            if (submission is not null)
            {
                var holidays = await appDbContext.TimesheetHolidays
                    .AsNoTracking()
                    .Where(h => h.HolidayDate.Year == year && !h.IsDeleted)
                    .ToListAsync(cancellationToken);

                effectiveStatus = TimesheetMonthlyApproval.GetEffectiveStatus(
                    submission.Status,
                    year,
                    month,
                    monthlyEntries,
                    holidays,
                    submissionComments);
            }

            var approvedDates = submissionComments
                .Where(c => c.Comment == "[APPROVED]")
                .Select(c => c.CommentDate)
                .ToHashSet();
            var isMonthApproved = submission is not null && (submission.Status == 1 || effectiveStatus == 1);
            var approvedEntries = monthlyEntries
                .Where(e => e.ApplicationUsed != "SYSTEM" && (isMonthApproved || approvedDates.Contains(e.EntryDate)))
                .ToList();

            // 4. Map results
            var submissionStatus = MapSubmissionStatus(submission, effectiveStatus, year, month, daysUntilDeadline);

            var projectSummary = approvedEntries
                .GroupBy(e => new { e.ProjectId, ProjectName = e.Project?.Name ?? "Unknown Project" })
                .Select(g => new ProjectSummaryDto
                {
                    ProjectId = g.Key.ProjectId,
                    ProjectName = g.Key.ProjectName,
                    TotalLoggedMinutes = g.Sum(e => e.DurationMinutes),
                    TotalLoggedFormatted = FormatMinutes(g.Sum(e => e.DurationMinutes))
                })
                .ToList();

            var totalLoggedAll = projectSummary.Sum(p => p.TotalLoggedMinutes);
            var projectAllocations = projectSummary.Select(p => new ProjectAllocationDto
            {
                ProjectId = p.ProjectId,
                ProjectName = p.ProjectName,
                TotalMinutes = p.TotalLoggedMinutes,
                AllocationPercentage = totalLoggedAll > 0 ? Math.Round((double)p.TotalLoggedMinutes / totalLoggedAll * 100, 1) : 0
            }).ToList();

            var missingDays = missingDates
                .Select(d => new MissingDayDto
                {
                    Date = d.ToString("yyyy-MM-dd"),
                    DayOfWeek = d.DayOfWeek.ToString()
                })
                .ToList();

            var todoList = todoTasks.Select(t => new TodoTaskResponseDto
            {
                Id = t.Id,
                TaskName = t.TaskName,
                DueDate = t.DueDate?.ToString("yyyy-MM-dd"),
                Priority = MapPriority(t.Priority),
                IsCompleted = t.IsCompleted
            }).ToList();

            var supervisorName = await TimesheetSupervisorScope.ResolveSupervisorNameAsync(
                appDbContext,
                employmentInfo,
                cancellationToken);

            var response = new DashboardResponseDto
            {
                EmployeeName = employee?.FullName ?? "Employee",
                SupervisorName = supervisorName ?? "---",
                DaysUntilDeadline = daysUntilDeadline,
                CurrentMonthSubmission = submissionStatus,
                ProjectAllocations = projectAllocations,
                AssignedProjects = projectSummary,
                MissingDays = missingDays,
                TodoTasks = todoList
            };

            return TimesheetApiResponse.Success("Dashboard data retrieved successfully.", response);
        }

        private static SubmissionStatusDto MapSubmissionStatus(
            HRManagement.Domain.Models.Tables.TimesheetSubmission? sub, int effectiveStatus, int year, int month, int daysRemaining)
        {
            var monthName = new DateTime(year, month, 1).ToString("MMMM");
            if (sub == null)
            {
                return new SubmissionStatusDto
                {
                    Year = year,
                    Month = month,
                    MonthName = monthName,
                    DaysRemaining = daysRemaining,
                    Status = "Not Submitted"
                };
            }

            return new SubmissionStatusDto
            {
                SubmissionId = sub.Id,
                Year = sub.Year,
                Month = sub.Month,
                MonthName = monthName,
                DaysRemaining = daysRemaining,
                Status = MapStatus(effectiveStatus),
                SubmittedDate = sub.SubmittedDate.ToString("yyyy-MM-dd HH:mm"),
                ReviewedDate = sub.ReviewedDate?.ToString("yyyy-MM-dd HH:mm"),
                RevisionNote = sub.RevisionNote
            };
        }

        private static string MapStatus(int status) => status switch
        {
            0 => "Waiting for Approval",
            1 => "Approved",
            2 => "Need Revision",
            _ => "Unknown"
        };

        private static string MapPriority(int priority) => priority switch
        {
            0 => "Low",
            1 => "Medium",
            2 => "High",
            _ => "Low"
        };

        private static string FormatMinutes(int minutes)
        {
            var h = minutes / 60;
            var m = minutes % 60;
            return h > 0 ? $"{h}h {m}m" : $"{m}m";
        }
    }
}





