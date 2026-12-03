using ERP.Api.OpenApi;
using ERP.Api.Security;
using ERP.Application.Finance;
using ERP.Shared.DTOs.Finance;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ERP.Api.Controllers.Finance;

/// <summary>Manual journal vouchers: one request creates or replaces the whole voucher.</summary>
[ApiController]
[Route("api/finance/journal-vouchers")]
[Authorize]
[ProducesBadRequest]
[ProducesUnauthorized]
[ProducesForbidden]
[ProducesNotFound]
public class JournalVouchersController : ERP.Api.Abstractions.ControllerBase
{
    private readonly IManualJournalService _service;

    public JournalVouchersController(IManualJournalService service, ILogger<JournalVouchersController> logger) : base(logger) =>
        _service = service;

    /// <summary>Any journal with lines, links and what can be done with it.</summary>
    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(JournalVoucherDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Get(Guid id)
    {
        var row = await _service.GetAsync(id, HttpContext.RequireTenantId());
        return row == null ? NotFound() : Ok(row);
    }

    [HttpPost]
    [ProducesResponseType(typeof(JournalVoucherDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Create([FromBody] SaveJournalVoucherDto dto)
    {
        if (string.IsNullOrWhiteSpace(dto.IdempotencyKey) && Request.Headers.TryGetValue("Idempotency-Key", out var key))
            dto.IdempotencyKey = key.ToString();
        return Ok(await _service.CreateAsync(dto, HttpContext.RequireTenantId(), User.RequireUserId()));
    }

    /// <summary>Edit a manual journal in place; it keeps its number. Its period must be open.</summary>
    [HttpPut("{id:guid}")]
    [ProducesResponseType(typeof(JournalVoucherDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Update(Guid id, [FromBody] SaveJournalVoucherDto dto) =>
        Ok(await _service.UpdateAsync(id, dto, HttpContext.RequireTenantId(), User.RequireUserId()));

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id)
    {
        await _service.DeleteAsync(id, HttpContext.RequireTenantId());
        return NoContent();
    }

    /// <summary>Change only the narration; allowed on any journal.</summary>
    [HttpPut("{id:guid}/narration")]
    [ProducesResponseType(typeof(JournalVoucherDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Narration(Guid id, [FromBody] SetNarrationDto dto) =>
        Ok(await _service.SetNarrationAsync(id, dto.Narration, HttpContext.RequireTenantId(), User.RequireUserId()));
}
