using System.Globalization;
using HRManagement.Domain.Interfaces;
using HRManagement.Application.Interfaces;
using HRManagement.Application.Features.Timesheet;
using HRManagement.Domain.Models.Payload.TimesheetDtos.Queries.Dto;
using HRManagement.Domain.Models.Response.Shared;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HRManagement.Application.Queries.Timesheet;

// ── Daily View ────────────────────────────────────────────────────────────────

/// <summary>
/// Returns all timesheet entries for a specific date.
/// Can be called by both employee (own data) and supervisor (any employee's data).
/// </summary>
public class GetDailyTimesheetQuery(string date, int? targetEmployeeId = null)
    : IRequest<ApiResponse<DailyTimesheetResponseDto>>
{
    public string Date { get; } = date;
    public int? TargetEmployeeId { get; } = targetEmployeeId;

    public class Handler(
        ITimesheetEntryRepository entryRepository,
        ITimesheetSubmissionRepository submissionRepository,
        ICurrentUserService currentUserService,
        IApplicationDbContext appDbContext)
        : IRequestHandler<GetDailyTimesheetQuery, ApiResponse<DailyTimesheetResponseDto>>
    {
        public async Task<ApiResponse<DailyTimesheetResponseDto>> Handle(
            GetDailyTimesheetQuery request,
            CancellationToken cancellationToken)
        {
            if (!DateOnly.TryParseExact(request.Date, "yyyy-MM-dd", out var entryDate))
            {
                return TimesheetApiResponse.Failed<DailyTimesheetResponseDto>("Invalid date format. Expected yyyy-MM-dd.");
            }

            if (!TimesheetAuthorizationHelper.TryResolveTargetEmployeeId(
                currentUserService,
                request.TargetEmployeeId,
                out var employeeId,
                out var authError))
            {
                return TimesheetApiResponse.Failed<DailyTimesheetResponseDto>(authError!);
            }

            if (employeeId != currentUserService.EmployeeId &&
                !await TimesheetSupervisorScope.CanSupervisorAccessEmployeeAsync(appDbContext, currentUserService, employeeId, cancellationToken))
            {
                return TimesheetApiResponse.Failed<DailyTimesheetResponseDto>("Access denied. You are not authorized to view another supervisor's employee timesheet.");
            }

            var entries = await entryRepository.GetEntriesByDateAsync(employeeId, entryDate);

            // Fetch submission to get comments
            var submission = await submissionRepository.GetSubmissionAsync(employeeId, entryDate.Year, entryDate.Month);
            var supervisorRemark = string.Empty;
            if (submission != null)
            {
                var comments = await submissionRepository.GetCommentsBySubmissionAsync(submission.Id);
                var dayComment = comments.FirstOrDefault(c => c.CommentDate == entryDate);
                if (dayComment != null)
                {
                    supervisorRemark = dayComment.Comment;
                }
            }

            var submissionStatus = submission?.Status ?? -1;
            if (submission is not null)
            {
                var monthEntries = await entryRepository.GetEntriesByMonthAsync(employeeId, entryDate.Year, entryDate.Month);
                var holidays = await appDbContext.TimesheetHolidays
                    .AsNoTracking()
                    .Where(h => h.HolidayDate.Year == entryDate.Year && !h.IsDeleted)
                    .ToListAsync(cancellationToken);
                var comments = await submissionRepository.GetCommentsBySubmissionAsync(submission.Id);
                submissionStatus = TimesheetMonthlyApproval.GetEffectiveStatus(
                    submission.Status,
                    entryDate.Year,
                    entryDate.Month,
                    monthEntries,
                    holidays,
                    comments);
            }

            var submissionStatusStr = submissionStatus switch
            {
                0 => "Needs Approval",
                1 => "Approved",
                2 => "Need Revision",
                _ => "Not Submitted"
            };

            var entryDtos = entries.Select(e => new TimesheetEntryResponseDto
            {
                Id = e.Id,
                Date = e.EntryDate.ToString("yyyy-MM-dd"),
                DurationMinutes = e.DurationMinutes,
                DurationFormatted = FormatMinutes(e.DurationMinutes),
                ProjectId = e.ProjectId,
                ProjectName = e.Project?.Name ?? string.Empty,
                ApplicationUsed = e.ApplicationUsed,
                TaskDescription = e.TaskDescription,
                ProjectLeadId = e.ProjectLeadId,
                ProjectLeadName = e.Project != null && !string.IsNullOrEmpty(e.Project.ProjectLeader) ? e.Project.ProjectLeader : (e.ProjectLead?.FullName ?? string.Empty),
                Location = MapLocation(e.Location)
            }).ToList();

            var totalMinutes = entryDtos.Sum(e => e.DurationMinutes);
            
            string dayStatus = "Not Submitted";
            if (totalMinutes > 0)
            {
                if (submissionStatusStr == "Approved" || supervisorRemark == "[APPROVED]") {
                    dayStatus = "Approved";
                } else if (!string.IsNullOrEmpty(supervisorRemark)) {
                    dayStatus = "Needs Revision";
                } else {
                    dayStatus = "Needs Approval";
                }
            }

            var result = new DailyTimesheetResponseDto
            {
                Date = entryDate.ToString("yyyy-MM-dd"),
                TotalMinutes = totalMinutes,
                TotalFormatted = FormatMinutes(totalMinutes),
                SupervisorRemark = supervisorRemark,
                SubmissionStatus = dayStatus,
                Entries = entryDtos,
                Leaves = (await TimesheetLeaveResolver.GetLeavesByDateAsync(
                    appDbContext,
                    employeeId,
                    entryDate,
                    entryDate,
                    cancellationToken))
                    .GetValueOrDefault(entryDate, [])
            };

            return TimesheetApiResponse.Success("Daily timesheet retrieved successfully.", result);
        }

        private static string MapLocation(int loc) => loc switch
        {
            0 => "Office",
            1 => "WFH",
            2 => "Meeting Room",
            _ => "Office"
        };

        private static string FormatMinutes(int minutes)
        {
            var h = minutes / 60;
            var m = minutes % 60;
            return h > 0 ? $"{h}h {m}m" : $"{m}m";
        }
    }
}

