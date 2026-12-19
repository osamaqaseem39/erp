using ERP.Api.OpenApi;
using ERP.Api.Security;
using ERP.Api.Security.Permissions;
using ERP.Application.HRM;
using ERP.Shared.DTOs.HRM;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ERP.Api.Controllers.HRM;

/// <summary>HR side of the career portal: branding, publishing, vacancies on the portal, CVs and analytics (Questech HRMS §5).</summary>
[ApiController]
[Route("api/hrm/career-site")]
[Authorize]
[PermissionResource("hrm.careerSite")]
[ProducesBadRequest]
[ProducesUnauthorized]
[ProducesForbidden]
[ProducesNotFound]
public class CareerSiteController : ERP.Api.Abstractions.ControllerBase
{
    private readonly ICareerPortalService _service;
    public CareerSiteController(ICareerPortalService service, ILogger<CareerSiteController> logger) : base(logger) => _service = service;

    [HttpGet]
    [ProducesResponseType(typeof(CareerSiteDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Get() => Ok(await _service.GetSiteAsync(HttpContext.RequireTenantId()));

    [HttpPut]
    [ProducesResponseType(typeof(CareerSiteDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Save([FromBody] SaveCareerSiteDto dto) =>
        Ok(await _service.SaveSiteAsync(dto, HttpContext.RequireTenantId(), User.RequireUserId()));

    [HttpPost("jobs/{id:guid}/publish")]
    public async Task<IActionResult> Publish(Guid id)
    {
        await _service.SetJobPublishedAsync(id, true, HttpContext.RequireTenantId(), User.RequireUserId());
        return NoContent();
    }

    [HttpPost("jobs/{id:guid}/unpublish")]
    public async Task<IActionResult> Unpublish(Guid id)
    {
        await _service.SetJobPublishedAsync(id, false, HttpContext.RequireTenantId(), User.RequireUserId());
        return NoContent();
    }

    [HttpGet("analytics")]
    [ProducesResponseType(typeof(RecruitmentAnalyticsDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Analytics([FromQuery] DateTime? from = null, [FromQuery] DateTime? to = null) =>
        Ok(await _service.AnalyticsAsync(HttpContext.RequireTenantId(), from, to));

    [HttpGet("applications/{id:guid}/cv")]
    public async Task<IActionResult> Cv(Guid id)
    {
        var (content, name) = await _service.GetResumeAsync(id, HttpContext.RequireTenantId());
        var type = System.IO.Path.GetExtension(name).ToLowerInvariant() switch
        {
            ".pdf" => "application/pdf",
            ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            _ => "application/msword"
        };
        return File(content, type, name);
    }
}
