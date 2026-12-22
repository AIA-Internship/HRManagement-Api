using HRManagement.Application.Features.Timesheet;
using HRManagement.Domain.Interfaces;
using HRManagement.Domain.Models.Payload.EmployeeDtos.Commands.Dto;
using HRManagement.Application.Interfaces;
using HRManagement.Domain.Models.Response.Shared;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HRManagement.Application.Commands;

public record ResetPasswordCommand(ResetPasswordRequestDto request) : IRequest<ApiResponse<string>>;

public class ResetPasswordHandler : IRequestHandler<ResetPasswordCommand, ApiResponse<string>>
{
    private readonly IApplicationDbContext _context;
    private readonly IPasswordHasher _hasher; 
    
    public ResetPasswordHandler(IApplicationDbContext context, IPasswordHasher hasher)
    {
        _context = context;
        _hasher = hasher;
    }

    public async Task<ApiResponse<string>> Handle(ResetPasswordCommand request, CancellationToken cancellationToken)
    {
        var user = await _context.Users
            .FirstOrDefaultAsync(u => u.EmployeeEmail == request.request.Email, cancellationToken);

        if (user == null) return TimesheetApiResponse.Failed<string>("Users not found.");

        var newHashPassword = _hasher.Hash(request.request.NewPassword);
        
        user.ChangePassword(newHashPassword, user.Id);
        
        await _context.SaveChangesAsync(cancellationToken);
        return TimesheetApiResponse.Success("Password reset successfully.");
    }
}






