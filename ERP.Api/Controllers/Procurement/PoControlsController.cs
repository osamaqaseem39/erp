using ERP.Api.OpenApi;
using ERP.Api.Security;
using ERP.Application.Procurement;
using ERP.Shared.DTOs.Procurement;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ERP.Api.Controllers.Procurement;

/// <summary>
/// PO controls: approval hierarchy, delivery schedule, PR / quotation to PO conversion and send-to-vendor.
/// Permissions follow the route: procurement.poApprovals.*, procurement.poDeliverySchedules.*,
/// procurement.poConversions.*, procurement.poDispatches.*, procurement.purchaseOrders.submitApproval.
/// </summary>
[Authorize]
[ApiController]
[Route("api/procurement")]
[ProducesBadRequest]
[ProducesUnauthorized]
[ProducesForbidden]
public class PoControlsController : ERP.Api.Abstractions.ControllerBase
{
    private readonly IPoControlService _service;

    public PoControlsController(IPoControlService service, ILogger<PoControlsController> logger) : base(logger)
    {
        _service = service;
    }

    private Guid Tenant => HttpContext.RequireTenantId();
    private Guid UserId => User.RequireUserId();

    // ---------- approval hierarchy ----------

    [HttpGet("po-approvals")]
    public async Task<ActionResult<IReadOnlyList<PoApprovalStepDto>>> GetApprovals([FromQuery] Guid? purchaseOrderId) =>
        Ok(await _service.GetApprovalStepsAsync(Tenant, purchaseOrderId));

    [HttpPost("purchase-orders/{id:guid}/submit-approval")]
    public async Task<ActionResult<IReadOnlyList<PoApprovalStepDto>>> SubmitForApproval(Guid id) =>
        Ok(await _service.SubmitForApprovalAsync(id, Tenant, UserId));

    [HttpPost("po-approvals/{id:guid}/decide")]
    public async Task<ActionResult<PoApprovalStepDto>> Decide(Guid id, [FromBody] PoApprovalDecisionDto dto) =>
        Ok(await _service.DecideStepAsync(id, dto, Tenant, UserId));

    // ---------- delivery schedule ----------

    [HttpGet("po-delivery-schedules")]
    public async Task<ActionResult<IReadOnlyList<PoScheduleDto>>> GetSchedules([FromQuery] Guid? purchaseOrderId) =>
        Ok(await _service.GetSchedulesAsync(Tenant, purchaseOrderId));

    [HttpGet("po-delivery-schedules/{id:guid}")]
    public async Task<ActionResult<PoScheduleDto>> GetSchedule(Guid id) => Ok(await _service.GetScheduleAsync(id, Tenant));

    [HttpPost("po-delivery-schedules")]
    public async Task<ActionResult<PoScheduleDto>> CreateSchedule([FromBody] SavePoScheduleDto dto)
    {
        var created = await _service.CreateScheduleAsync(dto, Tenant, UserId);
        return CreatedAtAction(nameof(GetSchedule), new { id = created.Id }, created);
    }

    [HttpPut("po-delivery-schedules/{id:guid}")]
    public async Task<ActionResult<PoScheduleDto>> UpdateSchedule(Guid id, [FromBody] SavePoScheduleDto dto) =>
        Ok(await _service.UpdateScheduleAsync(id, dto, Tenant, UserId));

    [HttpDelete("po-delivery-schedules/{id:guid}")]
    public async Task<IActionResult> DeleteSchedule(Guid id)
    {
        await _service.DeleteScheduleAsync(id, Tenant);
        return NoContent();
    }

    // ---------- PR / quotation -> PO conversion ----------

    [HttpGet("po-conversions")]
    public async Task<ActionResult<IReadOnlyList<PoConversionDto>>> GetConversions() => Ok(await _service.GetConversionsAsync(Tenant));

    [HttpGet("po-conversions/{id:guid}")]
    public async Task<ActionResult<PoConversionDto>> GetConversion(Guid id) => Ok(await _service.GetConversionAsync(id, Tenant));

    [HttpPost("po-conversions")]
    public async Task<ActionResult<PoConversionDto>> Convert([FromBody] ConvertToPoDto dto)
    {
        var created = await _service.ConvertAsync(dto, Tenant, UserId);
        return CreatedAtAction(nameof(GetConversion), new { id = created.Id }, created);
    }

    // ---------- send PO to vendor ----------

    [HttpGet("po-dispatches")]
    public async Task<ActionResult<IReadOnlyList<PoDispatchDto>>> GetDispatches() => Ok(await _service.GetDispatchesAsync(Tenant));

    [HttpGet("po-dispatches/{id:guid}")]
    public async Task<ActionResult<PoDispatchDto>> GetDispatch(Guid id) => Ok(await _service.GetDispatchAsync(id, Tenant));

    [HttpPost("po-dispatches")]
    public async Task<ActionResult<PoDispatchDto>> CreateDispatch([FromBody] SavePoDispatchDto dto)
    {
        var created = await _service.CreateDispatchAsync(dto, Tenant, UserId);
        return CreatedAtAction(nameof(GetDispatch), new { id = created.Id }, created);
    }

    [HttpPut("po-dispatches/{id:guid}")]
    public async Task<ActionResult<PoDispatchDto>> UpdateDispatch(Guid id, [FromBody] SavePoDispatchDto dto) =>
        Ok(await _service.UpdateDispatchAsync(id, dto, Tenant, UserId));

    [HttpDelete("po-dispatches/{id:guid}")]
    public async Task<IActionResult> DeleteDispatch(Guid id)
    {
        await _service.DeleteDispatchAsync(id, Tenant);
        return NoContent();
    }

    [HttpPost("po-dispatches/{id:guid}/send")]
    public async Task<ActionResult<PoDispatchDto>> Send(Guid id) => Ok(await _service.SendDispatchAsync(id, Tenant, UserId));

    [HttpPost("po-dispatches/{id:guid}/acknowledge")]
    public async Task<ActionResult<PoDispatchDto>> Acknowledge(Guid id, [FromBody] PoAcknowledgeDto dto) =>
        Ok(await _service.AcknowledgeDispatchAsync(id, dto, Tenant, UserId));
}
