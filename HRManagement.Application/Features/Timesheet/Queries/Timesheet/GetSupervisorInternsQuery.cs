using CSharpFunctionalExtensions;
using HRManagement.Application.Features.Timesheet;
using HRManagement.Application.Interfaces;
using HRManagement.Domain.Models.Payload.TimesheetDtos.Queries.Dto;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HRManagement.Application.Queries.Timesheet;

public sealed record GetSupervisorInternsQuery : IRequest<Result<List<InternLookupDto>>>;

internal sealed class GetSupervisorInternsQueryHandler(
    IApplicationDbContext appDbContext,
    ICurrentUserService currentUserService)
    : IRequestHandler<GetSupervisorInternsQuery, Result<List<InternLookupDto>>>
{
    public async Task<Result<List<InternLookupDto>>> Handle(
        GetSupervisorInternsQuery request,
        CancellationToken cancellationToken)
    {
        var supervisor = await TimesheetSupervisorScope.ResolveSupervisorAsync(
            appDbContext,
            currentUserService,
            cancellationToken);
        if (supervisor is null)
        {
            return Result.Failure<List<InternLookupDto>>("Supervisor account not found or unauthorized.");
        }

        var employeeRole = await appDbContext.Roles
            .AsNoTracking()
            .FirstOrDefaultAsync(r => r.Name == "Employee", cancellationToken);
        if (employeeRole is null)
        {
            return Result.Success(new List<InternLookupDto>());
        }

        var assignedInterns = await TimesheetSupervisorScope.GetAssignedInternsAsync(
            appDbContext,
            supervisor,
            employeeRole.Id,
            cancellationToken);

        var interns = assignedInterns
            .OrderBy(employee => employee.FullName)
            .Select(employee => new InternLookupDto(employee.Id, employee.FullName))
            .ToList();

        return Result.Success(interns);
    }
}
