using ERP.Api.OpenApi;
using ERP.Api.Security;
using ERP.Api.Security.Permissions;
using ERP.Application.Finance;
using ERP.Shared.DTOs.Finance;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ERP.Api.Controllers.Finance;

/// <summary>General ledger journal list and control accounts.</summary>
[ApiController]
[Route("api/finance/ledger")]
[PermissionResource("finance.ledger")]
[Authorize]
[ProducesBadRequest]
[ProducesUnauthorized]
[ProducesForbidden]
public class LedgerReportsController : ERP.Api.Abstractions.ControllerBase
{
    private readonly ILedgerReportService _service;
    private readonly IDocumentPostingService _posting;

    public LedgerReportsController(ILedgerReportService service, IDocumentPostingService posting, ILogger<LedgerReportsController> logger) : base(logger)
    {
        _service = service;
        _posting = posting;
    }

    /// <summary>Posts one document to the ledger (again returns the same journal).</summary>
    [HttpPost("post/{source}/{id:guid}")]
    [RequirePermission("finance.ledger.post")]
    [ProducesResponseType(OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> PostDocument(string source, Guid id)
    {
        var tenant = HttpContext.RequireTenantId();
        var user = User.RequireUserId();
        var journalId = source.ToLowerInvariant() switch
        {
            "invoices" => await _posting.PostInvoiceAsync(id, tenant, user),
            "bills" => await _posting.PostBillAsync(id, tenant, user),
            "payments" => await _posting.PostPaymentAsync(id, tenant, user),
            _ => throw new ERP.Shared.Exceptions.ValidationException("Source must be invoices, bills or payments."),
        };
        return Ok(new { JournalId = journalId });
    }

    /// <summary>Posts invoices, bills and payments that were posted before ledger wiring. Dry run by default.</summary>
    [HttpPost("backfill")]
    [RequirePermission("finance.ledger.backfill")]
    [ProducesResponseType(typeof(PostingBackfillResultDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Backfill([FromQuery] bool dryRun = true) =>
        Ok(await _posting.BackfillAsync(HttpContext.RequireTenantId(), User.RequireUserId(), dryRun));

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
