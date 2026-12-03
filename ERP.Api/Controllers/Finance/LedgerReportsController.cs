using ERP.Api.OpenApi;
using ERP.Api.Security;
using ERP.Application.Finance;
using ERP.Shared.DTOs.Finance;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ERP.Api.Controllers.Finance;

/// <summary>General ledger journal list and control accounts.</summary>
[ApiController]
[Route("api/finance/ledger")]
[Authorize]
[ProducesBadRequest]
[ProducesUnauthorized]
[ProducesForbidden]
public class LedgerReportsController : ERP.Api.Abstractions.ControllerBase
{
    private readonly ILedgerReportService _service;

    public LedgerReportsController(ILedgerReportService service, ILogger<LedgerReportsController> logger) : base(logger) =>
        _service = service;

    [HttpGet("journals")]
    [ProducesResponseType(typeof(LedgerJournalListDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Journals([FromQuery] LedgerJournalQuery query) =>
        Ok(await _service.GetJournalsAsync(query, HttpContext.RequireTenantId()));

    /// <summary>Balance sheet, P&amp;L and trial balance for a period (defaults to this year to date).</summary>
    [HttpGet("statements")]
    [ProducesResponseType(typeof(FinancialStatementsDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Statements([FromQuery] DateTime? from = null, [FromQuery] DateTime? to = null)
    {
        var end = (to ?? DateTime.UtcNow).Date;
        return Ok(await _service.GetStatementsAsync(HttpContext.RequireTenantId(), from ?? new DateTime(end.Year, 1, 1), end));
    }

    [HttpGet("control-accounts")]
    [ProducesResponseType(typeof(IEnumerable<ControlAccountCardDto>), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> ControlAccounts([FromQuery] DateTime? asOf = null) =>
        Ok(await _service.GetControlAccountsAsync(HttpContext.RequireTenantId(), asOf));
}
