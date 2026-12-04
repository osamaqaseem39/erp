namespace ERP.Domain.Finance;

/// <summary>
/// A currency as one company uses it: its own name, symbol and active flag.
/// The shared Currencies table stays a read-only master list of ISO codes (exchange rates reference it).
/// </summary>
public class CompanyCurrency
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TenantId { get; set; }
    public string CurrencyCode { get; set; } = string.Empty;
    public string CurrencyName { get; set; } = string.Empty;
    public string? Symbol { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
}
