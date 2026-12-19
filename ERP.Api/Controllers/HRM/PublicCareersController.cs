using ERP.Application.HRM;
using ERP.Shared.DTOs.HRM;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace ERP.Api.Controllers.HRM;

/// <summary>
/// Public career portal (no sign-in). Only companies that published a career page are reachable, only published open
/// vacancies are listed, and nothing personal is ever returned. Rate-limited per IP.
/// </summary>
[ApiController]
[Route("api/public/careers/{slug}")]
[AllowAnonymous]
[EnableRateLimiting("careers-read")]
public class PublicCareersController : ControllerBase
{
    private readonly ICareerPortalService _service;
    public PublicCareersController(ICareerPortalService service) => _service = service;

    [HttpGet]
    public async Task<IActionResult> Site(string slug) => Ok(await _service.PublicSiteAsync(slug));

    [HttpGet("jobs/{jobId:guid}")]
    public async Task<IActionResult> Job(string slug, Guid jobId) => Ok(await _service.PublicJobAsync(slug, jobId));

    [HttpPost("jobs/{jobId:guid}/apply")]
    [EnableRateLimiting("careers-apply")]
    [RequestSizeLimit(6 * 1024 * 1024)]
    [RequestFormLimits(MultipartBodyLengthLimit = 6 * 1024 * 1024)]
    public async Task<IActionResult> Apply(string slug, Guid jobId, [FromForm] PublicApplyDto dto, IFormFile? cv)
    {
        byte[]? bytes = null;
        if (cv != null)
        {
            if (cv.Length > CareerPortalService.MaxCvBytes) return BadRequest(new { message = "CV must be 5 MB or smaller." });
            using var ms = new MemoryStream();
            await cv.CopyToAsync(ms);
            bytes = ms.ToArray();
        }
        return Ok(await _service.ApplyAsync(slug, jobId, dto, cv?.FileName, bytes));
    }

    [HttpGet("applications/{code}")]
    public async Task<IActionResult> Track(string slug, string code) => Ok(await _service.TrackAsync(slug, code));
}
