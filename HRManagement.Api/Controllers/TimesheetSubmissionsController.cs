using CSharpFunctionalExtensions;
using FluentValidation;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using HRManagement.Application.Commands.Timesheet;
using HRManagement.Application.Queries.Timesheet;
using HRManagement.Domain.Models.Payload.TimesheetDtos.Commands.Dto;
using HRManagement.Domain.Models.Payload.TimesheetDtos.Queries.Dto;
using HRManagement.Domain.Models.Response.Shared;

namespace HRManagement.Controllers;

[Authorize]
[ApiController]
[Route("api/timesheet")]
public class TimesheetSubmissionsController : ValidateController<TimesheetSubmissionsController>
{
    private readonly ILogger<TimesheetSubmissionsController> _logger;
    private readonly IMediator _mediator;

    public TimesheetSubmissionsController(
        IMediator mediator,
        ILogger<TimesheetSubmissionsController> logger,
        IEnumerable<IValidator> validators) : base(validators, logger)
    {
        _mediator = mediator;
        _logger = logger;
    }

    // Submits the currently active month's timesheet for supervisor review
    [HttpPost("submit")]
    [Authorize(Roles = "Employee")]
    [ProducesResponseType(typeof(ApiResponse<string>), 200)]
    [ProducesResponseType(400)]
    [ProducesResponseType(401)]
    [ProducesResponseType(500)]
    public async Task<ActionResult<ApiResponse<string>>> SubmitTimesheet(
        [FromBody] SubmitTimesheetRequestDto requestDto)
    {
        var methodName = nameof(SubmitTimesheet);
        _logger.LogInformation("Start {Service}.", methodName);

        var command = new SubmitTimesheetCommand(requestDto);
        return await this.ValidateAndExecute<ApiResponse<string>>(command, async (c) =>
        {
            var result = await _mediator.Send((SubmitTimesheetCommand)c);
            _logger.LogInformation("End {Service}.", methodName);
            return Result.Success(result);
        });
    }

    // Checks the submission state for a specific month (Draft, Waiting, Approved, Revision)
    [HttpGet("submission/status")]
    [Authorize(Roles = "Employee")]
    [ProducesResponseType(typeof(ApiResponse<SubmissionStatusDto>), 200)]
    [ProducesResponseType(401)]
    [ProducesResponseType(500)]
    public async Task<ActionResult<ApiResponse<SubmissionStatusDto>>> GetSubmissionStatus(
        [FromQuery] int year,
        [FromQuery] int month)
    {
        var methodName = nameof(GetSubmissionStatus);
        _logger.LogInformation("Start {Service}.", methodName);

        var query = new GetSubmissionStatusQuery(year, month);
        return await this.ValidateAndExecute<ApiResponse<SubmissionStatusDto>>(query, async (q) =>
        {
            var result = await _mediator.Send((GetSubmissionStatusQuery)q);
            _logger.LogInformation("End {Service}.", methodName);
            return Result.Success(result);
        });
    }

    // Read list of past monthly submissions by the employee
    [HttpGet("submission/history")]
    [Authorize(Roles = "Employee")]
    [ProducesResponseType(typeof(ApiResponse<List<SubmissionHistoryItemDto>>), 200)]
    [ProducesResponseType(401)]
    [ProducesResponseType(500)]
    public async Task<ActionResult<ApiResponse<List<SubmissionHistoryItemDto>>>> GetSubmissionHistory()
    {
        var methodName = nameof(GetSubmissionHistory);
        _logger.LogInformation("Start {Service}.", methodName);

        var query = new GetSubmissionHistoryQuery();
        return await this.ValidateAndExecute<ApiResponse<List<SubmissionHistoryItemDto>>>(query, async (q) =>
        {
            var result = await _mediator.Send((GetSubmissionHistoryQuery)q);
            _logger.LogInformation("End {Service}.", methodName);
            return Result.Success(result);
        });
    }

    // Generates overview report for supervisors to see pending approvals
    [HttpGet("supervisor/report")]
    [Authorize(Roles = "Supervisor")]
    [ProducesResponseType(typeof(ApiResponse<SupervisorApprovalReportDto>), 200)]

