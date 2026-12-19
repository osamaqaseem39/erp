using ERP.Domain;

namespace ERP.Domain.Procurement;

// Payables controls (client forms: Supplier Invoice Register, 3-Way Matching, Accounts Payment Voucher).

/// <summary>PO vs GRN vs supplier invoice check, with finance approval.</summary>
public class ThreeWayMatch : BaseEntity
{
    public string MatchNumber { get; set; } = string.Empty;
    public Guid PurchaseInvoiceId { get; set; }
    public Guid PurchaseOrderId { get; set; }
    public Guid VendorId { get; set; }
    /// <summary>GRN numbers the check used (comma separated).</summary>
    public string? GrnNumbers { get; set; }
    public decimal PoAmount { get; set; }
    public decimal GrnAcceptedValue { get; set; }
    public decimal InvoiceAmount { get; set; }
    public decimal PoVariance { get; set; }
    public decimal GrnVariance { get; set; }
    /// <summary>Yes | No | Not Applicable</summary>
    public string QtyMatch { get; set; } = "No";
    public string PriceMatch { get; set; } = "No";
    public string TaxMatch { get; set; } = "Not Applicable";
    public string DocumentsComplete { get; set; } = "No";
    public decimal TolerancePercent { get; set; }
    /// <summary>MATCHED | HOLD</summary>
    public string Result { get; set; } = "HOLD";
    public string? Exception { get; set; }
    public string? Resolution { get; set; }
    public string? CheckedByUserId { get; set; }
    public string? CheckedBy { get; set; }
    public DateTime CheckDate { get; set; } = DateTime.UtcNow;
    /// <summary>Pending | Approved | Rejected | Returned for Clarification | Superseded</summary>
    public string FinanceApproval { get; set; } = "Pending";
    public string? ApprovedBy { get; set; }
    public DateTime? ApprovalDate { get; set; }
    public string? ApprovalComments { get; set; }

    public ICollection<ThreeWayMatchLine> Lines { get; set; } = new List<ThreeWayMatchLine>();
}

public class ThreeWayMatchLine : BaseEntity
{
    public Guid MatchId { get; set; }
    public Guid ItemId { get; set; }
    public decimal PoQty { get; set; }
    public decimal GrnQty { get; set; }
    public decimal InvoiceQty { get; set; }
    public decimal PoPrice { get; set; }
    public decimal InvoicePrice { get; set; }
    public bool QtyOk { get; set; }
    public bool PriceOk { get; set; }
    public string? Note { get; set; }

    public ThreeWayMatch Match { get; set; } = null!;
}

/// <summary>Payment voucher for a matched supplier invoice: prepared, checked, authorized, paid.</summary>
public class PaymentVoucher : BaseEntity
{
    public string VoucherNumber { get; set; } = string.Empty;
    public Guid VendorId { get; set; }
    public Guid PurchaseInvoiceId { get; set; }
    public Guid? BillId { get; set; }
    public Guid? PurchaseOrderId { get; set; }
    public Guid? MatchId { get; set; }
    public string Currency { get; set; } = "PKR";
    public decimal InvoiceTotal { get; set; }
    public decimal ApprovedPayable { get; set; }
    public decimal AdvancePaid { get; set; }
    public decimal Withholding { get; set; }
    public decimal NetPayment { get; set; }
    public DateTime? PaymentDueDate { get; set; }
    public DateTime? PaymentDate { get; set; }
    /// <summary>Bank Transfer | Cheque | Online Banking | Cash (within policy) | Other</summary>
    public string PaymentMethod { get; set; } = "Bank Transfer";
    public Guid? BankAccountId { get; set; }
    public string? TransactionRef { get; set; }
    public string? PreparedByUserId { get; set; }
    public string? PreparedBy { get; set; }
    public string? CheckedByUserId { get; set; }
    public string? CheckedBy { get; set; }
    public string? AuthorizedByUserId { get; set; }
    public string? AuthorizedBy { get; set; }
    /// <summary>Pending Match | Pending Approval | Approved for Payment | Paid | Partially Paid | On Hold | Rejected</summary>
    public string Status { get; set; } = "Pending Approval";
    public string? HeldFromStatus { get; set; }
    public Guid? PaymentId { get; set; }
    public string? RemittanceRef { get; set; }
    public string? Remarks { get; set; }
}