// ── Weekly View ───────────────────────────────────────────────────────────────

/// <summary>
/// Returns weekly timesheet view aggregated by project per day.
/// </summary>
public class GetWeeklyTimesheetQuery(string weekStartDate, int? targetEmployeeId = null)
    : IRequest<ApiResponse<WeeklyTimesheetResponseDto>>
{
    public string WeekStartDate { get; } = weekStartDate;
    public int? TargetEmployeeId { get; } = targetEmployeeId;

    public class Handler(
        ITimesheetEntryRepository entryRepository,
        ITimesheetSubmissionRepository submissionRepository,
        IApplicationDbContext appDbContext,
        ICurrentUserService currentUserService)
        : IRequestHandler<GetWeeklyTimesheetQuery, ApiResponse<WeeklyTimesheetResponseDto>>
    {
        public async Task<ApiResponse<WeeklyTimesheetResponseDto>> Handle(
            GetWeeklyTimesheetQuery request,
            CancellationToken cancellationToken)
        {
            if (!DateOnly.TryParseExact(request.WeekStartDate, "yyyy-MM-dd", out var weekStart))
            {
                return TimesheetApiResponse.Failed<WeeklyTimesheetResponseDto>("Invalid date format. Expected yyyy-MM-dd.");
            }

            if (!TimesheetAuthorizationHelper.TryResolveTargetEmployeeId(
                currentUserService,
                request.TargetEmployeeId,
                out var employeeId,
                out var authError))
            {
                return TimesheetApiResponse.Failed<WeeklyTimesheetResponseDto>(authError!);
            }

            if (employeeId != currentUserService.EmployeeId &&
                !await TimesheetSupervisorScope.CanSupervisorAccessEmployeeAsync(appDbContext, currentUserService, employeeId, cancellationToken))
            {
                return TimesheetApiResponse.Failed<WeeklyTimesheetResponseDto>("Access denied. You are not authorized to view another supervisor's employee timesheet.");
            }

            var weekEnd = weekStart.AddDays(6);
            var entries = await entryRepository.GetEntriesByWeekAsync(employeeId, weekStart, weekEnd);
            var leavesByDate = await TimesheetLeaveResolver.GetLeavesByDateAsync(
                appDbContext,
                employeeId,
                weekStart,
                weekEnd,
                cancellationToken);

            // Fetch submissions & comments for every month touched by this 7-day week (handles cross-month weeks)
            var weekMonths = new List<(int Year, int Month)> { (weekStart.Year, weekStart.Month) };
            if (weekEnd.Year != weekStart.Year || weekEnd.Month != weekStart.Month)
            {
                weekMonths.Add((weekEnd.Year, weekEnd.Month));
            }

            var comments = new List<HRManagement.Domain.Models.Tables.TimesheetDayComment>();
            var statusByMonth = new Dictionary<(int Year, int Month), string>();
            foreach (var (mYear, mMonth) in weekMonths)
            {
                var monthSub = await submissionRepository.GetSubmissionAsync(employeeId, mYear, mMonth);
                if (monthSub is null)
                {
                    statusByMonth[(mYear, mMonth)] = "Not Submitted";
                    continue;
                }

                var monthComments = await appDbContext.TimesheetDayComments
                    .AsNoTracking()
                    .Where(c => c.SubmissionId == monthSub.Id && !c.IsDeleted)
                    .ToListAsync(cancellationToken);
                comments.AddRange(monthComments);

                var monthEntries = await entryRepository.GetEntriesByMonthAsync(employeeId, mYear, mMonth);
                var holidays = await appDbContext.TimesheetHolidays
                    .AsNoTracking()
                    .Where(h => h.HolidayDate.Year == mYear && !h.IsDeleted)
                    .ToListAsync(cancellationToken);

                statusByMonth[(mYear, mMonth)] = TimesheetMonthlyApproval.GetEffectiveStatus(
                    monthSub.Status,
                    mYear,
                    mMonth,
                    monthEntries,
                    holidays,
                    monthComments) switch
                {
                    0 => "Needs Approval",
                    1 => "Approved",
                    2 => "Need Revision",
                    _ => "Not Submitted"
                };
            }

            var submissionStatusStr = statusByMonth[(weekStart.Year, weekStart.Month)];

            // Group by Date to match the new Weekly UI requirement
            var dayRows = new List<WeeklyDayRowDto>();

            for (int i = 0; i < 7; i++)
            {
                var currentDate = weekStart.AddDays(i);
                var dailyEntries = entries.Where(e => e.EntryDate == currentDate).ToList();
                
                var totalMinutes = dailyEntries.Sum(e => e.DurationMinutes);
                
                // Construct lists, skipping empty values
                var workEntries = dailyEntries.Where(e => e.ApplicationUsed != "SYSTEM").ToList();
                var projects = workEntries.Where(e => e.Project != null).Select(e => e.Project!.Name).Where(x => !string.IsNullOrEmpty(x)).Distinct().ToList();
                var apps = workEntries.Select(e => e.ApplicationUsed).Where(x => !string.IsNullOrEmpty(x) && x != "-").Distinct().ToList();
                var tasks = workEntries.Select(e => e.TaskDescription).Where(x => !string.IsNullOrEmpty(x) && x != "-").Distinct().ToList();
                var locations = workEntries.Select(e => MapLocation(e.Location)).Distinct().ToList();
                
                // Determine remark
                string remark = string.Empty;
                
                // Find if there is an explicit DayType mapping to holiday or leave
                var explicitRemark = dailyEntries.FirstOrDefault(e => e.DayType == "holiday" || e.DayType == "leave" || e.DayType == "off");
                if (explicitRemark != null) {
                    remark = explicitRemark.DayType == "holiday" ? "HOLIDAY" : 
                             explicitRemark.DayType == "leave" ? "PERSONAL LEAVE" : "OFF";
                }
                else
                {
                    var placeholder = dailyEntries.FirstOrDefault(e =>
                        e.DurationMinutes == 0 &&
                        e.ApplicationUsed == "SYSTEM" &&
                        (e.TaskDescription == "Public Holiday" || e.TaskDescription == "Day Off"));
                    remark = placeholder?.TaskDescription == "Public Holiday" ? "HOLIDAY"
                        : placeholder is not null ? "OFF"
                        : string.Empty;
                }

                var dayComment = comments.FirstOrDefault(c => c.CommentDate == currentDate)?.Comment;
                
                string dayStatus = "";
                if (totalMinutes > 0)
                {
                    var dayMonthStatus = statusByMonth.GetValueOrDefault((currentDate.Year, currentDate.Month), "Not Submitted");
                    if (dayMonthStatus == "Approved" || dayComment == "[APPROVED]") {
                        dayStatus = "Approved";
                    } else if (!string.IsNullOrEmpty(dayComment)) {
                        dayStatus = "Needs Revision";
                    } else {
                        dayStatus = "Needs Approval";
                    }
                }

                var dayLeaves = leavesByDate.GetValueOrDefault(currentDate, []);

                dayRows.Add(new WeeklyDayRowDto
                {
                    Date = currentDate.ToString("d-MMM"), // e.g. 2-Feb
                    DateKey = currentDate.ToString("yyyy-MM-dd"),
                    DayOfWeek = currentDate.DayOfWeek.ToString(),
                    Status = dayStatus,
                    TotalMinutes = totalMinutes,
                    TotalFormatted = FormatMinutes(totalMinutes),
                    Projects = projects,
                    AppsUsed = apps,
                    Tasks = tasks,
                    Locations = locations,
                    Remark = remark,
                    HasComment = !string.IsNullOrEmpty(dayComment) && dayComment != "[APPROVED]",
                    SupervisorComment = !string.IsNullOrEmpty(dayComment) && dayComment != "[APPROVED]" ? dayComment : string.Empty,
                    Leaves = dayLeaves
                });
            }

            var grandTotal = entries.Sum(e => e.DurationMinutes);
            var result = new WeeklyTimesheetResponseDto
            {
                WeekStart = weekStart.ToString("yyyy-MM-dd"),
                WeekEnd = weekEnd.ToString("yyyy-MM-dd"),
                GrandTotalMinutes = grandTotal,
                GrandTotalFormatted = FormatMinutes(grandTotal),
                SubmissionStatus = submissionStatusStr,
                Days = dayRows
            };

            return TimesheetApiResponse.Success("Weekly timesheet retrieved successfully.", result);
        }

        private static string MapLocation(int loc) => loc switch
        {
            0 => "AIA Central",
            1 => "WFH",
            2 => "Meeting Room",
            _ => "AIA Central"
        };

        private static string FormatMinutes(int minutes)
        {
            var h = minutes / 60;
            var m = minutes % 60;
            return h > 0 ? $"{h}.{m / 6} h" : "0.0 h"; // Formatting as 8.0 h
        }
    }
}

