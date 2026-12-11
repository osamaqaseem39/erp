using ERP.Application.Interfaces.Core;
using ERP.Domain.Core;
using ERP.Infrastructure.Repositories.Core;
using ERP.Shared.DTOs;
using ERP.Shared.DTOs.Core;
using ERP.Shared.Exceptions;

namespace ERP.Application.Core;

public class TenantService : ITenantService
{
    private readonly ITenantRepository _repository;
    private readonly ITenantProvisioningService? _provisioning;

    public TenantService(ITenantRepository repository, ITenantProvisioningService? provisioning = null)
    {
        _repository = repository;
        _provisioning = provisioning;
    }

    public async Task<TenantDto?> GetByIdAsync(Guid id)
    {
        var tenant = await _repository.GetByIdAsync(id);
        return tenant != null ? MapToDto(tenant) : null;
    }

    public async Task<IEnumerable<TenantDto>> GetAllAsync()
    {
        var tenants = await _repository.GetAllAsync();
        var setUp = _provisioning != null ? await _provisioning.SetUpTenantIdsAsync() : new HashSet<Guid>();
        return tenants.Select(t => { var d = MapToDto(t); d.IsSetUp = setUp.Contains(t.Id); return d; });
    }

    public async Task<IEnumerable<TenantDto>> GetActiveAsync()
    {
        var tenants = await _repository.GetActiveAsync();
        return tenants.Select(MapToDto);
    }

    public async Task<IEnumerable<LoginTenantOptionDto>> GetLoginOptionsAsync()
    {
        var tenants = await _repository.GetActiveAsync();
        return tenants.Select(t => new LoginTenantOptionDto
        {
            Id = t.Id,
            Name = t.TenantName,
            Domain = t.Domain
        });
    }

    public async Task<TenantDto?> GetByDomainAsync(string domain)
    {
        var tenant = await _repository.GetByDomainAsync(domain);
        return tenant != null ? MapToDto(tenant) : null;
    }

    public async Task<Guid> CreateAsync(CreateTenantDto dto)
    {
        var domain = (dto.Domain ?? string.Empty).Trim().ToLowerInvariant();
        if (await _repository.GetByDomainAsync(domain) != null)
            throw new ValidationException($"A tenant with domain {domain} already exists.");

        var tenant = new Tenant
        {
            Id = Guid.NewGuid(),
            TenantName = (dto.Name is { Length: > 0 } ? dto.Name : dto.TenantName ?? string.Empty).Trim(),
            Domain = (dto.Domain ?? string.Empty).Trim().ToLowerInvariant(),
            Industry = dto.Industry ?? string.Empty,
            Country = dto.Country ?? string.Empty,
            Status = dto.Status,
            // DB identity is assigned by the host — never taken from the client request.
            DatabaseName = $"ERP_{DbSafe(dto.Domain)}",
            ConnectionString = $"Server=localhost;Database=ERP_{DbSafe(dto.Domain)};Trusted_Connection=true;TrustServerCertificate=true;",
            IsActive = dto.IsActive,
            CreatedAt = DateTime.UtcNow,
            CreatedBy = dto.CreatedBy
        };

        var id = await _repository.CreateAsync(tenant);
        // New tenants are set up straight away (company + roles, and a first admin if given),
        // so people can sign in. Setup can be re-run from the tenant's "Set up" action.
        if (_provisioning != null)
            await _provisioning.SetUpAsync(id, dto.Setup ?? new TenantSetupDto(), dto.CreatedBy);
        return id;
    }

    public async Task<bool> UpdateAsync(UpdateTenantDto dto)
    {
        var tenant = await _repository.GetByIdAsync(dto.Id);
        if (tenant == null) return false;

        // Partial update: a field left out keeps its stored value.
        var name = dto.Name ?? dto.TenantName;
        if (!string.IsNullOrWhiteSpace(name)) tenant.TenantName = name.Trim();
        if (!string.IsNullOrWhiteSpace(dto.Domain)) tenant.Domain = dto.Domain.Trim().ToLowerInvariant();
        if (dto.Industry != null) tenant.Industry = dto.Industry;
        if (dto.Country != null) tenant.Country = dto.Country;
        if (!string.IsNullOrWhiteSpace(dto.Status)) tenant.Status = dto.Status;
        if (dto.IsActive.HasValue) tenant.IsActive = dto.IsActive.Value;
        tenant.UpdatedAt = DateTime.UtcNow;
        tenant.UpdatedBy = dto.UpdatedBy;

        return await _repository.UpdateAsync(tenant);
    }

    private static string DbSafe(string? domain) =>
        new string((domain ?? string.Empty).Trim().Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray());

    public async Task<bool> DeleteAsync(Guid id)
    {
        return await _repository.DeleteAsync(id);
    }

    public async Task<bool> SuspendAsync(Guid id)
    {
        var tenant = await _repository.GetByIdAsync(id);
        if (tenant == null) return false;

        tenant.IsActive = false;
        tenant.Status = "Suspended";
        tenant.UpdatedAt = DateTime.UtcNow;
        return await _repository.UpdateAsync(tenant);
    }

    public async Task<bool> ActivateAsync(Guid id)
    {
        var tenant = await _repository.GetByIdAsync(id);
        if (tenant == null) return false;

        tenant.IsActive = true;
        tenant.Status = "Active";
        tenant.UpdatedAt = DateTime.UtcNow;
        return await _repository.UpdateAsync(tenant);
    }

    private static TenantDto MapToDto(Tenant tenant)
    {
        return new TenantDto
        {
            Id = tenant.Id,
            Name = tenant.TenantName,
            Domain = tenant.Domain,
            Industry = tenant.Industry,
            Country = tenant.Country,
            Status = tenant.Status,
            DatabaseName = tenant.DatabaseName,
            IsActive = tenant.IsActive,
            CreatedAt = tenant.CreatedAt,
            UpdatedAt = tenant.UpdatedAt,
            CreatedBy = tenant.CreatedBy,
            UpdatedBy = tenant.UpdatedBy
        };
    }
}