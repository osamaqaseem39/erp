using ERP.Shared.DTOs;

namespace ERP.Shared.DTOs.Finance;

public class ChartOfAccountDto : BaseDto
{
    public Guid? AccountId { get; set; }
    public new Guid? TenantId { get; set; }
    public string? AccountCode { get; set; }
    public string? AccountName { get; set; }
    public string? AccountType { get; set; }
    public Guid? ParentAccountId { get; set; }
    public string? ParentAccountName { get; set; }
    public string? CurrencyCode { get; set; }
    public string? Remarks { get; set; }
    /// <summary>1-based depth from root (computed).</summary>
    public int? Level { get; set; }
    public bool? HasChildren { get; set; }
    public bool? IsActive { get; set; }
    public bool? IsPostingAllowed { get; set; }
    public string? NormalBalance { get; set; }
    public string? ControlType { get; set; }
    public int? SortOrder { get; set; }
    public new DateTime? CreatedAt { get; set; }
    public new DateTime? UpdatedAt { get; set; }
    public Guid? CreatedBy { get; set; }
    public Guid? UpdatedBy { get; set; }
}

public class CreateChartOfAccountDto : CreateDto
{
    public string AccountCode { get; set; } = string.Empty;
    public string AccountName { get; set; } = string.Empty;
    public string AccountType { get; set; } = string.Empty;
    public Guid? ParentAccountId { get; set; }
    public string? CurrencyCode { get; set; }
    public string? Remarks { get; set; }
    public new bool IsActive { get; set; } = true;
    public bool IsPostingAllowed { get; set; } = true;
    /// <summary>Debit/Credit; blank = default for the account type.</summary>
    public string? NormalBalance { get; set; }
    public string? ControlType { get; set; }
}

public class UpdateChartOfAccountDto : UpdateDto
{
    public Guid? AccountId { get; set; }
    public string? AccountCode { get; set; }
    public string? AccountName { get; set; }
    public string? AccountType { get; set; }
    public Guid? ParentAccountId { get; set; }
    public string? CurrencyCode { get; set; }
    public string? Remarks { get; set; }
    public bool? IsActive { get; set; }
    public bool? IsPostingAllowed { get; set; }
    public string? NormalBalance { get; set; }
    public string? ControlType { get; set; }
}

public class ChartOfAccountDeleteCheckDto
{
    public bool CanDelete { get; set; }
    public List<string> Reasons { get; set; } = new();
}

public class ReorderChartOfAccountsDto
{
    /// <summary>Sibling account ids in their new order.</summary>
    public List<Guid> AccountIds { get; set; } = new();
}

public class GlSummaryNodeDto
{
    public Guid AccountId { get; set; }
    public Guid? ParentAccountId { get; set; }
    public string AccountCode { get; set; } = string.Empty;
    public string AccountName { get; set; } = string.Empty;
    public string AccountType { get; set; } = string.Empty;
    public string NormalBalance { get; set; } = "Debit";
    public string? ControlType { get; set; }
    public bool IsPostable { get; set; }
    public bool IsActive { get; set; }
    public int Level { get; set; }
    public decimal Debit { get; set; }
    public decimal Credit { get; set; }
    /// <summary>Balance in the account's normal direction, rolled up from all descendants.</summary>
    public decimal Balance { get; set; }
    public List<GlSummaryNodeDto> Children { get; set; } = new();
}

public class AccountTransactionsReportDto
{
    public Guid AccountId { get; set; }
    public string AccountCode { get; set; } = string.Empty;
    public string AccountName { get; set; } = string.Empty;
    public string NormalBalance { get; set; } = "Debit";
    public DateTime? FromDate { get; set; }
    public DateTime? ToDate { get; set; }
    public decimal OpeningBalance { get; set; }
    public decimal TotalDebit { get; set; }
    public decimal TotalCredit { get; set; }
    public decimal ClosingBalance { get; set; }
    public string AccountType { get; set; } = string.Empty;
    public string? ControlType { get; set; }
    public bool IsGroup { get; set; }
    public bool IncludesSubAccounts { get; set; }
    /// <summary>all | unassigned | a document table name.</summary>
    public string Subledger { get; set; } = "all";
    /// <summary>Document tables the account's lines come from, for the sub-ledger filter.</summary>
    public List<string> SubledgerKinds { get; set; } = new();
    /// <summary>Parent groups from the top down.</summary>
    public List<AccountPathItemDto> Path { get; set; } = new();
    public List<AccountTransactionLineDto> Items { get; set; } = new();
}

public class AccountTransactionLineDto
{
    public DateTime Date { get; set; }
    public string JournalNumber { get; set; } = string.Empty;
    public string JournalType { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string? AccountCode { get; set; }
    public string? AccountName { get; set; }
    public decimal Debit { get; set; }
    public decimal Credit { get; set; }
    /// <summary>Running balance in the account's normal direction.</summary>
    public decimal Balance { get; set; }
    public Guid JournalId { get; set; }
    /// <summary>Document that created the journal (e.g. Invoices), for drill-back.</summary>
    public string? SourceTable { get; set; }
    public Guid? SourceId { get; set; }
}

public class AccountPathItemDto
{
    public Guid AccountId { get; set; }
    public string AccountCode { get; set; } = string.Empty;
    public string AccountName { get; set; } = string.Empty;
}

public static class GlControlTypes
{
    public static readonly string[] All = { "Bank", "Cash", "Receivables", "Payables", "Employees", "FixedAssets", "Inventory", "Tax" };
}

public class ChartOfAccountQuery
{
    public Guid TenantId { get; set; }
    public string? AccountType { get; set; }
    public bool? IsActive { get; set; }
    public int? Level { get; set; }
    public Guid? ParentAccountId { get; set; }
    public bool? PostingOnly { get; set; }
}
