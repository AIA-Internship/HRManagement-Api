using HRManagement.Application.Auth.Permissions;
using HRManagement.Application.Behaviors;
using HRManagement.Application.Features.Timesheet;
using HRManagement.Application.Interfaces;
using HRManagement.Application.Mappings;
using HRManagement.Application.Services;
using HRManagement.Domain.Interfaces;
using HRManagement.Domain.SeedWork;
using HRManagement.Extensions;
using HRManagement.MsSQL.Authentications;
using HRManagement.MsSQL.Base;
using HRManagement.MsSQL.Repositories;
using HRManagement.MsSQL.Services;
using HRManagement.MsSQL.Timesheet;

using FluentValidation;
using MediatR;

using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Azure;

namespace HRManagement.Api.Extensions
{
    public static class DependencyContainer
    {
        public static IServiceCollection RegisterServices(this IServiceCollection services, IConfiguration configuration)
        {
            var applicationAssembly = typeof(Application.AssemblyReference).Assembly;

            services.AddMediatR(cfg =>
            {
                cfg.RegisterServicesFromAssemblies(applicationAssembly);
            });

            services.AddValidatorsFromAssembly(applicationAssembly);
            services.AddAutoMapper(cfg => cfg.AddMaps(typeof(EmployeeMappingProfile).Assembly));

            services.AddScoped<IUnitOfWork, UnitOfWork>();
            services.AddScoped<IApplicationDbContext>(provider => provider.GetRequiredService<AppDbContext>());
            services.AddScoped<ICurrentUserService, CurrentUserService>();
            services.AddSingleton<IPasswordHasher, PasswordHasher>();

            services.Configure<AzureStorageOptions>(configuration.GetSection(AzureStorageOptions.SectionName));

            services.AddAzureClients(clientBuilder =>
            {
                var connectionString = configuration.GetValue<string>("AppSetting:AzureStorage:ConnectionString");
                clientBuilder.AddBlobServiceClient(connectionString);
            });

            // 3. Daftarkan FileStorageService milikmu
            services.AddScoped<IFileStorageService, FileStorageService>();

            services.AddScoped<IAuthorizationRepository, AuthorizationRepository>();
            services.AddScoped<IEmployeeRepository, EmployeeRepository>();
            services.AddScoped<ILookupRepository, LookupRepository>();
            services.AddScoped<IRequestRepository, RequestRepository>();
            services.AddScoped<IUserRepository, UserRepository>();
            services.AddScoped<ITimesheetProjectRepository, TimesheetProjectRepository>();
            services.AddScoped<ITimesheetEntryRepository, TimesheetEntryRepository>();
            services.AddScoped<ITimesheetSubmissionRepository, TimesheetSubmissionRepository>();
            services.AddScoped<ITodoTaskRepository, TodoTaskRepository>();

            services.AddSingleton<IAuthorizationHandler, PermissionHandler>();
            services.AddSingleton<IAuthorizationPolicyProvider, PermissionPolicyProvider>();

            services.AddTransient(typeof(IPipelineBehavior<,>), typeof(ValidationBehavior<,>));
            services.AddTransient(typeof(IPipelineBehavior<,>), typeof(LoggingPipelineBehavior<,>));

            services.AddScoped<JwtTokenHandler>();
            services.AddSingleton<ITimesheetExcelExporter, TimesheetExcelExporter>();
            services.AddScoped<ITimesheetEmailService, TimesheetEmailService>();
            services.AddHttpContextAccessor();

            return services;
        }
    }
}
