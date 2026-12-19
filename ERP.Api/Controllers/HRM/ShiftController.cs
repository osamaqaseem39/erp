using ERP.Api.OpenApi;
using ERP.Api.Security;
using ERP.Api.Security.Permissions;
using ERP.Application.HRM;
using ERP.Shared.DTOs.HRM;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ERP.Api.Controllers.HRM;

[ApiController]
[Route("api/hrm/shifts")]
[Authorize]
[PermissionResource("hrm.shifts")]
[ProducesBadRequest]
[ProducesUnauthorized]
[ProducesForbidden]
[ProducesNotFound]
public class ShiftController : ERP.Api.Abstractions.ControllerBase
{
    private readonly IShiftService _service;

    public ShiftController(IShiftService service, ILogger<ShiftController> logger) : base(logger) => _service = service;

    [HttpGet]
    [ProducesResponseType(typeof(IEnumerable<ShiftDto>), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> List() => Ok(await _service.ListShiftsAsync(HttpContext.RequireTenantId()));

    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(ShiftDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Get(Guid id)
    {
        var row = await _service.GetShiftAsync(id, HttpContext.RequireTenantId());
        return row == null ? NotFound() : Ok(row);
    }

    [HttpPost]
    [ProducesResponseType(typeof(ShiftDto), OpenApiResponseTypes.Created)]
    public async Task<IActionResult> Create([FromBody] SaveShiftDto dto)
    {
        var result = await _service.CreateShiftAsync(dto, HttpContext.RequireTenantId(), User.RequireUserId());
        return CreatedAtAction(nameof(Get), new { id = result.Id }, result);
    }

    [HttpPut("{id:guid}")]
    [ProducesResponseType(typeof(ShiftDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Update(Guid id, [FromBody] SaveShiftDto dto) =>
        Ok(await _service.UpdateShiftAsync(id, dto, HttpContext.RequireTenantId(), User.RequireUserId()));

    [HttpDelete("{id:guid}")]
    [ProducesResponseType(OpenApiResponseTypes.NoContent)]
    public async Task<IActionResult> Delete(Guid id)
    {
        await _service.DeleteShiftAsync(id, HttpContext.RequireTenantId(), User.RequireUserId());
        return NoContent();
    }
}

[ApiController]
[Route("api/hrm/shift-assignments")]
[Authorize]
[PermissionResource("hrm.shiftAssignments")]
[ProducesBadRequest]
[ProducesUnauthorized]
[ProducesForbidden]
[ProducesNotFound]
public class ShiftAssignmentController : ERP.Api.Abstractions.ControllerBase
{
    private readonly IShiftService _service;

    public ShiftAssignmentController(IShiftService service, ILogger<ShiftAssignmentController> logger) : base(logger) => _service = service;

    [HttpGet]
    [ProducesResponseType(typeof(IEnumerable<ShiftAssignmentDto>), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> List([FromQuery] Guid? employeeId = null, [FromQuery] Guid? shiftId = null) =>
        Ok(await _service.ListAssignmentsAsync(HttpContext.RequireTenantId(), employeeId, shiftId));

    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(ShiftAssignmentDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Get(Guid id)
    {
        var row = await _service.GetAssignmentAsync(id, HttpContext.RequireTenantId());
        return row == null ? NotFound() : Ok(row);
    }

    /// <summary>Assign a shift to one employee (employeeId) or several (employeeIds). Returns the first created row.</summary>
    [HttpPost]
    [ProducesResponseType(typeof(ShiftAssignmentDto), OpenApiResponseTypes.Created)]
    public async Task<IActionResult> Create([FromBody] SaveShiftAssignmentDto dto)
    {
        var rows = await _service.AssignAsync(dto, HttpContext.RequireTenantId(), User.RequireUserId());
        var first = rows[0];
        return CreatedAtAction(nameof(Get), new { id = first.Id }, first);
    }

    [HttpPut("{id:guid}")]
    [ProducesResponseType(typeof(ShiftAssignmentDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Update(Guid id, [FromBody] SaveShiftAssignmentDto dto) =>
        Ok(await _service.UpdateAssignmentAsync(id, dto, HttpContext.RequireTenantId(), User.RequireUserId()));

    [HttpDelete("{id:guid}")]
    [ProducesResponseType(OpenApiResponseTypes.NoContent)]
    public async Task<IActionResult> Delete(Guid id)
    {
        await _service.DeleteAssignmentAsync(id, HttpContext.RequireTenantId(), User.RequireUserId());
        return NoContent();
    }
}

[ApiController]
[Route("api/hrm/attendance-sheet")]
[Authorize]
[PermissionResource("hrm.attendanceSheet")]
[ProducesBadRequest]
[ProducesUnauthorized]
[ProducesForbidden]
public class AttendanceSheetController : ERP.Api.Abstractions.ControllerBase
{
    private readonly IShiftService _service;

    public AttendanceSheetController(IShiftService service, ILogger<AttendanceSheetController> logger) : base(logger) => _service = service;

    /// <summary>Per employee per day: status against the shift, late / early / overtime minutes, plus per-employee totals.</summary>
    [HttpGet]
    [ProducesResponseType(typeof(AttendanceSheetDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Get([FromQuery] DateTime from, [FromQuery] DateTime to,
        [FromQuery] Guid? employeeId = null, [FromQuery] Guid? departmentId = null) =>
        Ok(await _service.AttendanceSheetAsync(HttpContext.RequireTenantId(), from, to, employeeId, departmentId));
}
