using CSharpFunctionalExtensions;
using FluentValidation;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using HRManagement.Application.Commands.Timesheet;
using HRManagement.Application.Features.Timesheet;
using HRManagement.Application.Queries.Timesheet;
using HRManagement.Domain.Models.Payload.TimesheetDtos.Commands.Dto;
using HRManagement.Domain.Models.Payload.TimesheetDtos.Queries.Dto;
using HRManagement.Domain.Models.Response.Shared;

namespace HRManagement.Controllers;

[Authorize]
[ApiController]
[Route("api/timesheet")]
public class TimesheetEntriesController : ValidateController<TimesheetEntriesController>
{
    private readonly ILogger<TimesheetEntriesController> _logger;
    private readonly IMediator _mediator;
    private readonly ITimesheetExcelExporter _excelExporter;

    public TimesheetEntriesController(
        IMediator mediator,
        ILogger<TimesheetEntriesController> logger,
        ITimesheetExcelExporter excelExporter,
        IEnumerable<IValidator> validators) : base(validators, logger)
    {
        _mediator = mediator;
        _logger = logger;
        _excelExporter = excelExporter;
    }

    // Get timesheet view for a specific day
    [HttpGet("daily")]
    [ProducesResponseType(typeof(ApiResponse<DailyTimesheetResponseDto>), 200)]
    [ProducesResponseType(400)]
    [ProducesResponseType(401)]
    [ProducesResponseType(500)]
    public async Task<ActionResult<ApiResponse<DailyTimesheetResponseDto>>> GetDailyTimesheet(
        [FromQuery] string date,
        [FromQuery] int? targetEmployeeId)
    {
        var methodName = nameof(GetDailyTimesheet);
        _logger.LogInformation("Start {Service}.", methodName);

        var query = new GetDailyTimesheetQuery(date, targetEmployeeId);
        return await this.ValidateAndExecute<ApiResponse<DailyTimesheetResponseDto>>(query, async (q) =>
        {
            var result = await _mediator.Send((GetDailyTimesheetQuery)q);
            _logger.LogInformation("End {Service}.", methodName);
            return Result.Success(result);
        });
    }

    // Get timesheet view for a specific week period
    [HttpGet("weekly")]
    [ProducesResponseType(typeof(ApiResponse<WeeklyTimesheetResponseDto>), 200)]
    [ProducesResponseType(400)]
    [ProducesResponseType(401)]
    [ProducesResponseType(500)]
    public async Task<ActionResult<ApiResponse<WeeklyTimesheetResponseDto>>> GetWeeklyTimesheet(
        [FromQuery] string weekStartDate,
        [FromQuery] int? targetEmployeeId)
    {
        var methodName = nameof(GetWeeklyTimesheet);
        _logger.LogInformation("Start {Service}.", methodName);

        var query = new GetWeeklyTimesheetQuery(weekStartDate, targetEmployeeId);
        return await this.ValidateAndExecute<ApiResponse<WeeklyTimesheetResponseDto>>(query, async (q) =>
        {
            var result = await _mediator.Send((GetWeeklyTimesheetQuery)q);
            _logger.LogInformation("End {Service}.", methodName);
            return Result.Success(result);
        });
    }

    // Get timesheet view for an entire month grid
    [HttpGet("monthly")]
    [ProducesResponseType(typeof(ApiResponse<MonthlyTimesheetResponseDto>), 200)]
    [ProducesResponseType(400)]
    [ProducesResponseType(401)]
    [ProducesResponseType(500)]
    public async Task<ActionResult<ApiResponse<MonthlyTimesheetResponseDto>>> GetMonthlyTimesheet(
        [FromQuery] int year,
        [FromQuery] int month,
        [FromQuery] int? targetEmployeeId)
    {
        var methodName = nameof(GetMonthlyTimesheet);
        _logger.LogInformation("Start {Service}.", methodName);

        var query = new GetMonthlyTimesheetQuery(year, month, targetEmployeeId);
        return await this.ValidateAndExecute<ApiResponse<MonthlyTimesheetResponseDto>>(query, async (q) =>
        {
            var result = await _mediator.Send((GetMonthlyTimesheetQuery)q);
            _logger.LogInformation("End {Service}.", methodName);
            return Result.Success(result);
        });
    }

