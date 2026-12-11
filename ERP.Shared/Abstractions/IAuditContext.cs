namespace ERP.Shared.Abstractions;

/// <summary>Who is making the current change (audit trail, tenant write guard). Implemented from the HTTP request.</summary>
public interface IAuditContext
{
    Guid? UserId { get; }
    Guid? TenantId { get; }
    string? IpAddress { get; }
    string? UserAgent { get; }
    /// <summary>SuperAdmin works across tenants and is exempt from the tenant write guard.</summary>
    bool IsSuperAdmin { get; }
    /// <summary>The caller's company (from the sign-in token), used to fill CompanyId on new rows that omit it.</summary>
    Guid? CompanyId => null;
    /// <summary>May post into a closed accounting period (admin backdate).</summary>
    bool CanBackdate => IsSuperAdmin;
}
