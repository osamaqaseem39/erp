using ERP.Api.OpenApi;
using ERP.Api.Security;
using ERP.Api.Security.Permissions;
using ERP.Application.HRM;
using ERP.Shared.DTOs.HRM;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ERP.Api.Controllers.HRM;

[ApiController]
[Route("api/hrm/holiday-calendars")]
[Authorize]
[PermissionResource("hrm.holidayCalendars")]
[ProducesBadRequest]
[ProducesUnauthorized]
[ProducesForbidden]
[ProducesNotFound]
public class HolidayCalendarController : ERP.Api.Abstractions.ControllerBase
{
    private readonly IHolidayService _service;

    public HolidayCalendarController(IHolidayService service, ILogger<HolidayCalendarController> logger) : base(logger) => _service = service;

    [HttpGet]
    [ProducesResponseType(typeof(IEnumerable<HolidayCalendarDto>), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> List() => Ok(await _service.ListCalendarsAsync(HttpContext.RequireTenantId()));

    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(HolidayCalendarDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Get(Guid id)
    {
        var row = await _service.GetCalendarAsync(id, HttpContext.RequireTenantId());
        return row == null ? NotFound() : Ok(row);
    }

    [HttpPost]
    [ProducesResponseType(typeof(HolidayCalendarDto), OpenApiResponseTypes.Created)]
    public async Task<IActionResult> Create([FromBody] SaveHolidayCalendarDto dto)
    {
        var result = await _service.CreateCalendarAsync(dto, HttpContext.RequireTenantId(), User.RequireUserId());
        return CreatedAtAction(nameof(Get), new { id = result.Id }, result);
    }

    [HttpPut("{id:guid}")]
    [ProducesResponseType(typeof(HolidayCalendarDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Update(Guid id, [FromBody] SaveHolidayCalendarDto dto) =>
        Ok(await _service.UpdateCalendarAsync(id, dto, HttpContext.RequireTenantId(), User.RequireUserId()));

    [HttpDelete("{id:guid}")]
    [ProducesResponseType(OpenApiResponseTypes.NoContent)]
    public async Task<IActionResult> Delete(Guid id)
    {
        await _service.DeleteCalendarAsync(id, HttpContext.RequireTenantId(), User.RequireUserId());
        return NoContent();
    }

    /// <summary>Copy one year's holidays to another year (same month and day).</summary>
    [HttpPost("{id:guid}/copy-year")]
    [ProducesResponseType(typeof(CopyHolidaysResultDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> CopyYear(Guid id, [FromBody] CopyHolidaysDto dto) =>
        Ok(await _service.CopyYearAsync(id, dto, HttpContext.RequireTenantId(), User.RequireUserId()));
}

[ApiController]
[Route("api/hrm/holidays")]
[Authorize]
[PermissionResource("hrm.holidays")]
[ProducesBadRequest]
[ProducesUnauthorized]
[ProducesForbidden]
[ProducesNotFound]
public class HolidayController : ERP.Api.Abstractions.ControllerBase
{
    private readonly IHolidayService _service;

    public HolidayController(IHolidayService service, ILogger<HolidayController> logger) : base(logger) => _service = service;

    [HttpGet]
    [ProducesResponseType(typeof(IEnumerable<HolidayDto>), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> List([FromQuery] Guid? holidayCalendarId = null, [FromQuery] int? year = null) =>
        Ok(await _service.ListHolidaysAsync(HttpContext.RequireTenantId(), holidayCalendarId, year));

    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(HolidayDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Get(Guid id)
    {
        var row = await _service.GetHolidayAsync(id, HttpContext.RequireTenantId());
        return row == null ? NotFound() : Ok(row);
    }

    /// <summary>Add a holiday; give endDate for a multi-day holiday (one row per day). Returns the first day.</summary>
    [HttpPost]
    [ProducesResponseType(typeof(HolidayDto), OpenApiResponseTypes.Created)]
    public async Task<IActionResult> Create([FromBody] SaveHolidayDto dto)
    {
        var rows = await _service.CreateHolidayAsync(dto, HttpContext.RequireTenantId(), User.RequireUserId());
        return CreatedAtAction(nameof(Get), new { id = rows[0].Id }, rows[0]);
    }

    [HttpPut("{id:guid}")]
    [ProducesResponseType(typeof(HolidayDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Update(Guid id, [FromBody] SaveHolidayDto dto) =>
        Ok(await _service.UpdateHolidayAsync(id, dto, HttpContext.RequireTenantId(), User.RequireUserId()));

    [HttpDelete("{id:guid}")]
    [ProducesResponseType(OpenApiResponseTypes.NoContent)]
    public async Task<IActionResult> Delete(Guid id)
    {
        await _service.DeleteHolidayAsync(id, HttpContext.RequireTenantId(), User.RequireUserId());
        return NoContent();
    }
}
