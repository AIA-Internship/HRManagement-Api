using HRManagement.Application.Interfaces;

namespace HRManagement.Application.Features.Timesheet;

/// <summary>
/// Centralizes target-employee access checks to prevent horizontal IDOR in Timesheet endpoints.
/// </summary>
public static class TimesheetAuthorizationHelper
{
    public static bool TryResolveTargetEmployeeId(
        ICurrentUserService currentUserService,
        int? targetEmployeeId,
        out int resolvedEmployeeId,
        out string? errorMessage)
    {
        var callerEmployeeId = currentUserService.EmployeeId;
        if (!targetEmployeeId.HasValue || targetEmployeeId.Value == callerEmployeeId)
        {
            resolvedEmployeeId = callerEmployeeId;
            errorMessage = null;
            return true;
        }

        var role = (currentUserService.Role ?? string.Empty).Trim();
        var isPrivileged = string.Equals(role, "Supervisor", StringComparison.OrdinalIgnoreCase)
            || string.Equals(role, "Admin", StringComparison.OrdinalIgnoreCase)
            || string.Equals(role, "HR", StringComparison.OrdinalIgnoreCase);

        if (!isPrivileged)
        {
            resolvedEmployeeId = 0;
            errorMessage = "Access denied. You are not authorized to view another employee's timesheet.";
            return false;
        }

        resolvedEmployeeId = targetEmployeeId.Value;
        errorMessage = null;
        return true;
    }
}
