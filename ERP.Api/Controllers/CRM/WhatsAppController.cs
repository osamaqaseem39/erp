using ERP.Api.Errors;
using ERP.Api.OpenApi;
using ERP.Api.Security;
using ERP.Application.CRM;
using ERP.Shared.DTOs.CRM;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ERP.Api.Controllers.CRM;

/// <summary>
/// WhatsApp Business (Meta Cloud API): per-tenant settings, inbox, sending, templates, and the webhook Meta calls.
/// Permissions follow the route: crm.whatsapp.view / update / create.
/// </summary>
[Authorize]
[ApiController]
[Route("api/crm/whatsapp")]
[ProducesBadRequest]
[ProducesUnauthorized]
[ProducesForbidden]
public class WhatsAppController : ERP.Api.Abstractions.ControllerBase
{
    private readonly IWhatsAppService _service;

    public WhatsAppController(IWhatsAppService service, ILogger<WhatsAppController> logger) : base(logger)
    {
        _service = service;
    }

    [HttpGet("settings")]
    [ProducesResponseType(typeof(WhatsAppSettingsDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> GetSettings() =>
        await HandleAsync(() => _service.GetSettingsAsync(GetTenantId()));

    [HttpPut("settings")]
    [ProducesResponseType(typeof(WhatsAppSettingsDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> SaveSettings([FromBody] UpdateWhatsAppSettingsDto dto) =>
        await HandleAsync(() => _service.SaveSettingsAsync(dto, GetTenantId(), GetUserId()));

    [HttpGet("conversations")]
    [ProducesResponseType(typeof(IEnumerable<WhatsAppConversationDto>), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> GetConversations() =>
        await HandleAsync(() => _service.GetConversationsAsync(GetTenantId()));

    [HttpGet("messages")]
    [ProducesResponseType(typeof(IEnumerable<WhatsAppMessageDto>), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> GetMessages([FromQuery] string? phone, [FromQuery] Guid? leadId) =>
        await HandleAsync(() => _service.GetMessagesAsync(GetTenantId(), phone, leadId));

    [HttpPost("messages/text")]
    [ProducesResponseType(typeof(WhatsAppMessageDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> SendText([FromBody] SendWhatsAppTextDto dto) =>
        await HandleAsync(() => _service.SendTextAsync(dto, GetTenantId(), GetUserId()));

    [HttpPost("messages/template")]
    [ProducesResponseType(typeof(WhatsAppMessageDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> SendTemplate([FromBody] SendWhatsAppTemplateDto dto) =>
        await HandleAsync(() => _service.SendTemplateAsync(dto, GetTenantId(), GetUserId()));

    [HttpGet("templates")]
    [ProducesResponseType(typeof(IEnumerable<WhatsAppTemplateDto>), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> GetTemplates() =>
        await HandleAsync(() => _service.GetTemplatesAsync(GetTenantId()));

    /// <summary>Meta's subscription check: echo hub.challenge when the verify token belongs to a tenant.</summary>
    [AllowAnonymous]
    [HttpGet("webhook")]
    public async Task<IActionResult> VerifyWebhook(
        [FromQuery(Name = "hub.mode")] string? mode,
        [FromQuery(Name = "hub.verify_token")] string? token,
        [FromQuery(Name = "hub.challenge")] string? challenge)
    {
        if (await _service.VerifyWebhookAsync(mode, token))
            return Content(challenge ?? "", "text/plain");
        return StatusCode(403);
    }

    /// <summary>Inbound messages and delivery statuses. Authenticated by the X-Hub-Signature-256 HMAC of the body.</summary>
    [AllowAnonymous]
    [HttpPost("webhook")]
    public async Task<IActionResult> ReceiveWebhook()
    {
        using var reader = new StreamReader(Request.Body);
        var raw = await reader.ReadToEndAsync();

        var tenantId = await _service.AuthenticateWebhookAsync(raw, Request.Headers["X-Hub-Signature-256"].FirstOrDefault());
        if (tenantId is not Guid tid) return Unauthorized();

        // No signed-in user here: give the save interceptors the tenant the number belongs to.
        HttpContext.Items["TenantId"] = tid;
        try
        {
            await _service.ProcessWebhookAsync(raw, tid);
        }
        catch (Exception ex)
        {
            // Answer 200 anyway; otherwise Meta retries the same body for days.
            _logger.LogError(ex, "WhatsApp webhook processing failed for tenant {TenantId}", tid);
        }
        return Ok();
    }

    private Guid GetTenantId() => HttpContext.RequireTenantId();
    private Guid GetUserId() => User.RequireUserId();
}
