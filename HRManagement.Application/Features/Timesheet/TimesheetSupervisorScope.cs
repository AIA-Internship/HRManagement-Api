using HRManagement.Application.Interfaces;
using HRManagement.Domain.Models.Tables;
using Microsoft.EntityFrameworkCore;

namespace HRManagement.Application.Features.Timesheet;

/// <summary>
/// Centralizes Supervisor-to-Employee scoping for Timesheet queries and commands
/// so each supervisor only sees and manages their assigned employees.
/// </summary>
public static class TimesheetSupervisorScope
{
    public static async Task<Employee?> ResolveSupervisorAsync(
        IApplicationDbContext appDbContext,
        ICurrentUserService currentUserService,
        CancellationToken cancellationToken)
    {
        var employeeId = currentUserService.EmployeeId;
        var email = currentUserService.Email?.Trim();

        Employee? supervisor = null;
        if (employeeId > 0)
        {
            supervisor = await appDbContext.Employee
                .Include(e => e.Role)
                .AsNoTracking()
                .FirstOrDefaultAsync(e => e.Id == employeeId && e.IsActive && !e.IsDeleted, cancellationToken);
        }

        if (supervisor is null && !string.IsNullOrWhiteSpace(email))
        {
            supervisor = await appDbContext.Employee
                .Include(e => e.Role)
                .AsNoTracking()
                .FirstOrDefaultAsync(e => e.EmployeeEmail == email && e.IsActive && !e.IsDeleted, cancellationToken);
        }

        if (supervisor is null)
        {
            return null;
        }

        var roleName = supervisor.Role?.Name?.Trim();
        return string.Equals(roleName, "Supervisor", StringComparison.OrdinalIgnoreCase)
            ? supervisor
            : null;
    }

    public static bool IsAssignedToSupervisor(Employee? employee, Employee supervisor)
    {
        if (employee is null || !employee.IsActive || employee.IsDeleted)
        {
            return false;
        }

        if (!string.Equals(employee.Role?.Name?.Trim(), "Employee", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var empInfo = employee.EmploymentInformation;
        if (empInfo is null)
        {
            return false;
        }

        if (empInfo.SupervisorId is int assignedSupervisorId && assignedSupervisorId > 0)
        {
            return assignedSupervisorId == supervisor.Id;
        }

        var assignedSupervisorName = empInfo.SupervisorName?.Trim();
        var supervisorFullName = supervisor.FullName?.Trim();
        if (!string.IsNullOrWhiteSpace(assignedSupervisorName) && !string.IsNullOrWhiteSpace(supervisorFullName))
        {
            return string.Equals(assignedSupervisorName, supervisorFullName, StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }

    public static async Task<List<Employee>> GetAssignedInternsAsync(
        IApplicationDbContext appDbContext,
        Employee supervisor,
        int employeeRoleId,
        CancellationToken cancellationToken)
    {
        var candidates = await appDbContext.Employee
            .Include(e => e.EmploymentInformation)
            .Include(e => e.Role)
            .AsNoTracking()
            .Where(e => e.RoleId == employeeRoleId && e.IsActive && !e.IsDeleted)
            .ToListAsync(cancellationToken);

        return candidates
            .Where(e => IsAssignedToSupervisor(e, supervisor))
            .OrderBy(e => e.FullName)
            .ToList();
    }

    public static async Task<bool> CanSupervisorAccessEmployeeAsync(
        IApplicationDbContext appDbContext,
        ICurrentUserService currentUserService,
        int targetEmployeeId,
        CancellationToken cancellationToken)
    {
        var callerRole = (currentUserService.Role ?? string.Empty).Trim();
        if (string.Equals(callerRole, "Admin", StringComparison.OrdinalIgnoreCase)
            || string.Equals(callerRole, "HR", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var supervisor = await ResolveSupervisorAsync(appDbContext, currentUserService, cancellationToken);
        if (supervisor is null)
        {
            return false;
        }

        var targetEmployee = await appDbContext.Employee
            .Include(e => e.EmploymentInformation)
            .Include(e => e.Role)
            .AsNoTracking()
            .FirstOrDefaultAsync(e => e.Id == targetEmployeeId && e.IsActive && !e.IsDeleted, cancellationToken);

        return IsAssignedToSupervisor(targetEmployee, supervisor);
    }

    public static async Task<string?> ResolveSupervisorNameAsync(
        IApplicationDbContext appDbContext,
        EmploymentInformation? empInfo,
        CancellationToken cancellationToken)
    {
        if (empInfo?.SupervisorId is int supervisorId && supervisorId > 0)
        {
            var authoritativeName = await appDbContext.Employee
                .AsNoTracking()
                .Where(e => e.Id == supervisorId && !e.IsDeleted)
                .Select(e => e.FullName)
                .FirstOrDefaultAsync(cancellationToken);

            if (!string.IsNullOrWhiteSpace(authoritativeName))
            {
                return authoritativeName.Trim();
            }
        }

        var fallbackName = empInfo?.SupervisorName?.Trim();
        return string.IsNullOrWhiteSpace(fallbackName) ? null : fallbackName;
    }
}
