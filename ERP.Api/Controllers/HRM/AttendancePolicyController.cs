using ERP.Api.OpenApi;
using ERP.Api.Security;
using ERP.Api.Security.Permissions;
using ERP.Application.HRM;
using ERP.Shared.DTOs.HRM;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ERP.Api.Controllers.HRM;

[ApiController]
[Route("api/hrm/attendance-policies")]
[Authorize]
[PermissionResource("hrm.attendancePolicies")]
[ProducesBadRequest]
[ProducesUnauthorized]
[ProducesForbidden]
[ProducesNotFound]
public class AttendancePolicyController : ERP.Api.Abstractions.ControllerBase
{
    private readonly IAttendancePolicyService _service;

    public AttendancePolicyController(IAttendancePolicyService service, ILogger<AttendancePolicyController> logger) : base(logger) => _service = service;

    [HttpGet]
    [ProducesResponseType(typeof(IEnumerable<AttendancePolicyDto>), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> List() => Ok(await _service.ListAsync(HttpContext.RequireTenantId()));

    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(AttendancePolicyDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Get(Guid id)
    {
        var row = await _service.GetAsync(id, HttpContext.RequireTenantId());
        return row == null ? NotFound() : Ok(row);
    }

    /// <summary>The policy that applies to an employee (204 when none does).</summary>
    [HttpGet("for-employee/{employeeId:guid}")]
    [ProducesResponseType(typeof(AttendancePolicyDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> ForEmployee(Guid employeeId)
    {
        var row = await _service.ForEmployeeAsync(employeeId, HttpContext.RequireTenantId());
        return row == null ? NoContent() : Ok(row);
    }

    [HttpPost]
    [ProducesResponseType(typeof(AttendancePolicyDto), OpenApiResponseTypes.Created)]
    public async Task<IActionResult> Create([FromBody] SaveAttendancePolicyDto dto)
    {
        var result = await _service.CreateAsync(dto, HttpContext.RequireTenantId(), User.RequireUserId());
        return CreatedAtAction(nameof(Get), new { id = result.Id }, result);
    }

    [HttpPut("{id:guid}")]
    [ProducesResponseType(typeof(AttendancePolicyDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Update(Guid id, [FromBody] SaveAttendancePolicyDto dto) =>
        Ok(await _service.UpdateAsync(id, dto, HttpContext.RequireTenantId(), User.RequireUserId()));

    [HttpDelete("{id:guid}")]
    [ProducesResponseType(OpenApiResponseTypes.NoContent)]
    public async Task<IActionResult> Delete(Guid id)
    {
        await _service.DeleteAsync(id, HttpContext.RequireTenantId(), User.RequireUserId());
        return NoContent();
    }
}
