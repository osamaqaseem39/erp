namespace ERP.Shared.DTOs.Finance;

public class LedgerJournalQuery
{
    public DateTime? From { get; set; }
    public DateTime? To { get; set; }
    /// <summary>Manual | Reversal | a document table name (Invoices, Bills…). Empty = all.</summary>
    public string? Source { get; set; }
    public string? Status { get; set; }
    /// <summary>Matches journal number, reference or narration.</summary>
    public string? Search { get; set; }
    public int Take { get; set; } = 500;
}

public class LedgerJournalRowDto
{
    public Guid JournalId { get; set; }
    public string JournalNumber { get; set; } = string.Empty;
    public DateTime Date { get; set; }
    public string? Narration { get; set; }
    public string? ReferenceNo { get; set; }
    public string JournalType { get; set; } = string.Empty;
    /// <summary>Manual, Reversal, or the source document table.</summary>
    public string Source { get; set; } = "Manual";
    public string? SourceTable { get; set; }
    public Guid? SourceId { get; set; }
    public string Status { get; set; } = string.Empty;
    public decimal Debit { get; set; }
    public decimal Credit { get; set; }
}

public class LedgerJournalListDto
{
    public List<LedgerJournalRowDto> Items { get; set; } = new();
    public int TotalCount { get; set; }
    public decimal TotalDebit { get; set; }
    public decimal TotalCredit { get; set; }
    /// <summary>Source values present in the period, for the filter.</summary>
    public List<string> Sources { get; set; } = new();
}

public class ControlAccountCardDto
{
    public string ControlType { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    /// <summary>Frontend route of the module that owns the records.</summary>
    public string? ModuleRoute { get; set; }
    public List<ControlAccountRefDto> Accounts { get; set; } = new();
    public decimal Balance { get; set; }
    /// <summary>False when this control type has no sub-ledger to reconcile against.</summary>
    public bool HasSubledger { get; set; }
    public List<SubledgerRecordDto> Records { get; set; } = new();
    public decimal SubledgerTotal { get; set; }
    /// <summary>Balance − sub-ledger total: postings not tied to a record, or a mismatch to investigate.</summary>
    public decimal Unassigned { get; set; }
    public bool Reconciled { get; set; }
}

public class ControlAccountRefDto
{
    public Guid AccountId { get; set; }
    public string AccountCode { get; set; } = string.Empty;
    public string AccountName { get; set; } = string.Empty;
    public decimal Balance { get; set; }
}

public class SubledgerRecordDto
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Code { get; set; }
    public decimal Balance { get; set; }
}

public class DivisionRowDto
{
    public Guid? CostCenterId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Code { get; set; }
    public decimal Revenue { get; set; }
    public decimal Expenses { get; set; }
    public decimal Profit { get; set; }
    /// <summary>Profit ÷ revenue × 100; null when there is no revenue.</summary>
    public decimal? MarginPercent { get; set; }
}

public class DivisionsReportDto
{
    public DateTime? From { get; set; }
    public DateTime? To { get; set; }
    public List<DivisionRowDto> Items { get; set; } = new();
    public DivisionRowDto Total { get; set; } = new() { Name = "Total" };
}
