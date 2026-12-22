using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using HRManagement.Application.Features.Timesheet;
using HRManagement.Application.Interfaces;
using HRManagement.Domain.Models.Payload.TimesheetDtos.Commands.Dto;
using HRManagement.Domain.Models.Response.Shared;
using HRManagement.Domain.Models.Tables;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HRManagement.Application.Commands.Timesheet
{
    public class BulkUpsertHolidaysCommand : IRequest<ApiResponse<string>>
    {
        public BulkUpsertHolidaysDto Dto { get; set; } = new();
        public int ActionerId { get; set; }
    }

    public class BulkUpsertHolidaysCommandHandler : IRequestHandler<BulkUpsertHolidaysCommand, ApiResponse<string>>
    {
        private readonly IApplicationDbContext _dbContext;
        private readonly ICurrentUserService _currentUserService;

        public BulkUpsertHolidaysCommandHandler(
            IApplicationDbContext dbContext,
            ICurrentUserService currentUserService)
        {
            _dbContext = dbContext;
            _currentUserService = currentUserService;
        }

        public async Task<ApiResponse<string>> Handle(BulkUpsertHolidaysCommand request, CancellationToken cancellationToken)
        {
            var actionerId = request.ActionerId > 0 ? request.ActionerId : _currentUserService.UserId;
            var holidaysToUpsert = request.Dto.Holidays;
            var existingHolidays = await _dbContext.TimesheetHolidays
                .ToListAsync(cancellationToken);

            var processedHolidays = new HashSet<TimesheetHoliday>();

            // 1. Process Updates & Adds
            foreach (var holidayDto in holidaysToUpsert)
            {
                // Find by ID first, or fallback to matching Date (to catch soft-deleted or existing dates)
                var existing = existingHolidays.FirstOrDefault(p =>
                    (holidayDto.Id.HasValue && p.Id == holidayDto.Id) ||
                    p.HolidayDate.Date == holidayDto.HolidayDate.Date);

                if (existing != null)
                {
                    existing.UpdateDetails(holidayDto.HolidayDate, holidayDto.HolidayName, holidayDto.Description, actionerId);
                    if (existing.IsDeleted)
                    {
                        existing.IsDeleted = false;
                        existing.MarkAsModified(actionerId);
                    }
                    processedHolidays.Add(existing);
                }
                else
                {
                    var newHoliday = new TimesheetHoliday(holidayDto.HolidayDate, holidayDto.HolidayName, holidayDto.Description, actionerId);
                    await _dbContext.TimesheetHolidays.AddAsync(newHoliday, cancellationToken);
                    existingHolidays.Add(newHoliday);
                    processedHolidays.Add(newHoliday);
                }
            }

            // 2. Process Deletions (Soft Delete)
            var holidaysToDelete = existingHolidays.Where(p => !p.IsDeleted && !processedHolidays.Contains(p)).ToList();

            foreach (var holiday in holidaysToDelete)
            {
                holiday.SetDelete(actionerId);
            }

            await _dbContext.SaveChangesAsync(cancellationToken);
            return TimesheetApiResponse.Success("Holidays updated successfully.", "Success");
        }
    }

    public class DeleteHolidayCommand : IRequest<ApiResponse<string>>
    {
        public int Id { get; set; }
        public int ActionerId { get; set; }
    }

    public class DeleteHolidayCommandHandler : IRequestHandler<DeleteHolidayCommand, ApiResponse<string>>
    {
        private readonly IApplicationDbContext _dbContext;
        private readonly ICurrentUserService _currentUserService;

        public DeleteHolidayCommandHandler(
            IApplicationDbContext dbContext,
            ICurrentUserService currentUserService)
        {
            _dbContext = dbContext;
            _currentUserService = currentUserService;
        }

        public async Task<ApiResponse<string>> Handle(DeleteHolidayCommand request, CancellationToken cancellationToken)
        {
            var actionerId = request.ActionerId > 0 ? request.ActionerId : _currentUserService.UserId;
            var holiday = await _dbContext.TimesheetHolidays
                .FirstOrDefaultAsync(h => h.Id == request.Id && !h.IsDeleted, cancellationToken);

            if (holiday == null) return TimesheetApiResponse.Failed<string>("Holiday not found.");

            holiday.SetDelete(actionerId);
            await _dbContext.SaveChangesAsync(cancellationToken);

            return TimesheetApiResponse.Success("Holiday deleted successfully.", "Success");
        }
    }
}
