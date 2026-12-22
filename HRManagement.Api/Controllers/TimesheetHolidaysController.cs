using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Security.Claims;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CSharpFunctionalExtensions;
using FluentValidation;
using HRManagement.Application.Commands.Timesheet;
using HRManagement.Application.Interfaces;
using HRManagement.Application.Queries.Timesheet;
using HRManagement.Domain.Models.Payload.TimesheetDtos.Commands.Dto;
using HRManagement.Domain.Models.Payload.TimesheetDtos.Queries.Dto;
using HRManagement.Domain.Models.Response.Shared;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HRManagement.Controllers;

[Authorize]
[ApiController]
[Route("api/timesheet/holidays")]
public class TimesheetHolidaysController : ValidateController<TimesheetHolidaysController>
{
    private readonly IMediator _mediator;
    private readonly ILogger<TimesheetHolidaysController> _logger;
    private readonly ICurrentUserService _currentUserService;
    private readonly IHttpClientFactory _httpClientFactory;

    public TimesheetHolidaysController(
        IMediator mediator,
        ILogger<TimesheetHolidaysController> logger,
        ICurrentUserService currentUserService,
        IHttpClientFactory httpClientFactory,
        IEnumerable<IValidator> validators) : base(validators, logger)
    {
        _mediator = mediator;
        _logger = logger;
        _currentUserService = currentUserService;
        _httpClientFactory = httpClientFactory;
    }

    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<List<HolidayDto>>), 200)]
    [ProducesResponseType(401)]
    [ProducesResponseType(500)]
    public async Task<ActionResult<ApiResponse<List<HolidayDto>>>> GetHolidays([FromQuery] int year = 2026, [FromQuery] int month = 0)
    {
        var query = new HolidayQueries(year, month);
        return await this.ValidateAndExecute<ApiResponse<List<HolidayDto>>>(query, async (q) =>
        {
            var result = await _mediator.Send((HolidayQueries)q);
            return Result.Success(result);
        });
    }

    [HttpPut("bulk")]
    [Authorize(Roles = "Supervisor")]
    [ProducesResponseType(typeof(ApiResponse<string>), 200)]
    [ProducesResponseType(400)]
    [ProducesResponseType(401)]
    [ProducesResponseType(403)]
    [ProducesResponseType(500)]
    public async Task<ActionResult<ApiResponse<string>>> BulkUpsertHolidays([FromBody] BulkUpsertHolidaysDto dto)
    {
        var actionerId = ResolveActionerId();
        var command = new BulkUpsertHolidaysCommand { Dto = dto, ActionerId = actionerId };
        return await this.ValidateAndExecute<ApiResponse<string>>(command, async (c) =>
        {
            var result = await _mediator.Send((BulkUpsertHolidaysCommand)c);
            return Result.Success(result);
        });
    }

    [HttpDelete("{id:int}")]
    [Authorize(Roles = "Supervisor")]
    [ProducesResponseType(typeof(ApiResponse<string>), 200)]
    [ProducesResponseType(401)]
    [ProducesResponseType(403)]
    [ProducesResponseType(404)]
    [ProducesResponseType(500)]
    public async Task<ActionResult<ApiResponse<string>>> DeleteHoliday(int id)
    {
        var actionerId = ResolveActionerId();
        var command = new DeleteHolidayCommand { Id = id, ActionerId = actionerId };
        return await this.ValidateAndExecute<ApiResponse<string>>(command, async (c) =>
        {
            var result = await _mediator.Send((DeleteHolidayCommand)c);
            return Result.Success(result);
        });
    }

    [HttpGet("external")]
    [Authorize(Roles = "Supervisor")]
    [ProducesResponseType(200)]
    [ProducesResponseType(400)]
    [ProducesResponseType(401)]
    [ProducesResponseType(403)]
    [ProducesResponseType(502)]
    public async Task<ActionResult<object>> FetchExternalHolidays([FromQuery] int year, CancellationToken cancellationToken)
    {
        if (year is < 1900 or > 2100)
        {
            return BadRequest(ApiResponse<object>.Fail("Invalid year. Expected a value between 1900 and 2100.", StatusCodes.Status400BadRequest));
        }

        try
        {
            var client = _httpClientFactory.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(15);

            var url = $"https://date.nager.at/api/v3/PublicHolidays/{year}/ID";
            var response = await client.GetAsync(url, cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("External holiday API returned status {StatusCode} for year {Year}.", (int)response.StatusCode, year);
                return StatusCode(StatusCodes.Status502BadGateway, ApiResponse<object>.Fail("Failed to fetch holidays from external provider.", StatusCodes.Status502BadGateway));
            }

            var content = await response.Content.ReadAsStringAsync(cancellationToken);
            var json = JsonSerializer.Deserialize<object>(content);
            return Ok(json);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning("Timeout while fetching external holidays for year {Year}.", year);
            return StatusCode(StatusCodes.Status504GatewayTimeout, ApiResponse<object>.Fail("External holiday service timed out.", StatusCodes.Status504GatewayTimeout));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unexpected error while fetching external holidays for year {Year}.", year);
            return StatusCode(StatusCodes.Status502BadGateway, ApiResponse<object>.Fail("Unable to fetch holidays from external provider.", StatusCodes.Status502BadGateway));
        }
    }

    private int ResolveActionerId()
    {
        if (_currentUserService.UserId > 0)
        {
            return _currentUserService.UserId;
        }

        var userIdClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value
            ?? User.FindFirst("nameid")?.Value;
        return int.TryParse(userIdClaim, out var parsedId) ? parsedId : 0;
    }
}
