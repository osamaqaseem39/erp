using ERP.Domain;

namespace ERP.Domain.Finance;

public class ChartOfAccount : BaseEntity
{
    public Guid AccountId { get; set; }
    public string AccountCode { get; set; } = string.Empty;
    public string AccountName { get; set; } = string.Empty;
    public string AccountType { get; set; } = string.Empty; // Asset/Liability/Equity/Revenue/Expense
    public Guid? ParentAccountId { get; set; }
    public string? CurrencyCode { get; set; }
    public string? Remarks { get; set; }
    public bool IsPostingAllowed { get; set; } = true;
    /// <summary>Debit or Credit. Defaults from AccountType; override for contra accounts.</summary>
    public string? NormalBalance { get; set; }
    /// <summary>Set when the account's detail lives in a subledger (Bank, Cash, Receivables, Payables, Employees, FixedAssets, Inventory, Tax). Manual journals can't post to it.</summary>
    public string? ControlType { get; set; }
    /// <summary>Order among siblings in the chart tree.</summary>
    public int SortOrder { get; set; }
    
    // Navigation properties
    public ChartOfAccount? ParentAccount { get; set; }
    public ICollection<ChartOfAccount> ChildAccounts { get; set; } = new List<ChartOfAccount>();
    public ICollection<JournalEntry> JournalEntries { get; set; } = new List<JournalEntry>();
    public ICollection<InvoiceLine> InvoiceLines { get; set; } = new List<InvoiceLine>();
    public ICollection<BillLine> BillLines { get; set; } = new List<BillLine>();
    public ICollection<BankAccount> BankAccounts { get; set; } = new List<BankAccount>();
    public ICollection<FixedAsset> FixedAssets { get; set; } = new List<FixedAsset>();
    public ICollection<Budget> Budgets { get; set; } = new List<Budget>();
    public ICollection<TaxCode> TaxCodes { get; set; } = new List<TaxCode>();
}
