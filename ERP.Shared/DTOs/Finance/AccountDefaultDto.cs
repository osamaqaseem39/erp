using ERP.Shared.DTOs;

namespace ERP.Shared.DTOs.Finance;

public static class AccountPurposes
{
    public const string Cash = "Cash";
    public const string BankClearing = "BankClearing";
    public const string AccountsReceivable = "AccountsReceivable";
    public const string AccountsPayable = "AccountsPayable";
    public const string SalesRevenue = "SalesRevenue";
    public const string SalesReturns = "SalesReturns";
    public const string PurchaseReturns = "PurchaseReturns";
    public const string CostOfGoodsSold = "CostOfGoodsSold";
    public const string Inventory = "Inventory";
    public const string InputTax = "InputTax";
    public const string OutputTax = "OutputTax";
    public const string RetainedEarnings = "RetainedEarnings";
    public const string ExchangeGain = "ExchangeGain";
    public const string ExchangeLoss = "ExchangeLoss";
    public const string DepreciationExpense = "DepreciationExpense";
    public const string AccumulatedDepreciation = "AccumulatedDepreciation";
    public const string StockAdjustment = "StockAdjustment";
    public const string WithholdingTaxPayable = "WithholdingTaxPayable";

    public static readonly IReadOnlyList<string> All =
    [
        Cash, BankClearing, AccountsReceivable, AccountsPayable,
        SalesRevenue, SalesReturns, PurchaseReturns, CostOfGoodsSold, Inventory,
        InputTax, OutputTax, RetainedEarnings, ExchangeGain, ExchangeLoss,
        DepreciationExpense, AccumulatedDepreciation, StockAdjustment, WithholdingTaxPayable
    ];

    /// <summary>Plain-language label and what each purpose is used for.</summary>
    public static readonly IReadOnlyDictionary<string, (string Label, string UsedFor)> Info =
        new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase)
        {
            [Cash] = ("Cash", "Cash receipts and payments"),
            [BankClearing] = ("Bank clearing", "Bank receipts and payments not yet matched"),
            [AccountsReceivable] = ("Accounts receivable", "What customers owe: invoices, credit notes, receipts"),
            [AccountsPayable] = ("Accounts payable", "What you owe suppliers: bills, debit notes, payments"),
            [SalesRevenue] = ("Sales revenue", "Income from sales invoices"),
            [SalesReturns] = ("Sales returns", "Credit notes to customers"),
            [PurchaseReturns] = ("Purchase returns", "Debit notes to suppliers"),
            [CostOfGoodsSold] = ("Cost of goods sold", "Cost of stock shipped to customers"),
            [Inventory] = ("Inventory", "Value of stock on hand"),
            [InputTax] = ("Input tax", "Tax paid on purchases (recoverable)"),
            [OutputTax] = ("Output tax", "Tax charged on sales (payable)"),
            [RetainedEarnings] = ("Retained earnings", "Year-end close of profit and loss"),
            [ExchangeGain] = ("Exchange gain", "Gains from currency revaluation"),
            [ExchangeLoss] = ("Exchange loss", "Losses from currency revaluation"),
            [DepreciationExpense] = ("Depreciation expense", "Monthly depreciation of fixed assets"),
            [StockAdjustment] = ("Stock adjustments", "Stock written on or off by adjustments (falls back to Cost of goods sold)"),
            [AccumulatedDepreciation] = ("Accumulated depreciation", "Running total of depreciation (contra asset)"),
            [WithholdingTaxPayable] = ("Withholding tax payable", "Tax withheld from supplier payments, owed to the tax authority"),
        };

    /// <summary>A purpose may map to a control account only when the control type matches.</summary>
    public static readonly IReadOnlyDictionary<string, string[]> AllowedControlTypes =
        new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            [Cash] = ["Cash"],
            [BankClearing] = ["Bank"],
            [AccountsReceivable] = ["Receivables"],
            [AccountsPayable] = ["Payables"],
            [Inventory] = ["Inventory"],
            [InputTax] = ["Tax"],
            [OutputTax] = ["Tax"],
            [WithholdingTaxPayable] = ["Tax"],
            [AccumulatedDepreciation] = ["FixedAssets"],
        };
}

/// <summary>One row of the mappings checklist: a purpose and the account in force today.</summary>
public class AccountMappingChecklistItemDto
{
    public string Purpose { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public string UsedFor { get; set; } = string.Empty;
    /// <summary>Mapped | Missing | Inactive (the mapped account was deactivated).</summary>
    public string Status { get; set; } = "Missing";
    public Guid? AccountDefaultId { get; set; }
    public Guid? AccountId { get; set; }
    public string? AccountCode { get; set; }
    public string? AccountName { get; set; }
    public DateTime? EffectiveFrom { get; set; }
    /// <summary>Control types this purpose may point at (others must be ordinary posting accounts).</summary>
    public string[] AllowedControlTypes { get; set; } = [];
    public int HistoryCount { get; set; }
}

public class AccountDefaultDto : BaseDto
{
    public Guid? AccountDefaultId { get; set; }
    public string Purpose { get; set; } = string.Empty;
    public Guid AccountId { get; set; }
    public string? AccountCode { get; set; }
    public string? AccountName { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime? EffectiveFrom { get; set; }
}

public class UpsertAccountDefaultDto
{
    public string Purpose { get; set; } = string.Empty;
    public Guid AccountId { get; set; }
    public bool IsActive { get; set; } = true;
    /// <summary>Optional start date. A new date adds a mapping (history kept); the same date updates it.</summary>
    public DateTime? EffectiveFrom { get; set; }
}

public class UpsertAccountDefaultsDto
{
    public List<UpsertAccountDefaultDto> Defaults { get; set; } = new();
}

/// <summary>Last-used cash/bank + cost center for typed voucher forms (Default Voucher).</summary>
public class VoucherDefaultsDto
{
    public Guid? CashOrBankAccountId { get; set; }
    public string? CashOrBankAccountCode { get; set; }
    public string? CashOrBankAccountName { get; set; }
    public Guid? CostCenterId { get; set; }
}