    // Get timesheet view for an entire month report list
    [HttpGet("report")]
    [ProducesResponseType(typeof(ApiResponse<ReportTimesheetResponseDto>), 200)]
    [ProducesResponseType(400)]
    [ProducesResponseType(401)]
    [ProducesResponseType(500)]
    public async Task<ActionResult<ApiResponse<ReportTimesheetResponseDto>>> GetReportTimesheet(
        [FromQuery] int year,
        [FromQuery] int month,
        [FromQuery] int? targetEmployeeId)
    {
        var methodName = nameof(GetReportTimesheet);
        _logger.LogInformation("Start {Service}.", methodName);

        var query = new GetReportTimesheetQuery(year, month, targetEmployeeId);
        return await this.ValidateAndExecute<ApiResponse<ReportTimesheetResponseDto>>(query, async (q) =>
        {
            var result = await _mediator.Send((GetReportTimesheetQuery)q);
            _logger.LogInformation("End {Service}.", methodName);
            return Result.Success(result);
        });
    }

    // Export monthly timesheet report as an official AIA Excel file
    [HttpGet("report/export")]
    [ProducesResponseType(typeof(FileContentResult), 200)]
    [ProducesResponseType(400)]
    [ProducesResponseType(401)]
    [ProducesResponseType(404)]
    [ProducesResponseType(500)]
    public async Task<IActionResult> ExportReportTimesheet(
        [FromQuery] int year,
        [FromQuery] int month,
        [FromQuery] int? targetEmployeeId)
    {
        var methodName = nameof(ExportReportTimesheet);
        _logger.LogInformation("Start {Service}.", methodName);

        if (year is < 1900 or > 2100 || month is < 1 or > 12)
        {
            return BadRequest(ApiResponse<object>.Fail("Invalid year or month.", StatusCodes.Status400BadRequest));
        }

        var result = await _mediator.Send(new GetReportTimesheetQuery(year, month, targetEmployeeId));
        if (result.IsError || result.Content is null)
        {
            var message = result.StatusMessage ?? "Could not load timesheet data.";
            if (message.Contains("Access denied", StringComparison.OrdinalIgnoreCase)
                || message.Contains("not authorized", StringComparison.OrdinalIgnoreCase))
            {
                return StatusCode(StatusCodes.Status403Forbidden, result);
            }
            if (message.Contains("not found", StringComparison.OrdinalIgnoreCase))
            {
                return NotFound(result);
            }

            return BadRequest(result);
        }

        if (!string.Equals(result.Content.SubmissionStatus, "Approved", StringComparison.OrdinalIgnoreCase))
        {
            return BadRequest(ApiResponse<object>.Fail(
                "Timesheet can only be exported to Excel after the full month has been approved by your supervisor.",
                StatusCodes.Status400BadRequest));
        }

        var bytes = _excelExporter.GenerateExcel(result.Content);
        var fileName = _excelExporter.BuildFileName(result.Content);

        _logger.LogInformation("End {Service}.", methodName);
        return File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
    }

    // Save or update all timesheet entries for a single day
    [HttpPost("entry")]
    [Authorize(Roles = "Employee")]
    [ProducesResponseType(typeof(ApiResponse<string>), 200)]
    [ProducesResponseType(400)]
    [ProducesResponseType(401)]
    [ProducesResponseType(500)]
    public async Task<ActionResult<ApiResponse<string>>> SaveDailyTimesheet(
        [FromBody] SaveDailyTimesheetRequestDto requestDto)
    {
        var methodName = nameof(SaveDailyTimesheet);
        _logger.LogInformation("Start {Service}.", methodName);

        var command = new SaveDailyTimesheetCommand(requestDto);
        return await this.ValidateAndExecute<ApiResponse<string>>(command, async (c) =>
        {
            var result = await _mediator.Send((SaveDailyTimesheetCommand)c);
            _logger.LogInformation("End {Service}.", methodName);
            return Result.Success(result);
        });
    }
}



