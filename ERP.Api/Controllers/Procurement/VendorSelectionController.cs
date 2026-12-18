using ERP.Api.OpenApi;
using ERP.Api.Security;
using ERP.Application.Procurement;
using ERP.Shared.DTOs.Procurement;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ERP.Api.Controllers.Procurement;

/// <summary>
/// Vendor selection: supplier quotations &amp; samples (sample QC), vendor evaluation scorecards and the
/// approved-sample bid comparison. Permissions follow the route: procurement.supplierSamples.*,
/// procurement.vendorEvaluations.*, procurement.bidComparison.*.
/// </summary>
[Authorize]
[ApiController]
[Route("api/procurement")]
[ProducesBadRequest]
[ProducesUnauthorized]
[ProducesForbidden]
public class VendorSelectionController : ERP.Api.Abstractions.ControllerBase
{
    private readonly IVendorSelectionService _service;

    public VendorSelectionController(IVendorSelectionService service, ILogger<VendorSelectionController> logger) : base(logger)
    {
        _service = service;
    }

    private Guid Tenant => HttpContext.RequireTenantId();
    private Guid UserId => User.RequireUserId();

    // ---------- supplier quotations & samples ----------

    [HttpGet("supplier-samples")]
    public async Task<ActionResult<IReadOnlyList<SupplierSampleDto>>> GetSamples() => Ok(await _service.GetSamplesAsync(Tenant));

    [HttpGet("supplier-samples/{id:guid}")]
    public async Task<ActionResult<SupplierSampleDto>> GetSample(Guid id) => Ok(await _service.GetSampleAsync(id, Tenant));

    [HttpPost("supplier-samples")]
    public async Task<ActionResult<SupplierSampleDto>> CreateSample([FromBody] SaveSupplierSampleDto dto)
    {
        var created = await _service.CreateSampleAsync(dto, Tenant, UserId);
        return CreatedAtAction(nameof(GetSample), new { id = created.Id }, created);
    }

    [HttpPut("supplier-samples/{id:guid}")]
    public async Task<ActionResult<SupplierSampleDto>> UpdateSample(Guid id, [FromBody] SaveSupplierSampleDto dto) =>
        Ok(await _service.UpdateSampleAsync(id, dto, Tenant, UserId));

    [HttpDelete("supplier-samples/{id:guid}")]
    public async Task<IActionResult> DeleteSample(Guid id)
    {
        await _service.DeleteSampleAsync(id, Tenant);
        return NoContent();
    }

    [HttpPost("supplier-samples/{id:guid}/send-to-qc")]
    public async Task<ActionResult<SupplierSampleDto>> SendToQc(Guid id, [FromBody] SendSampleToQcDto dto) =>
        Ok(await _service.SendSampleToQcAsync(id, dto, Tenant, UserId));

    /// <summary>Sample QC approval / rejection: Approved needs every test passed (and TDS/COA/SDS for chemicals).</summary>
    [HttpPost("supplier-samples/{id:guid}/decide")]
    public async Task<ActionResult<SupplierSampleDto>> DecideSample(Guid id, [FromBody] SampleDecisionDto dto) =>
        Ok(await _service.DecideSampleAsync(id, dto, Tenant, UserId));

    // ---------- vendor evaluations ----------

    [HttpGet("vendor-evaluations")]
    public async Task<ActionResult<IReadOnlyList<VendorEvaluationDto>>> GetEvaluations() => Ok(await _service.GetEvaluationsAsync(Tenant));

    [HttpGet("vendor-evaluations/{id:guid}")]
    public async Task<ActionResult<VendorEvaluationDto>> GetEvaluation(Guid id) => Ok(await _service.GetEvaluationAsync(id, Tenant));

    [HttpPost("vendor-evaluations")]
    public async Task<ActionResult<VendorEvaluationDto>> CreateEvaluation([FromBody] SaveVendorEvaluationDto dto)
    {
        var created = await _service.CreateEvaluationAsync(dto, Tenant, UserId);
        return CreatedAtAction(nameof(GetEvaluation), new { id = created.Id }, created);
    }

    [HttpPut("vendor-evaluations/{id:guid}")]
    public async Task<ActionResult<VendorEvaluationDto>> UpdateEvaluation(Guid id, [FromBody] SaveVendorEvaluationDto dto) =>
        Ok(await _service.UpdateEvaluationAsync(id, dto, Tenant, UserId));

    [HttpDelete("vendor-evaluations/{id:guid}")]
    public async Task<IActionResult> DeleteEvaluation(Guid id)
    {
        await _service.DeleteEvaluationAsync(id, Tenant);
        return NoContent();
    }

    [HttpPost("vendor-evaluations/{id:guid}/submit")]
    public async Task<ActionResult<VendorEvaluationDto>> Submit(Guid id) => Ok(await _service.SubmitEvaluationAsync(id, Tenant, UserId));

    /// <summary>Final approval (not by the preparer); blocked by any failed mandatory gate.</summary>
    [HttpPost("vendor-evaluations/{id:guid}/approve")]
    public async Task<ActionResult<VendorEvaluationDto>> Approve(Guid id) => Ok(await _service.ApproveEvaluationAsync(id, Tenant, UserId));

    [HttpPost("vendor-evaluations/{id:guid}/reject")]
    public async Task<ActionResult<VendorEvaluationDto>> Reject(Guid id) => Ok(await _service.RejectEvaluationAsync(id, Tenant, UserId));

    // ---------- bid comparison ----------

    [HttpGet("bid-comparison")]
    public async Task<ActionResult<IReadOnlyList<BidComparisonRowDto>>> GetBidComparison([FromQuery] Guid? rfqId) =>
        Ok(await _service.GetBidComparisonAsync(Tenant, rfqId));

    /// <summary>Selects this green-lit bid for its RFQ and item; the others become Not selected.</summary>
    [HttpPost("bid-comparison/{id:guid}/select")]
    public async Task<ActionResult<BidComparisonRowDto>> Select(Guid id, [FromBody] SelectVendorDto dto) =>
        Ok(await _service.SelectBidAsync(id, dto, Tenant, UserId));
}
