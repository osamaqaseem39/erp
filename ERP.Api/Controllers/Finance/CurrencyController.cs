using ERP.Api.Errors;
using ERP.Api.OpenApi;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using ERP.Api.Abstractions;
using ERP.Application.Interfaces;
using ERP.Api.Validators.Finance;
using ERP.Shared.DTOs.Finance;
using ERP.Application.Core;
using ERP.Api.Security;
using ERP.Api.Extensions;

namespace ERP.Api.Controllers.Finance;

[ApiController]
[Route("api/finance/currencies")]
[Authorize]
[ProducesBadRequest]
[ProducesUnauthorized]
[ProducesForbidden]
[ProducesNotFound]
public class CurrencyController : ERP.Api.Abstractions.ControllerBase
{
    private readonly ICurrencyService _service;
    private readonly CreateCurrencyValidator _createValidator;
    private readonly UpdateCurrencyValidator _updateValidator;
    private readonly ICompanyProfileService _companies;

    public CurrencyController(
        ICurrencyService service,
        CreateCurrencyValidator createValidator,
        UpdateCurrencyValidator updateValidator,
        ICompanyProfileService companies,
        ILogger<CurrencyController> logger) : base(logger)
    {
        _service = service;
        _companies = companies;
        _createValidator = createValidator;
        _updateValidator = updateValidator;
    }

    [HttpGet("{currencyCode}")]
    [ProducesResponseType(typeof(CurrencyDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> GetById(string currencyCode) =>
        await HandleAsync(async () => Mark(await _service.GetByIdAsync(currencyCode), await BaseCurrencyAsync()));

    /// <summary>
    /// Currencies are one shared list; "base currency" is per company (its Company.Currency).
    /// Every read marks the caller's base currency; it is never stored on the shared row.
    /// </summary>
    private async Task<string> BaseCurrencyAsync()
    {
        Guid? companyId = Guid.TryParse(User.FindFirst(CurrentUser.CompanyIdClaim)?.Value, out var id) ? id : null;
        var ctx = await _companies.GetTenantContextAsync(companyId, HttpContext.RequireTenantId());
        return ctx.Currency ?? string.Empty;
    }

    private static CurrencyDto? Mark(CurrencyDto? dto, string baseCode)
    {
        if (dto != null) dto.IsBaseCurrency = string.Equals(dto.CurrencyCode, baseCode, StringComparison.OrdinalIgnoreCase);
        return dto;
    }

    private static IEnumerable<CurrencyDto> Mark(IEnumerable<CurrencyDto> list, string baseCode) =>
        list.Select(d => Mark(d, baseCode)!).ToList();

    [HttpGet]
    [ProducesResponseType(typeof(IEnumerable<CurrencyDto>), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> GetAll() =>
        await HandleAsync(async () => Mark(await _service.GetAllAsync(), await BaseCurrencyAsync()));

    [HttpGet("active")]
    [ProducesResponseType(typeof(IEnumerable<CurrencyDto>), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> GetActive() =>
        await HandleAsync(async () => Mark(await _service.GetActiveAsync(), await BaseCurrencyAsync()));

    [HttpPost]
    [ProducesResponseType(typeof(CurrencyDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Create([FromBody] CreateCurrencyDto dto)
    {
        var validationResult = await _createValidator.ValidateAsync(dto);
        if (!validationResult.IsValid)
            return BadRequest(ApiErrorMapper.ValidationError(validationResult.Errors));

        return await HandleAsync(() => _service.CreateAsync(dto));
    }

    [HttpPut("{currencyCode}")]
    [ProducesResponseType(typeof(CurrencyDto), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Update(string currencyCode, [FromBody] UpdateCurrencyDto dto)
    {
        dto.CurrencyCode = currencyCode;
        var validationResult = await _updateValidator.ValidateAsync(dto);
        if (!validationResult.IsValid)
            return BadRequest(ApiErrorMapper.ValidationError(validationResult.Errors));

        var baseCode = await BaseCurrencyAsync();
        var isBase = string.Equals(currencyCode, baseCode, StringComparison.OrdinalIgnoreCase);
        if (dto.IsBaseCurrency == false && isBase)
            return BadRequest(ApiErrorMapper.ValidationError([new FluentValidation.Results.ValidationFailure(
                nameof(dto.IsBaseCurrency), "This is the base currency. Make another currency the base instead.")]));
        if (dto.IsActive == false && isBase)
            return BadRequest(ApiErrorMapper.ValidationError([new FluentValidation.Results.ValidationFailure(
                nameof(dto.IsActive), "The base currency can't be deactivated. Make another currency the base first.")]));

        return await HandleAsync(async () =>
        {
            var updated = await _service.UpdateAsync(dto);
            if (dto.IsBaseCurrency == true && !isBase)
            {
                if (!updated.IsActive)
                    throw new ERP.Shared.Exceptions.ValidationException("An inactive currency can't be the base currency.");
                await _companies.SetCurrencyAsync(User.RequireCompanyId(), HttpContext.RequireTenantId(), currencyCode);
                baseCode = currencyCode;
            }
            return Mark(updated, baseCode)!;
        });
    }

    [HttpDelete("{currencyCode}")]
    [ProducesResponseType(OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Delete(string currencyCode) =>
        await HandleAsync(() => _service.DeleteAsync(currencyCode));

    [HttpGet("{currencyCode}/exists")]
    [ProducesResponseType(typeof(bool), OpenApiResponseTypes.Ok)]
    public async Task<IActionResult> Exists(string currencyCode) =>
        await HandleAsync(() => _service.ExistsAsync(currencyCode));
}
