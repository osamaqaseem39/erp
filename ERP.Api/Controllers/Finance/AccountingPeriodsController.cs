using ERP.Api.OpenApi;
using ERP.Api.Security;
using ERP.Api.Security.Permissions;
using ERP.Application.Finance;
using ERP.Shared.DTOs.Finance;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ERP.Api.Controllers.Finance;

[ApiController]
[Route("api/finance/accounting-periods")]
[Authorize]
[PermissionResource("finance.accountingPeriods")]
[ProducesBadRequest]
[ProducesUnauthorized]
[ProducesForbidden]
[ProducesNotFound]
public class AccountingPeriodsController : ERP.Api.Abstractions.ControllerBase
{
    private readonly IAccountingPeriodService _service;

    public AccountingPeriodsController(IAccountingPeriodService service, ILogger<AccountingPeriodsController> logger) : base(logger) =>
        _service = service;

    [HttpGet]
    [ProducesResponseType(typeof(IEnumerable<AccountingPeriodDto>), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> List([FromQuery] Guid? fiscalYearId = null) =>
        Ok(await _service.ListAsync(HttpContext.RequireTenantId(), fiscalYearId));

    /// <summary>Twelve months of a year with Open/Closed status, for the period-close grid.</summary>
    [HttpGet("year/{year:int}")]
    [ProducesResponseType(typeof(IEnumerable<PeriodMonthDto>), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Year(int year) =>
        Ok(await _service.GetYearAsync(year, HttpContext.RequireTenantId()));

    /// <summary>Close a calendar month. Postings dated in it are then refused (admins can still backdate).</summary>
    [HttpPost("lock")]
    [RequirePermission("finance.accountingPeriods.lock")]
    [ProducesResponseType(typeof(PeriodMonthDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Lock([FromBody] PeriodLockDto dto) =>
        Ok(await _service.LockMonthAsync(dto, HttpContext.RequireTenantId(), User.RequireUserId()));

    /// <summary>Reopen a calendar month. Admin only.</summary>
    [HttpPost("unlock")]
    [RequirePermission("finance.accountingPeriods.unlock")]
    [ProducesResponseType(typeof(PeriodMonthDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Unlock([FromBody] PeriodLockDto dto)
    {
        if (!User.IsSuperAdmin() && !User.IsInRole("Admin"))
            return StatusCode(403, new ERP.Shared.DTOs.ApiError { Status = 403, ErrorCode = ERP.Shared.DTOs.ApiErrorCodes.Forbidden, Message = "Only an admin can reopen a closed month." });
        return Ok(await _service.UnlockMonthAsync(dto, HttpContext.RequireTenantId(), User.RequireUserId()));
    }

    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(AccountingPeriodDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Get(Guid id)
    {
        var row = await _service.GetAsync(id, HttpContext.RequireTenantId());
        return row == null ? NotFound() : Ok(row);
    }

    [HttpPost]
    [ProducesResponseType(typeof(AccountingPeriodDto), OpenApiResponseTypes.Created)]
    public async Task<IActionResult> Create([FromBody] CreateAccountingPeriodDto dto)
    {
        var result = await _service.CreateAsync(dto, HttpContext.RequireTenantId(), User.RequireUserId());
        return CreatedAtAction(nameof(Get), new { id = result.Id }, result);
    }

    [HttpPost("{id:guid}/close")]
    [ProducesResponseType(typeof(AccountingPeriodDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Close(Guid id) =>
        Ok(await _service.CloseAsync(id, HttpContext.RequireTenantId(), User.RequireUserId()));

    [HttpPost("{id:guid}/open")]
    [ProducesResponseType(typeof(AccountingPeriodDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Open(Guid id) =>
        Ok(await _service.OpenAsync(id, HttpContext.RequireTenantId(), User.RequireUserId()));
}
