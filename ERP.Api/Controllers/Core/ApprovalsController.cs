using ERP.Api.OpenApi;
using ERP.Api.Security;
using ERP.Api.Security.Permissions;
using ERP.Application.Core;
using ERP.Shared.DTOs.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ERP.Api.Controllers.Core;

/// <summary>Central approval inbox and decisions (QAAE, Questech HRMS MoM §5.5).</summary>
[ApiController]
[Route("api/core/approvals")]
[Authorize]
[PermissionResource("core.approvals")]
[ProducesBadRequest]
[ProducesUnauthorized]
[ProducesForbidden]
[ProducesNotFound]
public class ApprovalsController : ERP.Api.Abstractions.ControllerBase
{
    private readonly IApprovalEngine _engine;

    public ApprovalsController(IApprovalEngine engine, ILogger<ApprovalsController> logger) : base(logger) => _engine = engine;

    /// <summary>box = pending | overdue | submitted | decided.</summary>
    [HttpGet("inbox")]
    public async Task<IActionResult> Inbox([FromQuery] string box = "pending") =>
        Ok(await _engine.InboxAsync(HttpContext.RequireTenantId(), User.RequireUserId(), box));

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id)
    {
        var r = await _engine.GetAsync(id, HttpContext.RequireTenantId());
        return r == null ? NotFound() : Ok(r);
    }

    [HttpGet("document/{documentType}/{documentId:guid}")]
    public async Task<IActionResult> ForDocument(string documentType, Guid documentId)
    {
        var r = await _engine.GetLatestForDocumentAsync(documentType, documentId, HttpContext.RequireTenantId());
        return r == null ? NotFound() : Ok(r);
    }

    [HttpPost("{id:guid}/decide")]
    public async Task<IActionResult> Decide(Guid id, [FromBody] ApprovalDecisionDto dto) =>
        Ok(await _engine.DecideAsync(id, dto, HttpContext.RequireTenantId(), User.RequireUserId()));

    [HttpPost("{id:guid}/resubmit")]
    public async Task<IActionResult> Resubmit(Guid id, [FromBody] ResubmitApprovalDto dto) =>
        Ok(await _engine.ResubmitAsync(id, dto, HttpContext.RequireTenantId(), User.RequireUserId()));

    [HttpPost("{id:guid}/cancel")]
    public async Task<IActionResult> Cancel(Guid id, [FromBody] ApprovalDecisionDto? dto) =>
        Ok(await _engine.CancelAsync(id, dto?.Comments, HttpContext.RequireTenantId(), User.RequireUserId()));

    [HttpGet("workflows")]
    public async Task<IActionResult> ListWorkflows() => Ok(await _engine.ListWorkflowsAsync(HttpContext.RequireTenantId()));

    [HttpPost("workflows")]
    public async Task<IActionResult> CreateWorkflow([FromBody] SaveApprovalWorkflowDto dto) =>
        Ok(await _engine.SaveWorkflowAsync(null, dto, HttpContext.RequireTenantId(), User.RequireUserId()));

    [HttpPut("workflows/{id:guid}")]
    public async Task<IActionResult> UpdateWorkflow(Guid id, [FromBody] SaveApprovalWorkflowDto dto) =>
        Ok(await _engine.SaveWorkflowAsync(id, dto, HttpContext.RequireTenantId(), User.RequireUserId()));

    [HttpGet("delegations")]
    public async Task<IActionResult> ListDelegations() =>
        Ok(await _engine.ListDelegationsAsync(HttpContext.RequireTenantId(), User.RequireUserId()));

    [HttpPost("delegations")]
    public async Task<IActionResult> CreateDelegation([FromBody] CreateApprovalDelegationDto dto) =>
        Ok(await _engine.CreateDelegationAsync(dto, HttpContext.RequireTenantId(), User.RequireUserId()));

    [HttpPost("delegations/{id:guid}/revoke")]
    public async Task<IActionResult> RevokeDelegation(Guid id)
    {
        await _engine.RevokeDelegationAsync(id, HttpContext.RequireTenantId(), User.RequireUserId());
        return NoContent();
    }
}
