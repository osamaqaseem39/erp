using ERP.Api.OpenApi;
using ERP.Api.Security;
using ERP.Api.Security.Permissions;
using ERP.Application.Workplace;
using ERP.Infrastructure.Security;
using ERP.Shared.DTOs.Workplace;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ERP.Api.Controllers.Workplace;

/// <summary>Task scores and scorecards (Questech baseline §10). People see their own; managers see everyone's.</summary>
[ApiController]
[Route("api/workplace/scores")]
[Authorize]
[PermissionResource("workplace.scores")]
[ProducesBadRequest]
[ProducesUnauthorized]
[ProducesForbidden]
[ProducesNotFound]
public class TaskScoresController : ERP.Api.Abstractions.ControllerBase
{
    private readonly ITaskScoreService _service;
    private readonly IEffectivePermissions _permissions;

    public TaskScoresController(ITaskScoreService service, IEffectivePermissions permissions, ILogger<TaskScoresController> logger) : base(logger)
    {
        _service = service;
        _permissions = permissions;
    }

    [HttpGet("{id:guid}")]
    [SignedInOnly("The person scored and the scorer read a score; others need workplace.scores.view.")]
    [ProducesResponseType(typeof(TaskScoreDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Get(Guid id)
    {
        var tenant = HttpContext.RequireTenantId();
        var me = User.RequireUserId();
        var s = await _service.GetAsync(id, tenant);
        if (s == null) return NotFound();
        if (s.UserId != me && s.ScoredByUserId != me && !User.IsSuperAdmin()
            && !(await _permissions.GetAsync(tenant, me, HttpContext.RequestAborted)).Contains("workplace.scores.view"))
            return Forbid();
        return Ok(s);
    }

    [HttpGet]
    [ProducesResponseType(typeof(IEnumerable<TaskScoreDto>), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> List([FromQuery] Guid? userId = null, [FromQuery] DateTime? from = null, [FromQuery] DateTime? to = null,
        [FromQuery] bool includeSuperseded = false) =>
        Ok(await _service.ListAsync(HttpContext.RequireTenantId(), userId, from, to, includeSuperseded));

    [HttpGet("leaderboard")]
    [ProducesResponseType(typeof(IEnumerable<ScorecardDto>), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Leaderboard([FromQuery] DateTime? from = null, [FromQuery] DateTime? to = null) =>
        Ok(await _service.LeaderboardAsync(HttpContext.RequireTenantId(), from, to));

    [HttpGet("scorecard/{userId:guid}")]
    [ProducesResponseType(typeof(ScorecardDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Scorecard(Guid userId, [FromQuery] DateTime? from = null, [FromQuery] DateTime? to = null) =>
        Ok(await _service.ScorecardAsync(HttpContext.RequireTenantId(), userId, from, to));

    [HttpGet("mine")]
    [SignedInOnly("Everyone sees their own task scores and how they were calculated.")]
    [ProducesResponseType(typeof(IEnumerable<TaskScoreDto>), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Mine([FromQuery] DateTime? from = null, [FromQuery] DateTime? to = null, [FromQuery] bool includeSuperseded = false) =>
        Ok(await _service.ListAsync(HttpContext.RequireTenantId(), User.RequireUserId(), from, to, includeSuperseded));

    [HttpGet("my-scorecard")]
    [SignedInOnly("Everyone sees their own scorecard.")]
    [ProducesResponseType(typeof(ScorecardDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> MyScorecard([FromQuery] DateTime? from = null, [FromQuery] DateTime? to = null) =>
        Ok(await _service.ScorecardAsync(HttpContext.RequireTenantId(), User.RequireUserId(), from, to));

    [HttpPost("{taskId:guid}/dispute")]
    [SignedInOnly("The person scored disputes their own score (checked in the service).")]
    [ProducesResponseType(typeof(TaskScoreDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Dispute(Guid taskId, [FromBody] DisputeScoreDto dto) =>
        Ok(await _service.DisputeAsync(taskId, dto, HttpContext.RequireTenantId(), User.RequireUserId()));

    [HttpPost("{taskId:guid}/revise")]
    [SignedInOnly("The task's reviewer revises a score with a reason (checked in the service).")]
    [ProducesResponseType(typeof(TaskScoreDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Revise(Guid taskId, [FromBody] ReviseScoreDto dto) =>
        Ok(await _service.ReviseAsync(taskId, dto, HttpContext.RequireTenantId(), User.RequireUserId()));
}
