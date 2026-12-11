namespace ERP.Shared.DTOs.Finance;

/// <summary>Create or edit a manual journal voucher. Set Post to post it straight away.</summary>
public class SaveJournalVoucherDto
{
    public DateTime Date { get; set; }
    public string? Narration { get; set; }
    public string? ReferenceNo { get; set; }
    public bool Post { get; set; }
    public string? IdempotencyKey { get; set; }
    public List<JournalVoucherLineDto> Lines { get; set; } = new();
}

public class JournalVoucherLineDto
{
    public Guid AccountId { get; set; }
    public string? AccountCode { get; set; }
    public string? AccountName { get; set; }
    public decimal Debit { get; set; }
    public decimal Credit { get; set; }
    public string? Narrative { get; set; }
    public Guid? CostCenterId { get; set; }
}

public class SetNarrationDto
{
    public string? Narration { get; set; }
}

/// <summary>A journal with its lines and what the user may do with it.</summary>
public class JournalVoucherDto
{
    public Guid JournalId { get; set; }
    public string JournalNumber { get; set; } = string.Empty;
    public string JournalType { get; set; } = string.Empty;
    public DateTime Date { get; set; }
    public string? Narration { get; set; }
    public string? ReferenceNo { get; set; }
    public string Status { get; set; } = string.Empty;
    public string? SourceTable { get; set; }
    public Guid? SourceId { get; set; }
    public bool IsManual { get; set; }
    /// <summary>Name of the closed period the date falls in, if any.</summary>
    public string? ClosedPeriod { get; set; }
    public bool CanEdit { get; set; }
    public bool CanReverse { get; set; }
    public Guid? ReversesJournalId { get; set; }
    public string? ReversesJournalNumber { get; set; }
    public Guid? ReversedByJournalId { get; set; }
    public string? ReversedByJournalNumber { get; set; }
    public DateTime? PostedAt { get; set; }
    public DateTime CreatedAt { get; set; }
    public decimal TotalDebit { get; set; }
    public decimal TotalCredit { get; set; }
    public List<JournalVoucherLineDto> Lines { get; set; } = new();
}