// ── Report View ───────────────────────────────────────────────────────────────

/// <summary>
/// Returns detailed monthly timesheet view for the Report page.
/// </summary>
public class GetReportTimesheetQuery(int year, int month, int? targetEmployeeId = null)
    : IRequest<ApiResponse<ReportTimesheetResponseDto>>
{
    public int Year { get; } = year;
    public int Month { get; } = month;
    public int? TargetEmployeeId { get; } = targetEmployeeId;

    public class Handler(
        ITimesheetEntryRepository entryRepository,
        ITimesheetSubmissionRepository submissionRepository,
        IApplicationDbContext appDbContext,
        ICurrentUserService currentUserService)
        : IRequestHandler<GetReportTimesheetQuery, ApiResponse<ReportTimesheetResponseDto>>
    {
        public async Task<ApiResponse<ReportTimesheetResponseDto>> Handle(
            GetReportTimesheetQuery request,
            CancellationToken cancellationToken)
        {
            if (request.Year is < 1900 or > 2100 || request.Month is < 1 or > 12)
            {
                return TimesheetApiResponse.Failed<ReportTimesheetResponseDto>("Invalid year or month.");
            }

            if (!TimesheetAuthorizationHelper.TryResolveTargetEmployeeId(
                currentUserService,
                request.TargetEmployeeId,
                out var employeeId,
                out var authError))
            {
                return TimesheetApiResponse.Failed<ReportTimesheetResponseDto>(authError!);
            }

            if (employeeId != currentUserService.EmployeeId &&
                !await TimesheetSupervisorScope.CanSupervisorAccessEmployeeAsync(appDbContext, currentUserService, employeeId, cancellationToken))
            {
                return TimesheetApiResponse.Failed<ReportTimesheetResponseDto>("Access denied. You are not authorized to view another supervisor's employee timesheet.");
            }
            
            // Get Employee info
            var employee = await appDbContext.Employee
                .Include(e => e.EmploymentInformation)
                .FirstOrDefaultAsync(e => e.Id == employeeId, cancellationToken);
            
            if (employee == null) return TimesheetApiResponse.Failed<ReportTimesheetResponseDto>("Employee not found");

            var entries = await entryRepository.GetEntriesByMonthAsync(employeeId, request.Year, request.Month);
            var submission = await submissionRepository.GetSubmissionAsync(employeeId, request.Year, request.Month);
            var holidays = await appDbContext.TimesheetHolidays
                .AsNoTracking()
                .Where(h => h.HolidayDate.Year == request.Year && !h.IsDeleted)
                .ToListAsync(cancellationToken);
            var holidayDates = holidays
                .Select(h => DateOnly.FromDateTime(h.HolidayDate))
                .ToHashSet();

            var effectiveStatus = -1;
            if (submission is not null)
            {
                var comments = await submissionRepository.GetCommentsBySubmissionAsync(submission.Id);
                effectiveStatus = TimesheetMonthlyApproval.GetEffectiveStatus(
                    submission.Status,
                    request.Year,
                    request.Month,
                    entries,
                    holidays,
                    comments);
            }

            var submissionStatusStr = effectiveStatus switch
            {
                0 => "Needs Approval",
                1 => "Approved",
                2 => "Need Revision",
                _ => "Not Submitted"
            };

            var supervisorName = await TimesheetSupervisorScope.ResolveSupervisorNameAsync(
                appDbContext,
                employee.EmploymentInformation,
                cancellationToken);

            int daysInMonth = DateTime.DaysInMonth(request.Year, request.Month);
            var monthStart = new DateOnly(request.Year, request.Month, 1);
            var monthEnd = new DateOnly(request.Year, request.Month, daysInMonth);
            var leavesByDate = await TimesheetLeaveResolver.GetLeavesByDateAsync(
                appDbContext,
                employeeId,
                monthStart,
                monthEnd,
                cancellationToken);
            var activeDates = entries.Select(e => e.EntryDate).Concat(leavesByDate.Keys).ToList();
            DateOnly? lastActiveDate = activeDates.Count > 0 ? activeDates.Max() : null;
            var dayRows = new List<WeeklyDayRowDto>();

            for (int i = 1; i <= daysInMonth; i++)
            {
                var currentDate = new DateOnly(request.Year, request.Month, i);
                var dailyEntries = entries.Where(e => e.EntryDate == currentDate).ToList();
                
                var totalMinutes = dailyEntries.Sum(e => e.DurationMinutes);
                
                var workEntries = dailyEntries.Where(e => e.ApplicationUsed != "SYSTEM").ToList();
                var projects = workEntries.Where(e => e.Project != null).Select(e => e.Project!.Name).Where(x => !string.IsNullOrEmpty(x)).Distinct().ToList();
                var apps = workEntries.Select(e => e.ApplicationUsed).Where(x => !string.IsNullOrEmpty(x) && x != "-").Distinct().ToList();
                var tasks = workEntries.Select(e => e.TaskDescription).Where(x => !string.IsNullOrEmpty(x) && x != "-").Distinct().ToList();
                var locations = workEntries.Select(e => MapLocation(e.Location)).Distinct().ToList();
                
                string remark = string.Empty;
                
                var explicitRemark = dailyEntries.FirstOrDefault(e => e.DayType == "holiday" || e.DayType == "leave" || e.DayType == "off");
                if (explicitRemark != null) {
                    remark = explicitRemark.DayType == "holiday" ? "HOLIDAY" : 
                             explicitRemark.DayType == "leave" ? "LEAVE" : "OFF";
                }
                else
                {
                    var placeholder = dailyEntries.FirstOrDefault(e =>
                        e.DurationMinutes == 0 &&
                        e.ApplicationUsed == "SYSTEM" &&
                        (e.TaskDescription == "Public Holiday" || e.TaskDescription == "Day Off"));
                    remark = placeholder?.TaskDescription == "Public Holiday" ? "HOLIDAY"
                        : placeholder is not null ? "OFF"
                        : string.Empty;
                }

                if (totalMinutes == 0 &&
                    string.IsNullOrEmpty(remark) &&
                    currentDate.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday) &&
                    holidayDates.Contains(currentDate) &&
                    (effectiveStatus == 1 || (lastActiveDate.HasValue && currentDate <= lastActiveDate.Value)))
                {
                    remark = "HOLIDAY";
                }

                var dayLeaves = leavesByDate.GetValueOrDefault(currentDate, []);
                if (string.IsNullOrEmpty(remark) && dayLeaves.Count > 0)
                {
                    var leaveRemark = TimesheetLeaveResolver.FormatLeaveRemark(dayLeaves);
                    if (!string.IsNullOrEmpty(leaveRemark))
                    {
                        remark = leaveRemark;
                    }
                }

                // Only display days that have actual entries, OFF/Holiday markers, or Leave data.
                if (totalMinutes == 0 && string.IsNullOrEmpty(remark) && dayLeaves.Count == 0) continue;

                dayRows.Add(new WeeklyDayRowDto
                {
                    Date = currentDate.ToString("d-MMM", CultureInfo.InvariantCulture), // e.g. 1-Feb
                    DateKey = currentDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    DayOfWeek = currentDate.DayOfWeek.ToString(),
                    TotalMinutes = totalMinutes,
                    TotalFormatted = FormatMinutes(totalMinutes),
                    Projects = projects,
                    AppsUsed = apps,
                    Tasks = tasks,
                    Locations = locations,
                    Remark = remark,
                    Leaves = dayLeaves
                });
            }

            var grandTotal = entries.Sum(e => e.DurationMinutes);
            var result = new ReportTimesheetResponseDto
            {
                Year = request.Year,
                Month = request.Month,
                MonthName = new DateTime(request.Year, request.Month, 1).ToString("MMMM", CultureInfo.InvariantCulture),
                SupervisorName = string.IsNullOrWhiteSpace(supervisorName) ? "-" : supervisorName,
                EmployeeName = employee.FullName,
                GrandTotalMinutes = grandTotal,
                GrandTotalFormatted = FormatMinutes(grandTotal),
                SubmissionStatus = submissionStatusStr,
                Days = dayRows
            };

            return TimesheetApiResponse.Success("Report timesheet retrieved successfully.", result);
        }

        private static string MapLocation(int loc) => loc switch
        {
            0 => "AIA Central",
            1 => "WFH",
            2 => "Meeting Room",
            _ => "AIA Central"
        };

        private static string FormatMinutes(int minutes)
        {
            var h = minutes / 60;
            var m = minutes % 60;
            return h > 0 ? $"{h}.{m / 6} h" : "0.0 h"; // Formatting as 8.0 h
        }
    }
}

