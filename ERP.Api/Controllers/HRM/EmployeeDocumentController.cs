using ERP.Api.OpenApi;
using ERP.Api.Security;
using ERP.Api.Security.Permissions;
using ERP.Application.HRM;
using ERP.Shared.DTOs.HRM;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ERP.Api.Controllers.HRM;

[ApiController]
[Route("api/hrm/employee-documents")]
[Authorize]
[PermissionResource("hrm.employeeDocuments")]
[ProducesBadRequest]
[ProducesUnauthorized]
[ProducesForbidden]
[ProducesNotFound]
public class EmployeeDocumentController : ERP.Api.Abstractions.ControllerBase
{
    private readonly IEmployeeDocumentService _service;

    public EmployeeDocumentController(IEmployeeDocumentService service, ILogger<EmployeeDocumentController> logger) : base(logger) =>
        _service = service;

    [HttpGet]
    [ProducesResponseType(typeof(IEnumerable<EmployeeDocumentDto>), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> List([FromQuery] Guid? employeeId = null, [FromQuery] string? documentType = null) =>
        Ok(await _service.ListAsync(HttpContext.RequireTenantId(), employeeId, documentType));

    [HttpGet("expiring")]
    [ProducesResponseType(typeof(IEnumerable<EmployeeDocumentDto>), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Expiring([FromQuery] int withinDays = EmployeeDocumentService.ExpiringSoonDays) =>
        Ok(await _service.ListExpiringAsync(HttpContext.RequireTenantId(), withinDays));

    [HttpGet("types")]
    [ProducesResponseType(typeof(IEnumerable<string>), OpenApiResponseTypes.Ok)]
    public IActionResult Types() => Ok(EmployeeDocumentService.DocumentTypes);

    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(EmployeeDocumentDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Get(Guid id)
    {
        var row = await _service.GetAsync(id, HttpContext.RequireTenantId());
        return row == null ? NotFound() : Ok(row);
    }

    [HttpPost]
    [ProducesResponseType(typeof(EmployeeDocumentDto), OpenApiResponseTypes.Created)]
    public async Task<IActionResult> Create([FromBody] SaveEmployeeDocumentDto dto)
    {
        var result = await _service.CreateAsync(dto, HttpContext.RequireTenantId(), User.RequireUserId());
        return CreatedAtAction(nameof(Get), new { id = result.Id }, result);
    }

    [HttpPut("{id:guid}")]
    [ProducesResponseType(typeof(EmployeeDocumentDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Update(Guid id, [FromBody] SaveEmployeeDocumentDto dto) =>
        Ok(await _service.UpdateAsync(id, dto, HttpContext.RequireTenantId(), User.RequireUserId()));

    [HttpPost("{id:guid}/file")]
    [RequestSizeLimit(EmployeeDocumentService.MaxFileBytes + 1024 * 1024)]
    [ProducesResponseType(typeof(EmployeeDocumentDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Upload(Guid id, IFormFile file)
    {
        if (file == null || file.Length == 0) return BadRequest(new { error = "File is required." });
        await using var ms = new MemoryStream();
        await file.CopyToAsync(ms);
        return Ok(await _service.UploadAsync(id, file.FileName, file.ContentType, ms.ToArray(),
            HttpContext.RequireTenantId(), User.RequireUserId()));
    }

    [HttpGet("{id:guid}/file")]
    [ProducesResponseType(typeof(FileContentResult), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Download(Guid id)
    {
        var payload = await _service.DownloadAsync(id, HttpContext.RequireTenantId());
        if (payload == null) return NotFound(new { error = "No file attached to this document." });
        return File(payload.Content, payload.ContentType, payload.FileName);
    }

    [HttpDelete("{id:guid}")]
    [ProducesResponseType(OpenApiResponseTypes.NoContent)]
    public async Task<IActionResult> Delete(Guid id)
    {
        await _service.DeleteAsync(id, HttpContext.RequireTenantId(), User.RequireUserId());
        return NoContent();
    }
}
