using ERP.Api.Errors;
using ERP.Api.OpenApi;
using ERP.Api.Services;
using ERP.Api.Validators;
using ERP.Shared.DTOs.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Security.Claims;
using ERP.Application.Core;
using ERP.Api.Security;

namespace ERP.Api.Controllers;

[ApiController]
[Route("api/tenants")]
// Platform administration: SuperAdmin only. The two sign-in lookups below opt out with [AllowAnonymous].
[Authorize(Roles = "SuperAdmin,SUPER_ADMIN")]
[ProducesUnauthorized]
[ProducesForbidden]
public class TenantController : ERP.Api.Abstractions.ControllerBase
{
    private readonly ITenantApiService _tenantService;
    private readonly CreateTenantValidator _createValidator;
    private readonly UpdateTenantValidator _updateValidator;
    private readonly ITenantProvisioningService _provisioning;
    private readonly IAuthService _auth;

    public TenantController(
        ITenantApiService tenantService,
        CreateTenantValidator createValidator,
        UpdateTenantValidator updateValidator,
        ITenantProvisioningService provisioning,
        IAuthService auth,
        ILogger<TenantController> logger) : base(logger)
    {
        _provisioning = provisioning;
        _auth = auth;
        _tenantService = tenantService;
        _createValidator = createValidator;
        _updateValidator = updateValidator;
    }

    [HttpGet("{id}")]
    [ProducesResponseType(typeof(TenantDto), OpenApiResponseTypes.Ok)]
    [ProducesNotFound]
    public async Task<IActionResult> GetById(Guid id) =>
        await HandleAsync(() => _tenantService.GetByIdAsync(id));

    [HttpGet]
    [ProducesResponseType(typeof(IEnumerable<TenantDto>), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> GetAll() =>
        await HandleAsync(() => _tenantService.GetAllAsync());

    /// <summary>
    /// Public active-tenant list for the login tenant picker (id/name/domain only).
    /// </summary>
    [HttpGet("login-options")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(IEnumerable<LoginTenantOptionDto>), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> GetLoginOptions() =>
        await HandleAsync(() => _tenantService.GetLoginOptionsAsync());

    /// <summary>
    /// Public tenant lookup by domain for login UI (connection string never included).
    /// </summary>
    [HttpGet("domain/{domain}")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(TenantDto), OpenApiResponseTypes.Ok)]
    [ProducesNotFound]
    public async Task<IActionResult> GetByDomain(string domain) =>
        await HandleAsync(() => _tenantService.GetByDomainAsync(domain));

    [HttpPost]
    [ProducesResponseType(typeof(TenantDto), OpenApiResponseTypes.Ok)]
    [ProducesBadRequest]
    [ProducesConflict]
    public async Task<IActionResult> Create([FromBody] CreateTenantDto dto)
    {
        var validationResult = await _createValidator.ValidateAsync(dto);
        if (!validationResult.IsValid)
            return BadRequest(ApiErrorMapper.ValidationError(validationResult.Errors));

        return await HandleAsync(() => _tenantService.CreateAsync(dto));
    }

    /// <summary>
    /// Makes the tenant usable: company, permissions, built-in roles and (optionally) a first Administrator.
    /// Safe to run again on a tenant that is already set up.
    /// </summary>
    [HttpPost("{id:guid}/setup")]
    [ProducesResponseType(typeof(TenantSetupResultDto), OpenApiResponseTypes.Ok)]
    [ProducesBadRequest]
    [ProducesNotFound]
    public async Task<IActionResult> SetUp(Guid id, [FromBody] TenantSetupDto? dto) =>
        await HandleAsync(() => _provisioning.SetUpAsync(id, dto ?? new TenantSetupDto(), User.FindFirstValue(ClaimTypes.NameIdentifier)));

    /// <summary>
    /// Opens the tenant: returns a session in it as the platform admin's own login there
    /// (created on first use with the Administrator role). The caller keeps its original session to switch back.
    /// </summary>
    [HttpPost("{id:guid}/open")]
    [ProducesResponseType(typeof(AuthResponseDto), OpenApiResponseTypes.Ok)]
    [ProducesBadRequest]
    [ProducesNotFound]
    public async Task<IActionResult> Open(Guid id) =>
        await HandleAsync(() => _auth.OpenTenantAsync(User.RequireUserId(), HttpContext.RequireTenantId(), id));

    [HttpPut("{id}")]
    [ProducesResponseType(typeof(TenantDto), OpenApiResponseTypes.Ok)]
    [ProducesBadRequest]
    [ProducesNotFound]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateTenantDto dto)
    {
        dto.Id = id;
        var validationResult = await _updateValidator.ValidateAsync(dto);
        if (!validationResult.IsValid)
            return BadRequest(ApiErrorMapper.ValidationError(validationResult.Errors));

        return await HandleAsync(() => _tenantService.UpdateAsync(dto));
    }

    [HttpDelete("{id}")]
    [ProducesResponseType(OpenApiResponseTypes.Ok)]
    [ProducesNotFound]
    [ProducesConflict]
    public async Task<IActionResult> Delete(Guid id) =>
        await HandleAsync(() => _tenantService.DeleteAsync(id));
}
