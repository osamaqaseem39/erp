namespace ERP.Domain.Finance;

/// <summary>One recorded follow-up with a customer about overdue invoices.</summary>
public class CustomerFollowup : BaseEntity
{
    public Guid CustomerId { get; set; }
    public Guid? FollowupLevelId { get; set; }
    public string LevelName { get; set; } = string.Empty;
    public int LevelDays { get; set; }
    public DateTime FollowupDate { get; set; }
    /// <summary>Overdue amount at the time of the follow-up.</summary>
    public decimal OverdueAmount { get; set; }
    public string? Note { get; set; }
    /// <summary>Do not chase again before this date (e.g. the customer promised to pay).</summary>
    public DateTime? NextActionDate { get; set; }
}
