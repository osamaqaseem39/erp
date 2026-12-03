using ERP.Api.Security.Permissions;
using ERP.Api.Security;
using ERP.Api.OpenApi;
using Microsoft.AspNetCore.Mvc;
using ERP.Application.Interfaces.Finance;
using ERP.Shared.DTOs.Finance;
using Microsoft.AspNetCore.Authorization;

namespace ERP.Api.Controllers.Finance;

[ApiController]
[Route("api/finance/chartofaccounts")]
[Authorize]
[PermissionResource("finance.chartOfAccounts")]
[ProducesBadRequest]
[ProducesUnauthorized]
[ProducesForbidden]
[ProducesNotFound]
public class ChartOfAccountsController : ERP.Api.Abstractions.ControllerBase
{
    private readonly IAccountingService _accountingService;
    private readonly ILogger<ChartOfAccountsController> _logger;

    public ChartOfAccountsController(IAccountingService accountingService, ILogger<ChartOfAccountsController> logger) : base(logger)
    {
        _accountingService = accountingService;
        _logger = logger;
    }

    [HttpPost]
    [ProducesResponseType(OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> AddChartOfAccount([FromBody] CreateChartOfAccountDto dto)
    {
        var tenantId = GetTenantId();
        var userId = GetUserId();
        
        var accountId = await _accountingService.AddChartOfAccountAsync(dto, tenantId, userId);
        return Ok(new { AccountId = accountId });
    }

    [HttpPut("{accountId}")]
    [ProducesResponseType(OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> UpdateChartOfAccount(Guid accountId, [FromBody] UpdateChartOfAccountDto dto)
    {
        var tenantId = GetTenantId();
        var userId = GetUserId();
        
        dto.AccountId = accountId;
        var updatedAccountId = await _accountingService.UpdateChartOfAccountAsync(dto, tenantId, userId);
        return Ok(new { AccountId = updatedAccountId });
    }

    [HttpDelete("{accountId}")]
    [ProducesResponseType(OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> DeleteChartOfAccount(Guid accountId)
    {
        var tenantId = GetTenantId();
        
        var check = await _accountingService.CheckChartOfAccountDeleteAsync(accountId, tenantId);
        if (!check.CanDelete) return BadRequest(new { error = string.Join(" ", check.Reasons), check.Reasons });
        var result = await _accountingService.DeleteChartOfAccountAsync(accountId, tenantId);
        return Ok(new { Success = result });
    }

    /// <summary>Tells the UI in advance whether delete is allowed, and why not.</summary>
    [HttpGet("{accountId}/delete-check")]
    [HttpGet("~/api/finance/accounting/chart-of-accounts/{accountId:guid}/delete-check")]
    [ProducesResponseType(typeof(ChartOfAccountDeleteCheckDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> DeleteCheck(Guid accountId)
        => Ok(await _accountingService.CheckChartOfAccountDeleteAsync(accountId, GetTenantId()));

    [HttpPost("{accountId}/activate")]
    [HttpPost("~/api/finance/accounting/chart-of-accounts/{accountId:guid}/activate")]
    [ProducesResponseType(OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Activate(Guid accountId)
        => await _accountingService.SetChartOfAccountStatusAsync(accountId, true, GetTenantId(), GetUserId()) ? Ok(new { Success = true }) : NotFound();

    [HttpPost("{accountId}/deactivate")]
    [HttpPost("~/api/finance/accounting/chart-of-accounts/{accountId:guid}/deactivate")]
    [ProducesResponseType(OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Deactivate(Guid accountId)
        => await _accountingService.SetChartOfAccountStatusAsync(accountId, false, GetTenantId(), GetUserId()) ? Ok(new { Success = true }) : NotFound();

    /// <summary>Reorders siblings; send their ids in the new order.</summary>
    [HttpPost("reorder")]
    [HttpPost("~/api/finance/accounting/chart-of-accounts/reorder")]
    [ProducesResponseType(OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Reorder([FromBody] ReorderChartOfAccountsDto dto)
        => await _accountingService.ReorderChartOfAccountsAsync(dto, GetTenantId(), GetUserId())
            ? Ok(new { Success = true })
            : BadRequest(new { error = "All accounts must exist and share the same parent." });

    /// <summary>Posted transactions for one account (group accounts include sub-accounts), with running balance.</summary>
    [HttpGet("transactions")]
    [HttpGet("~/api/finance/accounting/chart-of-accounts/transactions")]
    [ProducesResponseType(typeof(AccountTransactionsReportDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Transactions([FromQuery] Guid accountId, [FromQuery] DateTime? fromDate = null, [FromQuery] DateTime? toDate = null,
        [FromQuery] bool includeSubAccounts = true, [FromQuery] string? subledger = null)
    {
        if (accountId == Guid.Empty) return BadRequest(new { error = "Choose an account." });
        var report = await _accountingService.GetAccountTransactionsAsync(accountId, GetTenantId(), fromDate, toDate, includeSubAccounts, subledger);
        return report == null ? NotFound() : Ok(report);
    }

    /// <summary>Chart tree with posted balances rolled up into groups (GL summary).</summary>
    [HttpGet("summary")]
    [HttpGet("~/api/finance/accounting/chart-of-accounts/summary")]
    [ProducesResponseType(typeof(IEnumerable<GlSummaryNodeDto>), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Summary([FromQuery] DateTime? fromDate = null, [FromQuery] DateTime? toDate = null)
        => Ok(await _accountingService.GetGlSummaryAsync(GetTenantId(), fromDate, toDate));

    [HttpGet("{accountId}")]
    [ProducesResponseType(typeof(ChartOfAccountDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> GetChartOfAccountById(Guid accountId)
    {
        var tenantId = GetTenantId();
        
        var account = await _accountingService.GetChartOfAccountByIdAsync(accountId, tenantId);
        if (account == null)
            return NotFound();
            
        return Ok(account);
    }

    [HttpGet]
    [ProducesResponseType(typeof(IEnumerable<ChartOfAccountDto>), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> GetAllChartOfAccounts(
        [FromQuery] string? accountType = null,
        [FromQuery] bool? isActive = null,
        [FromQuery] int? level = null,
        [FromQuery] Guid? parentAccountId = null,
        [FromQuery] bool? postingOnly = null)
    {
        var tenantId = GetTenantId();
        var accounts = await _accountingService.GetAllChartOfAccountsAsync(
            tenantId, accountType, isActive, level, parentAccountId, postingOnly);
        return Ok(accounts);
    }

    private Guid GetTenantId() => HttpContext.RequireTenantId();

    private Guid GetUserId() => User.RequireUserId();
}