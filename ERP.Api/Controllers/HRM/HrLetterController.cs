using ERP.Api.OpenApi;
using ERP.Api.Security;
using ERP.Api.Security.Permissions;
using ERP.Application.HRM;
using ERP.Shared.DTOs.HRM;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ERP.Api.Controllers.HRM;

/// <summary>HR letter templates (Questech HRMS §4).</summary>
[ApiController]
[Route("api/hrm/letter-templates")]
[Authorize]
[PermissionResource("hrm.letterTemplates")]
[ProducesBadRequest]
[ProducesUnauthorized]
[ProducesForbidden]
[ProducesNotFound]
public class LetterTemplateController : ERP.Api.Abstractions.ControllerBase
{
    private readonly IHrLetterService _service;
    public LetterTemplateController(IHrLetterService service, ILogger<LetterTemplateController> logger) : base(logger) => _service = service;

    [HttpGet]
    [ProducesResponseType(typeof(IEnumerable<LetterTemplateDto>), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> List() => Ok(await _service.ListTemplatesAsync(HttpContext.RequireTenantId()));

    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(LetterTemplateDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Get(Guid id)
    {
        var row = (await _service.ListTemplatesAsync(HttpContext.RequireTenantId())).FirstOrDefault(t => t.Id == id);
        return row == null ? NotFound() : Ok(row);
    }

    [HttpPost]
    [ProducesResponseType(typeof(LetterTemplateDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Create([FromBody] SaveLetterTemplateDto dto) =>
        Ok(await _service.SaveTemplateAsync(null, dto, HttpContext.RequireTenantId(), User.RequireUserId()));

    [HttpPut("{id:guid}")]
    [ProducesResponseType(typeof(LetterTemplateDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Update(Guid id, [FromBody] SaveLetterTemplateDto dto) =>
        Ok(await _service.SaveTemplateAsync(id, dto, HttpContext.RequireTenantId(), User.RequireUserId()));
}

/// <summary>HR letters generated from templates; approval-gated templates go through the approval engine.</summary>
[ApiController]
[Route("api/hrm/letters")]
[Authorize]
[PermissionResource("hrm.letters")]
[ProducesBadRequest]
[ProducesUnauthorized]
[ProducesForbidden]
[ProducesNotFound]
public class HrLetterController : ERP.Api.Abstractions.ControllerBase
{
    private readonly IHrLetterService _service;
    public HrLetterController(IHrLetterService service, ILogger<HrLetterController> logger) : base(logger) => _service = service;

    [HttpGet]
    [ProducesResponseType(typeof(IEnumerable<HrLetterDto>), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> List([FromQuery] Guid? employeeId = null) =>
        Ok(await _service.ListAsync(HttpContext.RequireTenantId(), employeeId));

    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(HrLetterDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Get(Guid id)
    {
        var row = await _service.GetAsync(id, HttpContext.RequireTenantId());
        return row == null ? NotFound() : Ok(row);
    }

    [HttpPost]
    [ProducesResponseType(typeof(HrLetterDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Generate([FromBody] GenerateHrLetterDto dto) =>
        Ok(await _service.GenerateAsync(dto, HttpContext.RequireTenantId(), User.RequireUserId()));

    [HttpPost("{id:guid}/approve")]
    [ProducesResponseType(typeof(HrLetterDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Approve(Guid id, [FromBody] HrLetterDecisionDto? dto = null) =>
        Ok(await _service.ApproveAsync(id, dto?.Comments, HttpContext.RequireTenantId(), User.RequireUserId()));

    [HttpPost("{id:guid}/reject")]
    [ProducesResponseType(typeof(HrLetterDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Reject(Guid id, [FromBody] HrLetterDecisionDto dto) =>
        Ok(await _service.RejectAsync(id, dto.Comments, HttpContext.RequireTenantId(), User.RequireUserId()));
}