    [ProducesResponseType(401)]
    [ProducesResponseType(500)]
    public async Task<ActionResult<ApiResponse<SupervisorApprovalReportDto>>> GetApprovalReport()
    {
        var methodName = nameof(GetApprovalReport);
        _logger.LogInformation("Start {Service}.", methodName);

        var query = new GetApprovalReportQuery();
        return await this.ValidateAndExecute<ApiResponse<SupervisorApprovalReportDto>>(query, async (q) =>
        {
            var result = await _mediator.Send((GetApprovalReportQuery)q);
            _logger.LogInformation("End {Service}.", methodName);
            return Result.Success(result);
        });
    }

    // Returns pending timesheet approval notifications for the header bell dropdown
    [HttpGet("supervisor/notifications")]
    [Authorize(Roles = "Supervisor")]
    [ProducesResponseType(typeof(ApiResponse<SupervisorTimesheetNotificationsDto>), 200)]
    [ProducesResponseType(401)]
    [ProducesResponseType(500)]
    public async Task<ActionResult<ApiResponse<SupervisorTimesheetNotificationsDto>>> GetSupervisorNotifications()
    {
        var methodName = nameof(GetSupervisorNotifications);
        _logger.LogInformation("Start {Service}.", methodName);

        var query = new GetSupervisorNotificationsQuery();
        return await this.ValidateAndExecute<ApiResponse<SupervisorTimesheetNotificationsDto>>(query, async (q) =>
        {
            var result = await _mediator.Send((GetSupervisorNotificationsQuery)q);
            _logger.LogInformation("End {Service}.", methodName);
            return Result.Success(result);
        });
    }

    // Marks a single timesheet notification as read in the database
    [HttpPost("supervisor/notifications/{id:int}/read")]
    [Authorize(Roles = "Supervisor")]
    [ProducesResponseType(typeof(ApiResponse<string>), 200)]
    [ProducesResponseType(401)]
    [ProducesResponseType(500)]
    public async Task<ActionResult<ApiResponse<string>>> MarkNotificationRead(int id)
    {
        var methodName = nameof(MarkNotificationRead);
        _logger.LogInformation("Start {Service}.", methodName);

        var command = new MarkTimesheetNotificationReadCommand(id);
        return await this.ValidateAndExecute<ApiResponse<string>>(command, async (c) =>
        {
            var result = await _mediator.Send((MarkTimesheetNotificationReadCommand)c);
            _logger.LogInformation("End {Service}.", methodName);
            return Result.Success(result);
        });
    }

    // Marks all unread timesheet notifications for the logged-in supervisor as read
    [HttpPost("supervisor/notifications/read-all")]
    [Authorize(Roles = "Supervisor")]
    [ProducesResponseType(typeof(ApiResponse<string>), 200)]
    [ProducesResponseType(401)]
    [ProducesResponseType(500)]
    public async Task<ActionResult<ApiResponse<string>>> MarkAllNotificationsRead()
    {
        var methodName = nameof(MarkAllNotificationsRead);
        _logger.LogInformation("Start {Service}.", methodName);

        var command = new MarkAllTimesheetNotificationsReadCommand();
        return await this.ValidateAndExecute<ApiResponse<string>>(command, async (c) =>
        {
            var result = await _mediator.Send((MarkAllTimesheetNotificationsReadCommand)c);
            _logger.LogInformation("End {Service}.", methodName);
            return Result.Success(result);
        });
    }

    // Get specific employee submission data with calendar breakdown for review
    [HttpGet("supervisor/review/{submissionId:int}")]
    [Authorize(Roles = "Supervisor")]
    [ProducesResponseType(typeof(ApiResponse<SupervisorReviewResponseDto>), 200)]
    [ProducesResponseType(401)]
    [ProducesResponseType(404)]
    [ProducesResponseType(500)]
    public async Task<ActionResult<ApiResponse<SupervisorReviewResponseDto>>> GetTimesheetReview(int submissionId)
    {
        var methodName = nameof(GetTimesheetReview);
        _logger.LogInformation("Start {Service}.", methodName);

        var query = new GetTimesheetReviewQuery(submissionId);
        return await this.ValidateAndExecute<ApiResponse<SupervisorReviewResponseDto>>(query, async (q) =>
        {
            var result = await _mediator.Send((GetTimesheetReviewQuery)q);
            _logger.LogInformation("End {Service}.", methodName);
            return Result.Success(result);
        });
    }

