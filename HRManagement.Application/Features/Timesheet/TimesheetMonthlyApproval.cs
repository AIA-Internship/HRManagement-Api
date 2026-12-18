using HRManagement.Domain.Models.Tables;

namespace HRManagement.Application.Features.Timesheet;

internal static class TimesheetMonthlyApproval
{
    public static HashSet<DateOnly> GetExpectedWorkingDays(
        int year,
        int month,
        IEnumerable<TimesheetEntry> entries,
        IEnumerable<TimesheetHoliday> holidays)
    {
        var holidayDates = holidays
            .Select(holiday => DateOnly.FromDateTime(holiday.HolidayDate))
            .ToHashSet();
        var nonWorkingEntryDates = entries
            .GroupBy(entry => entry.EntryDate)
            .Where(day => day.All(entry => entry.DurationMinutes <= 0))
            .Select(day => day.Key)
            .ToHashSet();

        var startDate = new DateOnly(year, month, 1);
        var endDate = startDate.AddMonths(1).AddDays(-1);
        var expectedDays = new HashSet<DateOnly>();

        for (var date = startDate; date <= endDate; date = date.AddDays(1))
        {
            if (date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday ||
                holidayDates.Contains(date) ||
                nonWorkingEntryDates.Contains(date))
            {
                continue;
            }

            expectedDays.Add(date);
        }

        return expectedDays;
    }

    public static bool IsFullyApproved(
        IEnumerable<DateOnly> expectedWorkingDays,
        IEnumerable<TimesheetDayComment> comments)
    {
        var approvedDates = comments
            .Where(comment => comment.Comment == "[APPROVED]")
            .Select(comment => comment.CommentDate)
            .ToHashSet();

        return expectedWorkingDays.Any() && expectedWorkingDays.All(approvedDates.Contains);
    }

    public static int GetEffectiveStatus(
        int storedStatus,
        int year,
        int month,
        IEnumerable<TimesheetEntry> entries,
        IEnumerable<TimesheetHoliday> holidays,
        IEnumerable<TimesheetDayComment> comments)
    {
        if (storedStatus == 2)
        {
            return 2;
        }

        var expectedWorkingDays = GetExpectedWorkingDays(year, month, entries, holidays);
        return IsFullyApproved(expectedWorkingDays, comments) ? 1 : 0;
    }
}
