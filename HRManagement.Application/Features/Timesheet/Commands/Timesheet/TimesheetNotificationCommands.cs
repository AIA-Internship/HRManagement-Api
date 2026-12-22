using HRManagement.Application.Features.Timesheet;
using HRManagement.Application.Interfaces;
using HRManagement.Domain.Models.Response.Shared;
using HRManagement.Domain.Models.Tables;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HRManagement.Application.Commands.Timesheet;

internal static class SupervisorNotificationScope
{
    public static async Task<Employee?> ResolveActiveSupervisorAsync(
        IApplicationDbContext appDbContext,
        ICurrentUserService currentUserService,
        CancellationToken cancellationToken)
    {
        var email = currentUserService.Email?.Trim();
        if (!string.IsNullOrWhiteSpace(email))
        {
            var byEmail = await appDbContext.Employee
                .Include(e => e.Role)
                .AsNoTracking()
                .FirstOrDefaultAsync(e => e.EmployeeEmail == email && e.IsActive && !e.IsDeleted, cancellationToken);

            if (byEmail is not null && string.Equals(byEmail.Role?.Name, "Supervisor", StringComparison.OrdinalIgnoreCase))
            {
                return byEmail;
            }
        }

        var employeeId = currentUserService.EmployeeId;
        if (employeeId > 0)
        {
            var byId = await appDbContext.Employee
                .Include(e => e.Role)
                .AsNoTracking()
                .FirstOrDefaultAsync(e => e.Id == employeeId && e.IsActive && !e.IsDeleted, cancellationToken);

            if (byId is not null && string.Equals(byId.Role?.Name, "Supervisor", StringComparison.OrdinalIgnoreCase))
            {
                return byId;
            }
        }

        return null;
    }
}

public class MarkTimesheetNotificationReadCommand(int notificationId) : IRequest<ApiResponse<string>>
{
    public int NotificationId { get; } = notificationId;

    public class Handler(
        IApplicationDbContext appDbContext,
        ICurrentUserService currentUserService)
        : IRequestHandler<MarkTimesheetNotificationReadCommand, ApiResponse<string>>
    {
        public async Task<ApiResponse<string>> Handle(
            MarkTimesheetNotificationReadCommand request,
            CancellationToken cancellationToken)
        {
            var supervisor = await SupervisorNotificationScope.ResolveActiveSupervisorAsync(
                appDbContext,
                currentUserService,
                cancellationToken);
            if (supervisor is null)
            {
                return TimesheetApiResponse.Failed<string>("Akun Supervisor tidak ditemukan.");
            }

            var notification = await appDbContext.Notifications
                .FirstOrDefaultAsync(
                    n => n.Id == request.NotificationId
                        && n.RecipientEmployeeId == supervisor.Id
                        && n.Module == "TIMESHEET"
                        && !n.IsDeleted,
                    cancellationToken);

            if (notification is null)
            {
                return TimesheetApiResponse.Failed<string>("Notification not found.");
            }

            if (!notification.IsRead)
            {
                notification.MarkAsRead(currentUserService.UserId);
                await appDbContext.SaveChangesAsync(cancellationToken);
            }

            return TimesheetApiResponse.Success("Notification marked as read.", "Success");
        }
    }
}

public class MarkAllTimesheetNotificationsReadCommand : IRequest<ApiResponse<string>>
{
    public class Handler(
        IApplicationDbContext appDbContext,
        ICurrentUserService currentUserService)
        : IRequestHandler<MarkAllTimesheetNotificationsReadCommand, ApiResponse<string>>
    {
        public async Task<ApiResponse<string>> Handle(
            MarkAllTimesheetNotificationsReadCommand request,
            CancellationToken cancellationToken)
        {
            var supervisor = await SupervisorNotificationScope.ResolveActiveSupervisorAsync(
                appDbContext,
                currentUserService,
                cancellationToken);
            if (supervisor is null)
            {
                return TimesheetApiResponse.Failed<string>("Akun Supervisor tidak ditemukan.");
            }

            var unread = await appDbContext.Notifications
                .Where(n => n.RecipientEmployeeId == supervisor.Id
                    && n.Module == "TIMESHEET"
                    && !n.IsRead
                    && !n.IsDeleted)
                .ToListAsync(cancellationToken);

            if (unread.Count > 0)
            {
                var actionerId = currentUserService.UserId;
                foreach (var notification in unread)
                {
                    notification.MarkAsRead(actionerId);
                }

                await appDbContext.SaveChangesAsync(cancellationToken);
            }

            return TimesheetApiResponse.Success("All notifications marked as read.", "Success");
        }
    }
}
