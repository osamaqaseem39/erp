using ERP.Api.OpenApi;
using ERP.Api.Security;
using ERP.Api.Security.Permissions;
using ERP.Application.HRM;
using ERP.Shared.DTOs.HRM;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ERP.Api.Controllers.HRM;

/// <summary>Resignation / separation with exit clearance (Questech HRMS §4).</summary>
[ApiController]
[Route("api/hrm/separations")]
[Authorize]
[PermissionResource("hrm.separations")]
[ProducesBadRequest]
[ProducesUnauthorized]
[ProducesForbidden]
[ProducesNotFound]
public class SeparationController : ERP.Api.Abstractions.ControllerBase
{
    private readonly ISeparationService _service;
    public SeparationController(ISeparationService service, ILogger<SeparationController> logger) : base(logger) => _service = service;

    [HttpGet]
    [ProducesResponseType(typeof(IEnumerable<EmployeeSeparationDto>), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> List([FromQuery] Guid? employeeId = null) =>
        Ok(await _service.ListAsync(HttpContext.RequireTenantId(), employeeId));

    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(EmployeeSeparationDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Get(Guid id)
    {
        var row = await _service.GetAsync(id, HttpContext.RequireTenantId());
        return row == null ? NotFound() : Ok(row);
    }

    [HttpPost]
    [ProducesResponseType(typeof(EmployeeSeparationDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Create([FromBody] CreateSeparationDto dto) =>
        Ok(await _service.RequestAsync(dto, HttpContext.RequireTenantId(), User.RequireUserId()));

    [HttpPost("{id:guid}/approve")]
    [ProducesResponseType(typeof(EmployeeSeparationDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Approve(Guid id, [FromBody] SeparationDecisionDto? dto = null) =>
        Ok(await _service.ApproveAsync(id, dto?.Comments, HttpContext.RequireTenantId(), User.RequireUserId()));

    [HttpPost("{id:guid}/reject")]
    [ProducesResponseType(typeof(EmployeeSeparationDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Reject(Guid id, [FromBody] SeparationDecisionDto dto) =>
        Ok(await _service.RejectAsync(id, dto.Comments, HttpContext.RequireTenantId(), User.RequireUserId()));

    [HttpPost("{id:guid}/clearance")]
    [ProducesResponseType(typeof(EmployeeSeparationDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Clear(Guid id, [FromBody] ClearSeparationItemDto dto) =>
        Ok(await _service.ClearItemAsync(id, dto, HttpContext.RequireTenantId(), User.RequireUserId()));

    [HttpPost("{id:guid}/complete")]
    [ProducesResponseType(typeof(EmployeeSeparationDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Complete(Guid id, [FromBody] CompleteSeparationDto dto) =>
        Ok(await _service.CompleteAsync(id, dto, HttpContext.RequireTenantId(), User.RequireUserId()));

    [HttpPost("{id:guid}/withdraw")]
    [ProducesResponseType(typeof(EmployeeSeparationDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Withdraw(Guid id, [FromBody] WithdrawSeparationDto? dto = null) =>
        Ok(await _service.WithdrawAsync(id, dto?.Reason, HttpContext.RequireTenantId(), User.RequireUserId()));
}
