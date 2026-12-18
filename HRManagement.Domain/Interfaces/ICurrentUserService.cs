namespace HRManagement.Application.Interfaces;

public interface ICurrentUserService
{
    int UserId { get; }
    int EmployeeId { get; }
    string? Email  { get; }
    string? Role { get; }
}
