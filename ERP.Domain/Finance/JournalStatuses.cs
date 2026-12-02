namespace ERP.Domain.Finance;

/// <summary>
/// Journal statuses that sit in the general ledger. Reversing a posted journal marks the original
/// "Reversed" and posts a mirror journal, so both must be counted for the pair to net to zero.
/// </summary>
public static class JournalStatuses
{
    public const string Posted = "Posted";
    public const string Reversed = "Reversed";

    /// <summary>Filter value for <c>IJournalRepository.GetAllAsync</c>: posted or reversed journals.</summary>
    public const string Ledger = "Ledger";

    public static readonly string[] InLedger = [Posted, Reversed];

    public static bool IsInLedger(string? status) =>
        string.Equals(status, Posted, StringComparison.OrdinalIgnoreCase)
        || string.Equals(status, Reversed, StringComparison.OrdinalIgnoreCase);
}
