using HRManagement.Domain.Models.Tables;
using HRManagement.Application.Interfaces;
using HRManagement.MsSQL.Base;
using Microsoft.EntityFrameworkCore;

namespace HRManagement.MsSQL.Timesheet;

public class TimesheetEntryRepository(AppDbContext dbContext)
    : TimesheetBaseRepository<TimesheetEntry>(dbContext), ITimesheetEntryRepository
{
    public async Task<List<TimesheetEntry>> GetEntriesByDateAsync(int employeeId, DateOnly date)
    {
        var entries = await dbContext.TimesheetEntries
            .AsNoTracking()
            .Where(e => e.EmployeeId == employeeId && e.EntryDate == date && !e.IsDeleted)
            .ToListAsync();

        await HydrateEntriesAsync(entries);
        return entries;
    }

    public async Task<List<TimesheetEntry>> GetEntriesByMonthAsync(int employeeId, int year, int month)
    {
        var start = new DateOnly(year, month, 1);
        var end = start.AddMonths(1).AddDays(-1);

        var entries = await dbContext.TimesheetEntries
            .AsNoTracking()
            .Where(e => e.EmployeeId == employeeId && e.EntryDate >= start && e.EntryDate <= end && !e.IsDeleted)
            .OrderBy(e => e.EntryDate)
            .ToListAsync();

        await HydrateEntriesAsync(entries);
        return entries;
    }

    public async Task<List<TimesheetEntry>> GetEntriesByWeekAsync(int employeeId, DateOnly weekStart, DateOnly weekEnd)
    {
        var entries = await dbContext.TimesheetEntries
            .AsNoTracking()
            .Where(e => e.EmployeeId == employeeId && e.EntryDate >= weekStart && e.EntryDate <= weekEnd && !e.IsDeleted)
            .OrderBy(e => e.EntryDate)
            .ToListAsync();

        await HydrateEntriesAsync(entries);
        return entries;
    }

    public async Task SaveDailyEntriesAsync(int employeeId, DateOnly date, IEnumerable<TimesheetEntry> entries, int actionerId = 0)
    {
        var entryList = entries.ToList();

        async Task PersistAsync()
        {
            var existing = await dbContext.TimesheetEntries
                .Where(e => e.EmployeeId == employeeId && e.EntryDate == date && !e.IsDeleted)
                .ToListAsync();

            foreach (var old in existing)
            {
                old.SetDelete(actionerId);
            }

            if (entryList.Count > 0)
            {
                await dbContext.TimesheetEntries.AddRangeAsync(entryList);
            }
            await dbContext.SaveChangesAsync();
        }

        if (dbContext.Database.IsRelational())
        {
            var strategy = dbContext.Database.CreateExecutionStrategy();
            await strategy.ExecuteAsync(async () =>
            {
                await using var transaction = await dbContext.Database.BeginTransactionAsync();
                await PersistAsync();
                await transaction.CommitAsync();
            });
        }
        else
        {
            await PersistAsync();
        }
    }

    public async Task<List<DateOnly>> GetMissingEntryDatesAsync(int employeeId, int year, int month)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(7));
        var start = new DateOnly(year, month, 1);
        var end = (today.Year == year && today.Month == month) ? today : start.AddMonths(1).AddDays(-1);

        var startDateTime = start.ToDateTime(TimeOnly.MinValue);
        var endExclusiveDateTime = end.AddDays(1).ToDateTime(TimeOnly.MinValue);
        var lookbackStart = start.AddDays(-90).ToDateTime(TimeOnly.MinValue);

        var holidayDates = (await dbContext.TimesheetHolidays
            .AsNoTracking()
            .Where(h => !h.IsDeleted && h.HolidayDate >= startDateTime && h.HolidayDate < endExclusiveDateTime)
            .Select(h => h.HolidayDate)
            .ToListAsync())
            .Select(DateOnly.FromDateTime)
            .ToHashSet();

        var approvedFullLeaves = await dbContext.LeaveRequest
            .AsNoTracking()
            .Where(l =>
                l.RequesterId == employeeId &&
                l.IsDeleted == 0 &&
                l.LeaveStatus == (int)LeaveStatus.Approved &&
                l.DayAmount >= 1m &&
                l.LeaveStartDate < endExclusiveDateTime &&
                l.LeaveStartDate >= lookbackStart)
            .ToListAsync();

        var fullLeaveDates = new HashSet<DateOnly>();
        foreach (var leave in approvedFullLeaves)
        {
            var leaveStart = DateOnly.FromDateTime(leave.LeaveStartDate);
            var fullDays = (int)Math.Floor(leave.DayAmount);
            for (int i = 0; i < fullDays; i++)
            {
                var d = leaveStart.AddDays(i);
                if (d >= start && d <= end)
                {
                    fullLeaveDates.Add(d);
                }
            }
        }

        var allWorkingDays = new List<DateOnly>();
        for (var d = start; d <= end; d = d.AddDays(1))
        {
            if (d.DayOfWeek != DayOfWeek.Saturday
                && d.DayOfWeek != DayOfWeek.Sunday
                && !holidayDates.Contains(d)
                && !fullLeaveDates.Contains(d))
            {
                allWorkingDays.Add(d);
            }
        }

        var entries = await dbContext.TimesheetEntries
            .AsNoTracking()
            .Where(e => e.EmployeeId == employeeId && e.EntryDate >= start && e.EntryDate <= end && !e.IsDeleted)
            .Select(e => e.EntryDate)
            .Distinct()
            .ToListAsync();

        return allWorkingDays.Except(entries).OrderBy(d => d).ToList();
    }

    public async Task<List<TimesheetEntry>> GetAllEntriesByMonthForAllEmployeesAsync(int year, int month)
    {
        var start = new DateOnly(year, month, 1);
        var end = start.AddMonths(1).AddDays(-1);
        var entries = await dbContext.TimesheetEntries.AsNoTracking().Where(e => e.EntryDate >= start && e.EntryDate <= end && !e.IsDeleted).ToListAsync();
        await HydrateEntriesAsync(entries);
        return entries;
    }

    private async Task HydrateEntriesAsync(IEnumerable<TimesheetEntry> entries)
    {
        var entryList = entries as ICollection<TimesheetEntry> ?? entries.ToList();
        if (entryList.Count == 0) return;

        var pIds = entryList.Select(e => e.ProjectId).Distinct().ToList();
        var lIds = entryList.Select(e => e.ProjectLeadId).Distinct().ToList();
        var eIds = entryList.Select(e => e.EmployeeId).Distinct().ToList();
        var allEmployeeIds = lIds.Concat(eIds).Distinct().ToList();

        var projects = await dbContext.TimesheetProjects
            .AsNoTracking()
            .Where(p => pIds.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id);

        var employees = await dbContext.Employee
            .AsNoTracking()
            .Where(e => allEmployeeIds.Contains(e.Id))
            .ToDictionaryAsync(e => e.Id);

        foreach (var entry in entryList)
        {
            if (projects.TryGetValue(entry.ProjectId, out var project))
            {
                entry.Project = project;
            }
            if (employees.TryGetValue(entry.ProjectLeadId, out var lead))
            {
                entry.ProjectLead = lead;
            }
            if (employees.TryGetValue(entry.EmployeeId, out var emp))
            {
                entry.Employee = emp;
            }
        }
    }
}
