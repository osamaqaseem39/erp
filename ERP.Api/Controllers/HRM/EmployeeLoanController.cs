using ERP.Api.OpenApi;
using ERP.Api.Security;
using ERP.Api.Security.Permissions;
using ERP.Application.HRM;
using ERP.Shared.DTOs.HRM;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ERP.Api.Controllers.HRM;

/// <summary>Employee loans (Questech HRMS §4), approved through the central approval engine.</summary>
[ApiController]
[Route("api/hrm/loans")]
[Authorize]
[PermissionResource("hrm.loans")]
[ProducesBadRequest]
[ProducesUnauthorized]
[ProducesForbidden]
[ProducesNotFound]
public class EmployeeLoanController : ERP.Api.Abstractions.ControllerBase
{
    private readonly IEmployeeLoanService _service;

    public EmployeeLoanController(IEmployeeLoanService service, ILogger<EmployeeLoanController> logger) : base(logger) =>
        _service = service;

    [HttpGet]
    [ProducesResponseType(typeof(IEnumerable<EmployeeLoanDto>), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> List([FromQuery] Guid? employeeId = null, [FromQuery] string? status = null) =>
        Ok(await _service.ListAsync(HttpContext.RequireTenantId(), employeeId, status));

    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(EmployeeLoanDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Get(Guid id)
    {
        var row = await _service.GetAsync(id, HttpContext.RequireTenantId());
        return row == null ? NotFound() : Ok(row);
    }

    [HttpPost]
    [ProducesResponseType(typeof(EmployeeLoanDto), OpenApiResponseTypes.Created)]
    public async Task<IActionResult> Request([FromBody] CreateEmployeeLoanDto dto)
    {
        var result = await _service.RequestAsync(dto, HttpContext.RequireTenantId(), User.RequireUserId());
        return CreatedAtAction(nameof(Get), new { id = result.Id }, result);
    }

    [HttpPost("{id:guid}/approve")]
    [ProducesResponseType(typeof(EmployeeLoanDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Approve(Guid id, [FromBody] LoanDecisionDto? dto = null) =>
        Ok(await _service.ApproveAsync(id, dto?.Comments, HttpContext.RequireTenantId(), User.RequireUserId()));

    [HttpPost("{id:guid}/reject")]
    [ProducesResponseType(typeof(EmployeeLoanDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Reject(Guid id, [FromBody] LoanDecisionDto dto) =>
        Ok(await _service.RejectAsync(id, dto.Comments, HttpContext.RequireTenantId(), User.RequireUserId()));

    [HttpPost("{id:guid}/repay")]
    [ProducesResponseType(typeof(EmployeeLoanDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Repay(Guid id, [FromBody] LoanRepaymentDto dto) =>
        Ok(await _service.RepayAsync(id, dto, HttpContext.RequireTenantId(), User.RequireUserId()));
}
