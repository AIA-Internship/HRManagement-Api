using CSharpFunctionalExtensions;
using HRManagement.Application.Interfaces;
using HRManagement.Domain.Models.Payload.TimesheetDtos.Queries.Dto;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HRManagement.Application.Queries.Timesheet;

public sealed record GetSupervisorInternsQuery : IRequest<Result<List<InternLookupDto>>>;

internal sealed class GetSupervisorInternsQueryHandler(IApplicationDbContext appDbContext)
    : IRequestHandler<GetSupervisorInternsQuery, Result<List<InternLookupDto>>>
{
    public async Task<Result<List<InternLookupDto>>> Handle(
        GetSupervisorInternsQuery request,
        CancellationToken cancellationToken)
    {
        var interns = await appDbContext.Employee
            .AsNoTracking()
            .Where(employee =>
                employee.IsActive &&
                !employee.IsDeleted &&
                employee.Role.Name == "Employee")
            .OrderBy(employee => employee.FullName)
            .Select(employee => new InternLookupDto(employee.Id, employee.FullName))
            .ToListAsync(cancellationToken);

        return Result.Success(interns);
    }
}