// ── Monthly View ──────────────────────────────────────────────────────────────

/// <summary>
/// Returns monthly timesheet view with per-day cell data.
/// </summary>
public class GetMonthlyTimesheetQuery(int year, int month, int? targetEmployeeId = null)
    : IRequest<ApiResponse<MonthlyTimesheetResponseDto>>
{
    public int Year { get; } = year;
    public int Month { get; } = month;
    public int? TargetEmployeeId { get; } = targetEmployeeId;

    public class Handler(
        ITimesheetEntryRepository entryRepository,
        ITimesheetSubmissionRepository submissionRepository,
        ICurrentUserService currentUserService,
        IApplicationDbContext appDbContext)
        : IRequestHandler<GetMonthlyTimesheetQuery, ApiResponse<MonthlyTimesheetResponseDto>>
    {
        public async Task<ApiResponse<MonthlyTimesheetResponseDto>> Handle(
            GetMonthlyTimesheetQuery request,
            CancellationToken cancellationToken)
        {
            if (request.Year is < 1900 or > 2100 || request.Month is < 1 or > 12)
            {
                return TimesheetApiResponse.Failed<MonthlyTimesheetResponseDto>("Invalid year or month.");
            }

            if (!TimesheetAuthorizationHelper.TryResolveTargetEmployeeId(
                currentUserService,
                request.TargetEmployeeId,
                out var employeeId,
                out var authError))
            {
                return TimesheetApiResponse.Failed<MonthlyTimesheetResponseDto>(authError!);
            }

            if (employeeId != currentUserService.EmployeeId &&
                !await TimesheetSupervisorScope.CanSupervisorAccessEmployeeAsync(appDbContext, currentUserService, employeeId, cancellationToken))
            {
                return TimesheetApiResponse.Failed<MonthlyTimesheetResponseDto>("Access denied. You are not authorized to view another supervisor's employee timesheet.");
            }

            var entries = await entryRepository.GetEntriesByMonthAsync(employeeId, request.Year, request.Month);
            var submission = await submissionRepository.GetSubmissionAsync(employeeId, request.Year, request.Month);

            // Get remarks for this submission
            var comments = new List<HRManagement.Domain.Models.Tables.TimesheetDayComment>();
            if (submission != null)
            {
                comments = await appDbContext.TimesheetDayComments
                    .AsNoTracking()
                    .Where(c => c.SubmissionId == submission.Id && !c.IsDeleted)
                    .ToListAsync(cancellationToken);
            }

            // Fetch leaves for this month
            var monthStart = new DateOnly(request.Year, request.Month, 1);
            var monthEnd = new DateOnly(request.Year, request.Month, DateTime.DaysInMonth(request.Year, request.Month));
            var leavesByDate = await TimesheetLeaveResolver.GetLeavesByDateAsync(
                appDbContext,
                employeeId,
                monthStart,
                monthEnd,
                cancellationToken);

            // Build day cells
            var grouped = entries
                .GroupBy(e => e.EntryDate)
                .Select(dg => {
                    var remark = "";
                    var explicitRemark = dg.FirstOrDefault(e => e.DayType == "holiday" || e.DayType == "leave" || e.DayType == "off");
                    if (explicitRemark != null) {
                        remark = explicitRemark.DayType == "holiday" ? "HOLIDAY" : 
                                 explicitRemark.DayType == "leave" ? "PERSONAL LEAVE" : "OFF";
                    }
                    var cellDate = dg.Key;
                    var dayComment = comments.FirstOrDefault(c => c.CommentDate == cellDate)?.Comment ?? "";

                    return new MonthlyDayCellDto
                    {
                        Date = dg.Key.ToString("yyyy-MM-dd"),
                        TotalMinutes = dg.Sum(e => e.DurationMinutes),
                        ProjectMinutes = dg
                            .GroupBy(e => e.Project?.Name ?? string.Empty)
                            .ToDictionary(pg => pg.Key, pg => pg.Sum(e => e.DurationMinutes)),
                        Remark = remark,
                        SupervisorRemark = dayComment,
                        Leaves = leavesByDate.GetValueOrDefault(cellDate, [])
                    };
                })
                .ToList();

            var existingDates = grouped.Select(d => d.Date).ToHashSet(StringComparer.Ordinal);
            foreach (var (leaveDate, dayLeaves) in leavesByDate)
            {
                var dateKey = leaveDate.ToString("yyyy-MM-dd");
                if (!existingDates.Contains(dateKey))
                {
                    grouped.Add(new MonthlyDayCellDto
                    {
                        Date = dateKey,
                        TotalMinutes = 0,
                        Leaves = dayLeaves
                    });
                }
            }

            grouped = grouped.OrderBy(d => d.Date, StringComparer.Ordinal).ToList();

            var submissionStatusValue = submission?.Status ?? -1;
            if (submission is not null)
            {
                var holidays = await appDbContext.TimesheetHolidays
                    .AsNoTracking()
                    .Where(h => h.HolidayDate.Year == request.Year && !h.IsDeleted)
                    .ToListAsync(cancellationToken);
                submissionStatusValue = TimesheetMonthlyApproval.GetEffectiveStatus(
                    submission.Status,
                    request.Year,
                    request.Month,
                    entries,
                    holidays,
                    comments);
            }

            var submissionStatus = submissionStatusValue switch
            {
                0 => "Waiting for Approval",
                1 => "Approved",
                2 => "Need Revision",
                _ => "Not Submitted"
            };

            var result = new MonthlyTimesheetResponseDto
            {
                Year = request.Year,
                Month = request.Month,
                SubmissionId = submission?.Id,
                SubmissionStatus = submissionStatus,
                Days = grouped
            };

            return TimesheetApiResponse.Success("Monthly timesheet retrieved successfully.", result);

        }
    }
}
