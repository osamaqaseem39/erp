using ERP.Api.OpenApi;
using ERP.Api.Security;
using ERP.Api.Security.Permissions;
using ERP.Application.Core;
using ERP.Shared.DTOs.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ERP.Api.Controllers.Core;

/// <summary>The signed-in user's own notifications (approval steps and outcomes).</summary>
[ApiController]
[Route("api/core/notifications")]
[Authorize]
[SignedInOnly("Every signed-in user reads and dismisses their own notifications.")]
[ProducesUnauthorized]
[ProducesNotFound]
public class NotificationsController : ERP.Api.Abstractions.ControllerBase
{
    private readonly IUserNotificationService _service;
    public NotificationsController(IUserNotificationService service, ILogger<NotificationsController> logger) : base(logger) => _service = service;

    [HttpGet]
    [ProducesResponseType(typeof(IEnumerable<UserNotificationDto>), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> List([FromQuery] bool unreadOnly = false, [FromQuery] int take = 50) =>
        Ok(await _service.ListAsync(HttpContext.RequireTenantId(), User.RequireUserId(), unreadOnly, take));

    [HttpGet("summary")]
    [ProducesResponseType(typeof(NotificationSummaryDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Summary() =>
        Ok(await _service.SummaryAsync(HttpContext.RequireTenantId(), User.RequireUserId()));

    [HttpPost("{id:guid}/read")]
    public async Task<IActionResult> MarkRead(Guid id)
    {
        await _service.MarkReadAsync(id, HttpContext.RequireTenantId(), User.RequireUserId());
        return NoContent();
    }

    [HttpPost("read-all")]
    public async Task<IActionResult> MarkAllRead() =>
        Ok(new { marked = await _service.MarkAllReadAsync(HttpContext.RequireTenantId(), User.RequireUserId()) });
}