    // Get employee submission data by ID/Month/Year (Allows review before official submission)
    [HttpGet("supervisor/review/anytime")]
    [Authorize(Roles = "Supervisor")]
    [ProducesResponseType(typeof(ApiResponse<SupervisorReviewResponseDto>), 200)]
    [ProducesResponseType(401)]
    [ProducesResponseType(500)]
    public async Task<ActionResult<ApiResponse<SupervisorReviewResponseDto>>> GetTimesheetReviewAnytime(
        [FromQuery] int employeeId, [FromQuery] int month, [FromQuery] int year)
    {
        var methodName = nameof(GetTimesheetReviewAnytime);
        _logger.LogInformation("Start {Service}.", methodName);

        var query = new GetTimesheetReviewQuery(employeeId, month, year);
        return await this.ValidateAndExecute<ApiResponse<SupervisorReviewResponseDto>>(query, async (q) =>
        {
            var result = await _mediator.Send((GetTimesheetReviewQuery)q);
            _logger.LogInformation("End {Service}.", methodName);
            return Result.Success(result);
        });
    }


    // Set submission status to approved ( Supervisor only )
    [HttpPost("supervisor/approve")]
    [Authorize(Roles = "Supervisor")]
    [ProducesResponseType(typeof(ApiResponse<string>), 200)]
    [ProducesResponseType(400)]
    [ProducesResponseType(401)]
    [ProducesResponseType(500)]
    public async Task<ActionResult<ApiResponse<string>>> ApproveTimesheet(
        [FromBody] ApproveTimesheetRequestDto requestDto)
    {
        var methodName = nameof(ApproveTimesheet);
        _logger.LogInformation("Start {Service}.", methodName);

        var command = new ApproveTimesheetCommand(requestDto);
        return await this.ValidateAndExecute<ApiResponse<string>>(command, async (c) =>
        {
            var result = await _mediator.Send((ApproveTimesheetCommand)c);
            _logger.LogInformation("End {Service}.", methodName);
            return Result.Success(result);
        });
    }

    // Set submission status back with revision note ( Supervisor only )
    [HttpPost("supervisor/revision")]
    [Authorize(Roles = "Supervisor")]
    [ProducesResponseType(typeof(ApiResponse<string>), 200)]
    [ProducesResponseType(400)]
    [ProducesResponseType(401)]
    [ProducesResponseType(500)]
    public async Task<ActionResult<ApiResponse<string>>> GiveRevision(
        [FromBody] GiveRevisionRequestDto requestDto)
    {
        var methodName = nameof(GiveRevision);
        _logger.LogInformation("Start {Service}.", methodName);

        var command = new GiveRevisionCommand(requestDto);
        return await this.ValidateAndExecute<ApiResponse<string>>(command, async (c) =>
        {
            var result = await _mediator.Send((GiveRevisionCommand)c);
            _logger.LogInformation("End {Service}.", methodName);
            return Result.Success(result);
        });
    }

    // Submit full review evaluation (evaluates per-day checks and remarks)
    [HttpPost("supervisor/review/submit")]
    [Authorize(Roles = "Supervisor")]
    [ProducesResponseType(typeof(ApiResponse<string>), 200)]
    [ProducesResponseType(400)]
    [ProducesResponseType(401)]
    [ProducesResponseType(500)]
    public async Task<ActionResult<ApiResponse<string>>> SubmitSupervisorReview(
        [FromBody] SubmitSupervisorReviewRequestDto requestDto)
    {
        var methodName = nameof(SubmitSupervisorReview);
        _logger.LogInformation("Start {Service}.", methodName);

        var command = new SubmitSupervisorReviewCommand(requestDto);
        return await this.ValidateAndExecute<ApiResponse<string>>(command, async (c) =>
        {
            var result = await _mediator.Send((SubmitSupervisorReviewCommand)c);
            _logger.LogInformation("End {Service}.", methodName);
            return Result.Success(result);
        });
    }
}



