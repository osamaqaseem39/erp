using ERP.Api.OpenApi;
using ERP.Api.Security;
using ERP.Application.Procurement;
using ERP.Shared.DTOs.Procurement;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ERP.Api.Controllers.Procurement;

/// <summary>
/// Receiving &amp; incoming QC: inward gate pass / arrival against PO, quarantine store, QC parameter library,
/// chemical &amp; packaging incoming inspection, QA release (raises a draft GRN).
/// Permissions follow the route: procurement.gatePasses.*, procurement.quarantine.*, procurement.qcParameters.*,
/// procurement.incomingInspections.*.
/// </summary>
[Authorize]
[ApiController]
[Route("api/procurement")]
[ProducesBadRequest]
[ProducesUnauthorized]
[ProducesForbidden]
public class ReceivingQcController : ERP.Api.Abstractions.ControllerBase
{
    private readonly IReceivingQcService _service;

    public ReceivingQcController(IReceivingQcService service, ILogger<ReceivingQcController> logger) : base(logger)
    {
        _service = service;
    }

    private Guid Tenant => HttpContext.RequireTenantId();
    private Guid UserId => User.RequireUserId();

    // ---------- gate passes ----------

    [HttpGet("gate-passes")]
    public async Task<ActionResult<IReadOnlyList<InwardGatePassDto>>> GetGatePasses() =>
        Ok(await _service.GetGatePassesAsync(Tenant));

    [HttpGet("gate-passes/{id:guid}")]
    public async Task<ActionResult<InwardGatePassDto>> GetGatePass(Guid id) =>
        Ok(await _service.GetGatePassAsync(id, Tenant));

    [HttpPost("gate-passes")]
    public async Task<ActionResult<InwardGatePassDto>> CreateGatePass([FromBody] SaveInwardGatePassDto dto)
    {
        var created = await _service.CreateGatePassAsync(dto, Tenant, UserId);
        return CreatedAtAction(nameof(GetGatePass), new { id = created.Id }, created);
    }

    [HttpPut("gate-passes/{id:guid}")]
    public async Task<ActionResult<InwardGatePassDto>> UpdateGatePass(Guid id, [FromBody] SaveInwardGatePassDto dto) =>
        Ok(await _service.UpdateGatePassAsync(id, dto, Tenant, UserId));

    [HttpDelete("gate-passes/{id:guid}")]
    public async Task<IActionResult> DeleteGatePass(Guid id)
    {
        await _service.DeleteGatePassAsync(id, Tenant);
        return NoContent();
    }

    /// <summary>Supply arrival against the PO: delivered qty per line; short/excess are worked out from the open PO qty.</summary>
    [HttpPost("gate-passes/{id:guid}/arrival")]
    public async Task<ActionResult<InwardGatePassDto>> RecordArrival(Guid id, [FromBody] RecordArrivalDto dto) =>
        Ok(await _service.RecordArrivalAsync(id, dto, Tenant, UserId));

    /// <summary>Moves every delivered line into the quarantine store (one quarantine receipt per line).</summary>
    [HttpPost("gate-passes/{id:guid}/quarantine")]
    public async Task<ActionResult<IReadOnlyList<QuarantineReceiptDto>>> SendToQuarantine(Guid id, [FromBody] SendToQuarantineDto dto) =>
        Ok(await _service.SendToQuarantineAsync(id, dto, Tenant, UserId));

    // ---------- quarantine ----------

    [HttpGet("quarantine")]
    public async Task<ActionResult<IReadOnlyList<QuarantineReceiptDto>>> GetQuarantine([FromQuery] string? status) =>
        Ok(await _service.GetQuarantineReceiptsAsync(Tenant, status));

    [HttpGet("quarantine/{id:guid}")]
    public async Task<ActionResult<QuarantineReceiptDto>> GetQuarantineReceipt(Guid id) =>
        Ok(await _service.GetQuarantineReceiptAsync(id, Tenant));

    /// <summary>QA release &amp; warehouse putaway: raises a draft GRN for the approved quantity.</summary>
    [HttpPost("quarantine/{id:guid}/release")]
    public async Task<ActionResult<QuarantineReceiptDto>> Release(Guid id, [FromBody] ReleaseQuarantineDto dto) =>
        Ok(await _service.ReleaseAsync(id, dto, Tenant, UserId));

    // ---------- warehouse transfers (QA release & putaway, form 28) ----------

