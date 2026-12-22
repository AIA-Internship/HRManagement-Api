using HRManagement.Application.Interfaces;
using HRManagement.Domain.Models.Payload.TimesheetDtos.Queries.Dto;
using HRManagement.Domain.Models.Tables;
using Microsoft.EntityFrameworkCore;

namespace HRManagement.Application.Features.Timesheet;

/// <summary>
/// Resolves LeaveManagement leave requests into per-day Timesheet overlays without altering LeaveManagement data.
/// </summary>
public static class TimesheetLeaveResolver
{
    public static async Task<Dictionary<DateOnly, List<TimesheetLeaveDayDto>>> GetLeavesByDateAsync(
        IApplicationDbContext appDbContext,
        int employeeId,
        DateOnly rangeStart,
        DateOnly rangeEnd,
        CancellationToken cancellationToken)
    {
        var rangeEndExclusive = rangeEnd.AddDays(1).ToDateTime(TimeOnly.MinValue);
        var lookbackStart = rangeStart.AddDays(-90).ToDateTime(TimeOnly.MinValue);

        var requests = await appDbContext.LeaveRequest
            .AsNoTracking()
            .Where(l =>
                l.RequesterId == employeeId &&
                l.IsDeleted == 0 &&
                (l.LeaveStatus == (int)LeaveStatus.Approved || l.LeaveStatus == (int)LeaveStatus.Pending) &&
                l.LeaveStartDate < rangeEndExclusive &&
                l.LeaveStartDate >= lookbackStart)
            .ToListAsync(cancellationToken);

        return ExpandLeavesByDate(requests, rangeStart, rangeEnd);
    }

    public static Dictionary<DateOnly, List<TimesheetLeaveDayDto>> ExpandLeavesByDate(
        IEnumerable<LeaveRequestModel> requests,
        DateOnly rangeStart,
        DateOnly rangeEnd)
    {
        var result = new Dictionary<DateOnly, List<TimesheetLeaveDayDto>>();

        foreach (var req in requests)
        {
            if (req.IsDeleted != 0)
            {
                continue;
            }

            if (req.LeaveStatus != (int)LeaveStatus.Approved && req.LeaveStatus != (int)LeaveStatus.Pending)
            {
                continue;
            }

            var startDate = DateOnly.FromDateTime(req.LeaveStartDate);
            var spanDays = req.DayAmount <= 1m ? 1 : (int)Math.Ceiling(req.DayAmount);
            var endDate = startDate.AddDays(spanDays - 1);

            if (endDate < rangeStart || startDate > rangeEnd)
            {
                continue;
            }

            var effectiveStart = startDate > rangeStart ? startDate : rangeStart;
            var effectiveEnd = endDate < rangeEnd ? endDate : rangeEnd;

            var leaveType = req.LeaveType switch
            {
                (int)LeaveType.Paid_Leave => "Paid Leave",
                (int)LeaveType.Unpaid_Leave => "Unpaid Leave",
                _ => "Leave"
            };

            var description = (req.LeaveDescription ?? string.Empty).Trim();
            var status = req.LeaveStatus == (int)LeaveStatus.Approved ? "Approved" : "Pending";

            for (var d = effectiveStart; d <= effectiveEnd; d = d.AddDays(1))
            {
                var isHalfDay = (req.DayAmount > 0m && req.DayAmount < 1m)
                    || (req.DayAmount % 1m != 0m && d == endDate);

                var displayLabel = isHalfDay
                    ? (leaveType == "Leave" ? "Half-Day Leave" : $"Half-Day {leaveType}")
                    : leaveType;

                if (!result.TryGetValue(d, out var dayLeaves))
                {
                    dayLeaves = new List<TimesheetLeaveDayDto>();
                    result[d] = dayLeaves;
                }

                dayLeaves.Add(new TimesheetLeaveDayDto
                {
                    LeaveId = req.LeaveId,
                    Date = d.ToString("yyyy-MM-dd"),
                    LeaveType = leaveType,
                    DisplayLabel = displayLabel,
                    Description = description,
                    DayAmount = req.DayAmount,
                    IsHalfDay = isHalfDay,
                    Status = status
                });
            }
        }

        foreach (var dayLeaves in result.Values)
        {
            dayLeaves.Sort((a, b) =>
            {
                var statusOrder = string.Compare(
                    a.Status == "Approved" ? "0" : "1",
                    b.Status == "Approved" ? "0" : "1",
                    StringComparison.Ordinal);
                return statusOrder != 0 ? statusOrder : a.LeaveId.CompareTo(b.LeaveId);
            });
        }

        return result;
    }

    public static string FormatLeaveRemark(IEnumerable<TimesheetLeaveDayDto> leaves)
    {
        var approved = leaves
            .Where(l => string.Equals(l.Status, "Approved", StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (approved.Count == 0)
        {
            return string.Empty;
        }

        return string.Join("; ", approved.Select(l =>
            string.IsNullOrWhiteSpace(l.Description)
                ? l.DisplayLabel
                : $"{l.DisplayLabel} - {l.Description}"));
    }
}
