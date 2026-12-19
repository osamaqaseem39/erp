using ERP.Shared.DTOs;

namespace ERP.Shared.DTOs.Core;

public class TenantDto : BaseDto
{
    public string Name { get; set; } = string.Empty;
    public string? TenantName { get; set; }
    public string Domain { get; set; } = string.Empty;
    public string Industry { get; set; } = string.Empty;
    public string Country { get; set; } = string.Empty;
    public string Status { get; set; } = "Active";
    /// <summary>Server-assigned logical DB name. Not accepted on create/update.</summary>
    public string DatabaseName { get; set; } = string.Empty;
    public new bool IsActive { get; set; } = true;
    /// <summary>True once the tenant has a company and roles, i.e. people can sign in and work in it.</summary>
    public bool IsSetUp { get; set; }
}

public class CreateTenantDto : CreateDto
{
    /// <summary>Optional setup done right after the tenant is created (company, roles, first admin).</summary>
    public TenantSetupDto? Setup { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? TenantName { get; set; }
    public string Domain { get; set; } = string.Empty;
    public string Industry { get; set; } = string.Empty;
    public string Country { get; set; } = string.Empty;
    public string Status { get; set; } = "Active";
    public new bool IsActive { get; set; } = true;
}

public class UpdateTenantDto : UpdateDto
{
    public string? Name { get; set; }
    public string? TenantName { get; set; }
    public string? Domain { get; set; }
    public string? Industry { get; set; }
    public string? Country { get; set; }
    public string? Status { get; set; }
    public bool? IsActive { get; set; }
}

/// <summary>
/// Minimal tenant fields for the public login tenant picker.
/// </summary>
public class LoginTenantOptionDto
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Domain { get; set; } = string.Empty;
}

/// <summary>Sets up a tenant so people can work in it: its company, roles and (optionally) a first admin.</summary>
public class TenantSetupDto
{
    /// <summary>Base currency for the new company (ISO code). Defaults to USD.</summary>
    public string? Currency { get; set; }
    public string? AdminEmail { get; set; }
    public string? AdminFirstName { get; set; }
    public string? AdminLastName { get; set; }
    public string? AdminPassword { get; set; }
    /// <summary>Month the fiscal year starts (1-12). Defaults to 7 (July-June). Used only when the tenant has no fiscal year yet.</summary>
    public int? FiscalYearStartMonth { get; set; }
}

public class TenantSetupResultDto
{
    public Guid TenantId { get; set; }
    public Guid CompanyId { get; set; }
    public bool CompanyCreated { get; set; }
    public int PermissionsAdded { get; set; }
    public int RolesCreated { get; set; }
    public string? FiscalYearCreated { get; set; }
    /// <summary>Accounts added from the standard chart (0 when the tenant already had a chart).</summary>
    public int ChartAccountsCreated { get; set; }
    public Guid? AdminUserId { get; set; }
    public string? AdminEmail { get; set; }
}
