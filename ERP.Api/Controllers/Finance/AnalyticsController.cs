using ERP.Api.OpenApi;
using ERP.Api.Security;
using ERP.Application.Finance;
using ERP.Shared.DTOs.Finance;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ERP.Api.Controllers.Finance;

/// <summary>Income and expense by cost center or project, from journal lines and their analytic splits.</summary>
[ApiController]
[Route("api/finance/analytics")]
[Authorize]
[ProducesBadRequest]
[ProducesUnauthorized]
[ProducesForbidden]
public class AnalyticsController : ERP.Api.Abstractions.ControllerBase
{
    private readonly AnalyticService _service;

    public AnalyticsController(AnalyticService service, ILogger<AnalyticsController> logger) : base(logger)
    {
        _service = service;
    }

    /// <summary>One row per cost center (default) or project: income, expense, net and other.</summary>
    [HttpGet]
    [ProducesResponseType(typeof(IEnumerable<AnalyticReportRowDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetReport(
        [FromQuery] string dimension = AnalyticDimensions.CostCenter,
        [FromQuery] DateTime? fromDate = null, [FromQuery] DateTime? toDate = null)
    {
        if (AnalyticDimensions.Normalize(dimension) == null)
            return BadRequest(new { error = "dimension must be CostCenter or Project." });
        return Ok(await _service.GetReportAsync(HttpContext.RequireTenantId(), dimension, fromDate, toDate));
    }

    /// <summary>Every journal line charged to one cost center or project, with its share.</summary>
    [HttpGet("lines")]
    [ProducesResponseType(typeof(IEnumerable<AnalyticLineDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetLines(
        [FromQuery] Guid targetId, [FromQuery] string dimension = AnalyticDimensions.CostCenter,
        [FromQuery] DateTime? fromDate = null, [FromQuery] DateTime? toDate = null)
    {
        if (AnalyticDimensions.Normalize(dimension) == null || targetId == Guid.Empty)
            return BadRequest(new { error = "dimension must be CostCenter or Project, and targetId is required." });
        return Ok(await _service.GetLinesAsync(HttpContext.RequireTenantId(), dimension, targetId, fromDate, toDate));
    }
}
