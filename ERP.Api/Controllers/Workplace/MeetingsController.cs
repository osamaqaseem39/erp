using ERP.Api.OpenApi;
using ERP.Api.Security;
using ERP.Api.Security.Permissions;
using ERP.Application.Workplace;
using ERP.Shared.DTOs.Workplace;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ERP.Api.Controllers.Workplace;

/// <summary>Meetings → minutes (approved through QAAE) → tasks (Questech baseline §9).</summary>
[ApiController]
[Route("api/workplace/meetings")]
[Authorize]
[PermissionResource("workplace.meetings")]
[ProducesBadRequest]
[ProducesUnauthorized]
[ProducesForbidden]
[ProducesNotFound]
public class MeetingsController : ERP.Api.Abstractions.ControllerBase
{
    private readonly IMeetingService _service;
    public MeetingsController(IMeetingService service, ILogger<MeetingsController> logger) : base(logger) => _service = service;

    [HttpGet]
    [ProducesResponseType(typeof(IEnumerable<MeetingDto>), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> List([FromQuery] bool mine = false, [FromQuery] string? status = null) =>
        Ok(await _service.ListAsync(HttpContext.RequireTenantId(), User.RequireUserId(), mine, status));

    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(MeetingDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Get(Guid id)
    {
        var m = await _service.GetAsync(id, HttpContext.RequireTenantId());
        return m == null ? NotFound() : Ok(m);
    }

    [HttpPost]
    [ProducesResponseType(typeof(MeetingDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Create([FromBody] CreateMeetingDto dto) =>
        Ok(await _service.CreateAsync(dto, HttpContext.RequireTenantId(), User.RequireUserId()));

    [HttpPut("{id:guid}")]
    [ProducesResponseType(typeof(MeetingDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Update(Guid id, [FromBody] CreateMeetingDto dto) =>
        Ok(await _service.UpdateAsync(id, dto, HttpContext.RequireTenantId(), User.RequireUserId()));

    [HttpPost("{id:guid}/minutes")]
    [ProducesResponseType(typeof(MeetingDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> RecordMinutes(Guid id, [FromBody] RecordMinutesDto dto) =>
        Ok(await _service.RecordMinutesAsync(id, dto, HttpContext.RequireTenantId(), User.RequireUserId()));

    [HttpPost("{id:guid}/submit-minutes")]
    [ProducesResponseType(typeof(MeetingDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> SubmitMinutes(Guid id) =>
        Ok(await _service.SubmitMinutesAsync(id, HttpContext.RequireTenantId(), User.RequireUserId()));

    [HttpPost("{id:guid}/approve-minutes")]
    [ProducesResponseType(typeof(MeetingDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> ApproveMinutes(Guid id, [FromBody] MeetingNoteDto? dto = null) =>
        Ok(await _service.ApproveMinutesAsync(id, dto, HttpContext.RequireTenantId(), User.RequireUserId()));

    [HttpPost("{id:guid}/reject-minutes")]
    [ProducesResponseType(typeof(MeetingDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> RejectMinutes(Guid id, [FromBody] MeetingNoteDto dto) =>
        Ok(await _service.RejectMinutesAsync(id, dto, HttpContext.RequireTenantId(), User.RequireUserId()));

    [HttpPost("{id:guid}/cancel")]
    [ProducesResponseType(typeof(MeetingDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Cancel(Guid id, [FromBody] MeetingNoteDto dto) =>
        Ok(await _service.CancelAsync(id, dto, HttpContext.RequireTenantId(), User.RequireUserId()));
}
