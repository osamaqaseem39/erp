using ERP.Api.OpenApi;
using ERP.Api.Security;
using ERP.Api.Security.Permissions;
using ERP.Application.Workplace;
using ERP.Infrastructure.Security;
using ERP.Shared.DTOs.Workplace;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ERP.Api.Controllers.Workplace;

/// <summary>
/// Tasks (Questech baseline §10). Everyone works their own tasks (assignee / reviewer / assigner checks in the
/// service); assigning, reassigning, cancelling and the all-tasks list need workplace.tasks permissions.
/// </summary>
[ApiController]
[Route("api/workplace/tasks")]
[Authorize]
[PermissionResource("workplace.tasks")]
[ProducesBadRequest]
[ProducesUnauthorized]
[ProducesForbidden]
[ProducesNotFound]
public class TasksController : ERP.Api.Abstractions.ControllerBase
{
    private const string ManageCode = "workplace.tasks.view";
    private readonly IWorkTaskService _service;
    private readonly IEffectivePermissions _permissions;

    public TasksController(IWorkTaskService service, IEffectivePermissions permissions, ILogger<TasksController> logger) : base(logger)
    {
        _service = service;
        _permissions = permissions;
    }

    private async Task<bool> CanManageAsync() =>
        User.IsSuperAdmin() || (await _permissions.GetAsync(HttpContext.RequireTenantId(), User.RequireUserId(), HttpContext.RequestAborted)).Contains(ManageCode);

    [HttpGet]
    [ProducesResponseType(typeof(IEnumerable<WorkTaskDto>), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> List([FromQuery] string? status = null, [FromQuery] Guid? assigneeUserId = null, [FromQuery] Guid? meetingId = null) =>
        Ok(await _service.ListAsync(HttpContext.RequireTenantId(), status, assigneeUserId, meetingId));

    /// <summary>box = assigned | review | created.</summary>
    [HttpGet("mine")]
    [SignedInOnly("Everyone sees the tasks assigned to them, waiting on their review, or assigned by them.")]
    [ProducesResponseType(typeof(IEnumerable<WorkTaskDto>), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Mine([FromQuery] string box = "assigned", [FromQuery] bool includeClosed = false) =>
        Ok(await _service.MineAsync(HttpContext.RequireTenantId(), User.RequireUserId(), box, includeClosed));

    [HttpGet("{id:guid}")]
    [SignedInOnly("Parties to a task read it; managers with workplace.tasks.view read any.")]
    [ProducesResponseType(typeof(WorkTaskDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Get(Guid id) =>
        Ok(await _service.GetAsync(id, HttpContext.RequireTenantId(), User.RequireUserId(), await CanManageAsync()));

    [HttpPost]
    [ProducesResponseType(typeof(WorkTaskDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Create([FromBody] CreateWorkTaskDto dto) =>
        Ok(await _service.CreateAsync(dto, HttpContext.RequireTenantId(), User.RequireUserId()));

    [HttpPost("{id:guid}/start")]
    [SignedInOnly("The assignee starts their own task (checked in the service).")]
    [ProducesResponseType(typeof(WorkTaskDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Start(Guid id) =>
        Ok(await _service.StartAsync(id, HttpContext.RequireTenantId(), User.RequireUserId()));

    [HttpPost("{id:guid}/submit")]
    [SignedInOnly("The assignee submits their own task with evidence (checked in the service).")]
    [ProducesResponseType(typeof(WorkTaskDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Submit(Guid id, [FromBody] SubmitWorkTaskDto dto) =>
        Ok(await _service.SubmitAsync(id, dto, HttpContext.RequireTenantId(), User.RequireUserId()));

    [HttpPost("{id:guid}/review")]
    [SignedInOnly("The named reviewer accepts or reopens (checked in the service).")]
    [ProducesResponseType(typeof(WorkTaskDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Review(Guid id, [FromBody] ReviewWorkTaskDto dto) =>
        Ok(await _service.ReviewAsync(id, dto, HttpContext.RequireTenantId(), User.RequireUserId()));

    [HttpPost("{id:guid}/comments")]
    [SignedInOnly("Parties to a task comment on it; managers with workplace.tasks.view may too.")]
    [ProducesResponseType(typeof(WorkTaskDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Comment(Guid id, [FromBody] AddTaskCommentDto dto) =>
        Ok(await _service.CommentAsync(id, dto, HttpContext.RequireTenantId(), User.RequireUserId(), await CanManageAsync()));

    [HttpPost("{id:guid}/reassign")]
    [ProducesResponseType(typeof(WorkTaskDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Reassign(Guid id, [FromBody] ReassignWorkTaskDto dto) =>
        Ok(await _service.ReassignAsync(id, dto, HttpContext.RequireTenantId(), User.RequireUserId()));

    [HttpPost("{id:guid}/cancel")]
    [ProducesResponseType(typeof(WorkTaskDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Cancel(Guid id, [FromBody] ReassignWorkTaskDto? dto = null) =>
        Ok(await _service.CancelAsync(id, dto?.Reason, HttpContext.RequireTenantId(), User.RequireUserId()));
}
