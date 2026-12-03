using ERP.Api.OpenApi;
using ERP.Api.Security;
using ERP.Application.Finance;
using ERP.Shared.DTOs.Finance;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ERP.Api.Controllers.Finance;

/// <summary>General ledger journal list, control accounts and divisions.</summary>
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

    [HttpGet("control-accounts")]
    [ProducesResponseType(typeof(IEnumerable<ControlAccountCardDto>), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> ControlAccounts([FromQuery] DateTime? asOf = null) =>
        Ok(await _service.GetControlAccountsAsync(HttpContext.RequireTenantId(), asOf));

    [HttpGet("divisions")]
    [ProducesResponseType(typeof(DivisionsReportDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Divisions([FromQuery] DateTime? from = null, [FromQuery] DateTime? to = null) =>
        Ok(await _service.GetDivisionsAsync(HttpContext.RequireTenantId(), from, to));
}
