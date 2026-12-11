namespace ERP.Domain.Finance;

/// <summary>
/// Share of one journal line charged to a cost center or project. A line may be split across several
/// targets per dimension; percentages per dimension add up to at most 100 (the rest stays unallocated).
/// Amounts are not stored: reports apply the percentage to the line's debit − credit.
/// A line with no splits for a dimension falls back to its own CostCenterId / ProjectId at 100%.
/// </summary>
public class JournalEntryAnalytic
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TenantId { get; set; }
    public Guid JournalId { get; set; }
    /// <summary>The line's EntryId.</summary>
    public Guid EntryId { get; set; }
    /// <summary>CostCenter or Project.</summary>
    public string Dimension { get; set; } = string.Empty;
    public Guid TargetId { get; set; }
    public decimal Percentage { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