    [HttpGet("warehouse-transfers")]
    public async Task<ActionResult<IReadOnlyList<WarehousePutawayDto>>> GetPutaways([FromQuery] string? status) =>
        Ok(await _service.GetPutawaysAsync(Tenant, status));

    [HttpGet("warehouse-transfers/{id:guid}")]
    public async Task<ActionResult<WarehousePutawayDto>> GetPutaway(Guid id) => Ok(await _service.GetPutawayAsync(id, Tenant));

    /// <summary>Open a transfer for a released lot that has none (QA release opens one automatically).</summary>
    [HttpPost("warehouse-transfers")]
    public async Task<ActionResult<WarehousePutawayDto>> CreatePutaway([FromBody] CreateWarehousePutawayDto dto)
    {
        var created = await _service.CreatePutawayAsync(dto, Tenant, UserId);
        return CreatedAtAction(nameof(GetPutaway), new { id = created.Id }, created);
    }

    /// <summary>Warehouse confirms receipt into the bin (not the person who issued it from quarantine).</summary>
    [HttpPost("warehouse-transfers/{id:guid}/confirm")]
    public async Task<ActionResult<WarehousePutawayDto>> ConfirmPutaway(Guid id, [FromBody] ConfirmPutawayDto dto) =>
        Ok(await _service.ConfirmPutawayAsync(id, dto, Tenant, UserId));

    // ---------- QC parameters ----------

    [HttpGet("qc-parameters")]
    public async Task<ActionResult<IReadOnlyList<QcParameterDto>>> GetQcParameters([FromQuery] string? materialType) =>
        Ok(await _service.GetQcParametersAsync(Tenant, materialType));

    [HttpPost("qc-parameters")]
    public async Task<ActionResult<QcParameterDto>> CreateQcParameter([FromBody] SaveQcParameterDto dto) =>
        Ok(await _service.CreateQcParameterAsync(dto, Tenant, UserId));

    [HttpPut("qc-parameters/{id:guid}")]
    public async Task<ActionResult<QcParameterDto>> UpdateQcParameter(Guid id, [FromBody] SaveQcParameterDto dto) =>
        Ok(await _service.UpdateQcParameterAsync(id, dto, Tenant, UserId));

    [HttpDelete("qc-parameters/{id:guid}")]
    public async Task<IActionResult> DeleteQcParameter(Guid id)
    {
        await _service.DeleteQcParameterAsync(id, Tenant);
        return NoContent();
    }

    /// <summary>Adds the standard packaging and chemical parameters this company doesn't have yet.</summary>
    [HttpPost("qc-parameters/seed-defaults")]
    public async Task<IActionResult> SeedQcParameters() =>
        Ok(new { added = await _service.SeedQcParametersAsync(Tenant, UserId) });

    // ---------- incoming inspections ----------

    [HttpGet("incoming-inspections")]
    public async Task<ActionResult<IReadOnlyList<IncomingInspectionDto>>> GetInspections() =>
        Ok(await _service.GetInspectionsAsync(Tenant));

    [HttpGet("incoming-inspections/{id:guid}")]
    public async Task<ActionResult<IncomingInspectionDto>> GetInspection(Guid id) =>
        Ok(await _service.GetInspectionAsync(id, Tenant));

    [HttpPost("incoming-inspections")]
    public async Task<ActionResult<IncomingInspectionDto>> CreateInspection([FromBody] CreateIncomingInspectionDto dto)
    {
        var created = await _service.CreateInspectionAsync(dto, Tenant, UserId);
        return CreatedAtAction(nameof(GetInspection), new { id = created.Id }, created);
    }

    [HttpPut("incoming-inspections/{id:guid}")]
    public async Task<ActionResult<IncomingInspectionDto>> UpdateInspection(Guid id, [FromBody] UpdateIncomingInspectionDto dto) =>
        Ok(await _service.UpdateInspectionAsync(id, dto, Tenant, UserId));

    /// <summary>QA/QC disposition: Approved (critical checks passed, chemical docs verified), Rejected or Conditional.</summary>
    [HttpPost("incoming-inspections/{id:guid}/decide")]
    public async Task<ActionResult<IncomingInspectionDto>> Decide(Guid id, [FromBody] InspectionDecisionDto dto) =>
        Ok(await _service.DecideInspectionAsync(id, dto, Tenant, UserId));
}
