using HRManagement.Application.Interfaces;
using HRManagement.Domain.Models.Tables;

using Microsoft.EntityFrameworkCore;

namespace HRManagement.MsSQL.Base;

public class AppDbContext : DbContext, IApplicationDbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }
    
    public virtual DbSet<Users> Users { get; set; }
    public virtual DbSet<Roles> Roles { get; set; }
    public virtual DbSet<Permission> Permission { get; set; }
    public virtual DbSet<RolePermission> RolePermission { get; set; }
    public virtual DbSet<Lookup> Lookup { get; set; }

    public virtual DbSet<Employee> Employee { get; set; }
    public virtual DbSet<EmergencyContact> EmergencyContact { get; set; }
    public virtual DbSet<EmployeeUpdateRequest> EmployeeUpdateRequest { get; set; }
    public virtual DbSet<EmploymentInformation> EmploymentInformation { get; set; }
    public virtual DbSet<EmployeeAttachment> EmployeeAttachment { get; set; }

    public virtual DbSet<TimesheetProject> TimesheetProjects { get; set; }
    public virtual DbSet<TimesheetHoliday> TimesheetHolidays { get; set; }
    public virtual DbSet<TimesheetEntry> TimesheetEntries { get; set; }
    public virtual DbSet<TimesheetSubmission> TimesheetSubmissions { get; set; }
    public virtual DbSet<TimesheetDayComment> TimesheetDayComments { get; set; }
    public virtual DbSet<TodoTask> TodoTasks { get; set; }
    public virtual DbSet<Notification> Notifications { get; set; }

    public virtual DbSet<LeaveAttachment> LeaveAttachment { get; set; }
    public virtual DbSet<LeaveRequestModel> LeaveRequest { get; set; }
    public virtual DbSet<LeaveRequestHistory> LeaveRequestHistory { get; set; }
    public virtual DbSet<LeaveBalanceModel> LeaveBalanceModel { get; set; }
    public virtual DbSet<LeaveTableConfig> LeaveTableConfig { get; set; }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);

        foreach (var entityType in modelBuilder.Model.GetEntityTypes())
        {
            if (typeof(BaseTable).IsAssignableFrom(entityType.ClrType))
            {
                var keyType = entityType.ClrType.Name.StartsWith("Timesheet", StringComparison.Ordinal)
                    || entityType.ClrType.Name.StartsWith("Todo", StringComparison.Ordinal)
                    ? typeof(long)
                    : typeof(int);
                modelBuilder.Entity(entityType.ClrType).Property("CreatedBy").HasConversion(keyType);
                modelBuilder.Entity(entityType.ClrType).Property("ModifiedBy").HasConversion(keyType);
            }
        }
    }
}
