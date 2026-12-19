using ERP.Api.OpenApi;
using ERP.Api.Security;
using ERP.Api.Security.Permissions;
using ERP.Application.HRM;
using ERP.Shared.DTOs.HRM;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ERP.Api.Controllers.HRM;

/// <summary>Promotion eligibility rules / recommendations (Questech HRMS MoM §7).</summary>
[ApiController]
[Route("api/hrm/promotions")]
[Authorize]
[PermissionResource("hrm.promotions")]
[ProducesBadRequest]
[ProducesUnauthorized]
[ProducesForbidden]
[ProducesNotFound]
public class PromotionController : ERP.Api.Abstractions.ControllerBase
{
    private readonly IPromotionIncentiveService _service;

    public PromotionController(IPromotionIncentiveService service, ILogger<PromotionController> logger) : base(logger) =>
        _service = service;

    [HttpGet("rules")]
    public async Task<IActionResult> ListRules() => Ok(await _service.ListRulesAsync(HttpContext.RequireTenantId()));

    [HttpPost("rules")]
    public async Task<IActionResult> CreateRule([FromBody] SavePromotionRuleDto dto) =>
        Ok(await _service.CreateRuleAsync(dto, HttpContext.RequireTenantId(), User.RequireUserId()));

    [HttpPut("rules/{id:guid}")]
    public async Task<IActionResult> UpdateRule(Guid id, [FromBody] SavePromotionRuleDto dto) =>
        Ok(await _service.UpdateRuleAsync(id, dto, HttpContext.RequireTenantId(), User.RequireUserId()));

    /// <summary>Evaluates all active employees against active rules and raises recommendations.</summary>
    [HttpPost("scan")]
    public async Task<IActionResult> Scan([FromQuery] DateTime? asOf) =>
        Ok(await _service.RunEligibilityScanAsync(HttpContext.RequireTenantId(), User.RequireUserId(), asOf));

    [HttpGet("recommendations")]
    public async Task<IActionResult> ListRecommendations([FromQuery] string? status) =>
        Ok(await _service.ListRecommendationsAsync(HttpContext.RequireTenantId(), status));

    [HttpPost("recommendations/{id:guid}/approve")]
    public async Task<IActionResult> Approve(Guid id, [FromBody] PromotionDecisionDto dto) =>
        Ok(await _service.ApproveRecommendationAsync(id, dto, HttpContext.RequireTenantId(), User.RequireUserId()));

    [HttpPost("recommendations/{id:guid}/reject")]
    public async Task<IActionResult> Reject(Guid id, [FromBody] PromotionDecisionDto dto) =>
        Ok(await _service.RejectRecommendationAsync(id, dto, HttpContext.RequireTenantId(), User.RequireUserId()));
}

/// <summary>Incentive schemes and statements (Questech HRMS MoM §7).</summary>
[ApiController]
[Route("api/hrm/incentives")]
[Authorize]
[PermissionResource("hrm.incentives")]
[ProducesBadRequest]
[ProducesUnauthorized]
[ProducesForbidden]
[ProducesNotFound]
public class IncentiveController : ERP.Api.Abstractions.ControllerBase
{
    private readonly IPromotionIncentiveService _service;

    public IncentiveController(IPromotionIncentiveService service, ILogger<IncentiveController> logger) : base(logger) =>
        _service = service;

    [HttpGet("schemes")]
    public async Task<IActionResult> ListSchemes() => Ok(await _service.ListSchemesAsync(HttpContext.RequireTenantId()));

    [HttpPost("schemes")]
    public async Task<IActionResult> CreateScheme([FromBody] SaveIncentiveSchemeDto dto) =>
        Ok(await _service.CreateSchemeAsync(dto, HttpContext.RequireTenantId(), User.RequireUserId()));

    [HttpPut("schemes/{id:guid}")]
    public async Task<IActionResult> UpdateScheme(Guid id, [FromBody] SaveIncentiveSchemeDto dto) =>
        Ok(await _service.UpdateSchemeAsync(id, dto, HttpContext.RequireTenantId(), User.RequireUserId()));

    [HttpGet("statements")]
    public async Task<IActionResult> ListStatements([FromQuery] Guid? employeeId, [FromQuery] string? status) =>
        Ok(await _service.ListStatementsAsync(HttpContext.RequireTenantId(), employeeId, status));

    [HttpPost("statements/calculate")]
    public async Task<IActionResult> Calculate([FromBody] CalculateIncentiveDto dto) =>
        Ok(await _service.CalculateIncentiveAsync(dto, HttpContext.RequireTenantId(), User.RequireUserId()));

    [HttpPost("statements/{id:guid}/approve")]
    public async Task<IActionResult> Approve(Guid id, [FromBody] IncentiveDecisionDto dto) =>
        Ok(await _service.ApproveStatementAsync(id, dto, HttpContext.RequireTenantId(), User.RequireUserId()));

    [HttpPost("statements/{id:guid}/reject")]
    public async Task<IActionResult> Reject(Guid id, [FromBody] IncentiveDecisionDto dto) =>
        Ok(await _service.RejectStatementAsync(id, dto, HttpContext.RequireTenantId(), User.RequireUserId()));
}
