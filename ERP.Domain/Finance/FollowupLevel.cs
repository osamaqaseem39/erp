namespace ERP.Domain.Finance;

/// <summary>
/// A step in chasing overdue customer invoices, e.g. "Reminder" at 7 days, "Call" at 30, "Stop credit" at 60.
/// A customer reaches a level once their oldest overdue invoice is at least <see cref="DaysOverdue"/> days late.
/// </summary>
public class FollowupLevel : BaseEntity
{
    public string Name { get; set; } = string.Empty;
    public int DaysOverdue { get; set; }
    /// <summary>What the user should do at this level (shown on the follow-up list).</summary>
    public string? Action { get; set; }
    /// <summary>Suggested reminder text.</summary>
    public string? MessageTemplate { get; set; }
    /// <summary>Flag the customer so new sales orders can be held.</summary>
    public bool BlockCredit { get; set; }
}
