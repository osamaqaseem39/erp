using ERP.Api.OpenApi;
using ERP.Api.Security;
using ERP.Application.Procurement;
using ERP.Shared.DTOs.Procurement;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ERP.Api.Controllers.Procurement;

/// <summary>
/// Payables controls: 3-way match (PO vs GRN vs supplier invoice) with finance approval, and supplier
/// payment vouchers. Permissions follow the route: procurement.threeWayMatches.*, procurement.paymentVouchers.*.
/// </summary>
[Authorize]
[ApiController]
[Route("api/procurement")]
[ProducesBadRequest]
[ProducesUnauthorized]
[ProducesForbidden]
public class PayablesController : ERP.Api.Abstractions.ControllerBase
{
    private readonly IPayablesService _service;

    public PayablesController(IPayablesService service, ILogger<PayablesController> logger) : base(logger)
    {
        _service = service;
    }

    private Guid Tenant => HttpContext.RequireTenantId();
    private Guid UserId => User.RequireUserId();

    // ---------- 3-way match ----------

    [HttpGet("three-way-matches")]
    public async Task<ActionResult<IReadOnlyList<ThreeWayMatchDto>>> GetMatches([FromQuery] Guid? purchaseInvoiceId) =>
        Ok(await _service.GetMatchesAsync(Tenant, purchaseInvoiceId));

    [HttpGet("three-way-matches/{id:guid}")]
    public async Task<ActionResult<ThreeWayMatchDto>> GetMatch(Guid id) => Ok(await _service.GetMatchAsync(id, Tenant));

    [HttpPost("three-way-matches")]
    public async Task<ActionResult<ThreeWayMatchDto>> RunMatch([FromBody] RunThreeWayMatchDto dto)
    {
        var created = await _service.RunMatchAsync(dto, Tenant, UserId);
        return CreatedAtAction(nameof(GetMatch), new { id = created.Id }, created);
    }

    [HttpPost("three-way-matches/{id:guid}/decide")]
    public async Task<ActionResult<ThreeWayMatchDto>> DecideMatch(Guid id, [FromBody] MatchDecisionDto dto) =>
        Ok(await _service.DecideMatchAsync(id, dto, Tenant, UserId));

    // ---------- payment vouchers ----------

    [HttpGet("payment-vouchers")]
    public async Task<ActionResult<IReadOnlyList<PaymentVoucherDto>>> GetVouchers() => Ok(await _service.GetVouchersAsync(Tenant));

    [HttpGet("payment-vouchers/{id:guid}")]
    public async Task<ActionResult<PaymentVoucherDto>> GetVoucher(Guid id) => Ok(await _service.GetVoucherAsync(id, Tenant));

    [HttpPost("payment-vouchers")]
    public async Task<ActionResult<PaymentVoucherDto>> CreateVoucher([FromBody] SavePaymentVoucherDto dto)
    {
        var created = await _service.CreateVoucherAsync(dto, Tenant, UserId);
        return CreatedAtAction(nameof(GetVoucher), new { id = created.Id }, created);
    }

    [HttpPut("payment-vouchers/{id:guid}")]
    public async Task<ActionResult<PaymentVoucherDto>> UpdateVoucher(Guid id, [FromBody] SavePaymentVoucherDto dto) =>
        Ok(await _service.UpdateVoucherAsync(id, dto, Tenant, UserId));

    [HttpDelete("payment-vouchers/{id:guid}")]
    public async Task<IActionResult> DeleteVoucher(Guid id)
    {
        await _service.DeleteVoucherAsync(id, Tenant);
        return NoContent();
    }

    [HttpPost("payment-vouchers/{id:guid}/check")]
    public async Task<ActionResult<PaymentVoucherDto>> Check(Guid id) => Ok(await _service.CheckVoucherAsync(id, Tenant, UserId));

    [HttpPost("payment-vouchers/{id:guid}/authorize")]
    public async Task<ActionResult<PaymentVoucherDto>> Authorize(Guid id) => Ok(await _service.AuthorizeVoucherAsync(id, Tenant, UserId));

    [HttpPost("payment-vouchers/{id:guid}/hold")]
    public async Task<ActionResult<PaymentVoucherDto>> Hold(Guid id, [FromBody] VoucherReasonDto dto) =>
        Ok(await _service.HoldVoucherAsync(id, dto, Tenant, UserId));

    [HttpPost("payment-vouchers/{id:guid}/release")]
    public async Task<ActionResult<PaymentVoucherDto>> Release(Guid id) => Ok(await _service.ReleaseVoucherAsync(id, Tenant, UserId));

    [HttpPost("payment-vouchers/{id:guid}/reject")]
    public async Task<ActionResult<PaymentVoucherDto>> Reject(Guid id, [FromBody] VoucherReasonDto dto) =>
        Ok(await _service.RejectVoucherAsync(id, dto, Tenant, UserId));

    [HttpPost("payment-vouchers/{id:guid}/pay")]
    public async Task<ActionResult<PaymentVoucherDto>> Pay(Guid id, [FromBody] PayVoucherDto dto) =>
        Ok(await _service.PayVoucherAsync(id, dto, Tenant, UserId));
}
