using ERP.Api.OpenApi;
using ERP.Api.Security;
using ERP.Api.Abstractions;
using ERP.Application.Interfaces.Finance;
using ERP.Shared.DTOs.Finance;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ERP.Api.Controllers.Finance;

/// <summary>Chasing overdue customer invoices.</summary>
[ApiController]
[Route("api/finance/followups")]
[Authorize]
[ProducesBadRequest]
[ProducesUnauthorized]
[ProducesForbidden]
[ProducesNotFound]
public class FollowupsController : ERP.Api.Abstractions.ControllerBase
{
    private readonly IFollowupService _service;

    public FollowupsController(IFollowupService service, ILogger<FollowupsController> logger) : base(logger)
    {
        _service = service;
    }

    /// <summary>Customers with an open balance, those needing action first.</summary>
    [HttpGet]
    [ProducesResponseType(typeof(IEnumerable<CustomerFollowupSummaryDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetList([FromQuery] DateTime? asOf = null, [FromQuery] bool actionNeededOnly = false)
        => Ok(await _service.GetFollowupListAsync(GetTenantId(), asOf ?? DateTime.UtcNow, actionNeededOnly));

    [HttpGet("customers/{customerId:guid}")]
    [ProducesResponseType(typeof(CustomerFollowupDetailDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetCustomer(Guid customerId, [FromQuery] DateTime? asOf = null)
    {
        var result = await _service.GetCustomerAsync(customerId, GetTenantId(), asOf ?? DateTime.UtcNow);
        return result != null ? Ok(result) : NotFound();
    }

    /// <summary>Record that the customer was chased, optionally with a promised payment date.</summary>
    [HttpPost("customers/{customerId:guid}/record")]
    [ProducesResponseType(StatusCodes.Status201Created)]
    public async Task<IActionResult> Record(Guid customerId, [FromBody] RecordFollowupDto dto)
    {
        var id = await _service.RecordAsync(customerId, dto, GetTenantId(), GetUserId());
        if (id == Guid.Empty)
            return BadRequest(new { error = "Nothing is overdue for this customer, or the next action date is not after the follow-up date." });
        return CreatedAtAction(nameof(GetCustomer), new { customerId }, new { id });
    }

    [HttpGet("levels")]
    [ProducesResponseType(typeof(IEnumerable<FollowupLevelDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetLevels() => Ok(await _service.GetLevelsAsync(GetTenantId()));

    [HttpPost("levels")]
    [ProducesResponseType(StatusCodes.Status201Created)]
    public async Task<IActionResult> CreateLevel([FromBody] CreateFollowupLevelDto dto)
    {
        var id = await _service.CreateLevelAsync(dto, GetTenantId(), GetUserId());
        if (id == Guid.Empty) return BadRequest(new { error = "Name is required, days must be 0–3650, and no other active level may use the same days." });
        return CreatedAtAction(nameof(GetLevels), null, new { id });
    }

    [HttpPut("levels/{id:guid}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<IActionResult> UpdateLevel(Guid id, [FromBody] UpdateFollowupLevelDto dto)
    {
        dto.Id = id;
        return await _service.UpdateLevelAsync(dto, GetTenantId(), GetUserId())
            ? Ok(new { id })
            : BadRequest(new { error = "Level not found, invalid, or its days clash with another active level." });
    }

    [HttpDelete("levels/{id:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> DeleteLevel(Guid id)
        => await _service.DeleteLevelAsync(id, GetTenantId()) ? NoContent() : NotFound();

    private Guid GetTenantId() => HttpContext.RequireTenantId();

    private Guid GetUserId() => User.RequireUserId();
}
