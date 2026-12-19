namespace ERP.Shared.DTOs.Procurement;

// ---------- 3-way match ----------

public class ThreeWayMatchLineDto
{
    public Guid ItemId { get; set; }
    public string? ItemCode { get; set; }
    public string? ItemName { get; set; }
    public decimal PoQty { get; set; }
    public decimal GrnQty { get; set; }
    public decimal InvoiceQty { get; set; }
    public decimal PoPrice { get; set; }
    public decimal InvoicePrice { get; set; }
    public bool QtyOk { get; set; }
    public bool PriceOk { get; set; }
    public string? Note { get; set; }
}

public class ThreeWayMatchDto
{
    public Guid Id { get; set; }
    public string MatchNumber { get; set; } = string.Empty;
    public Guid PurchaseInvoiceId { get; set; }
    public string? VendorInvoiceNumber { get; set; }
    public Guid PurchaseOrderId { get; set; }
    public string? PurchaseOrderNumber { get; set; }
    public Guid VendorId { get; set; }
    public string? VendorName { get; set; }
    public string? GrnNumbers { get; set; }
    public decimal PoAmount { get; set; }
    public decimal GrnAcceptedValue { get; set; }
    public decimal InvoiceAmount { get; set; }
    public decimal PoVariance { get; set; }
    public decimal GrnVariance { get; set; }
    public string QtyMatch { get; set; } = "No";
    public string PriceMatch { get; set; } = "No";
    public string TaxMatch { get; set; } = "Not Applicable";
    public string DocumentsComplete { get; set; } = "No";
    public decimal TolerancePercent { get; set; }
    public string Result { get; set; } = "HOLD";
    public string? Exception { get; set; }
    public string? Resolution { get; set; }
    public string? CheckedBy { get; set; }
    public DateTime CheckDate { get; set; }
    public string FinanceApproval { get; set; } = "Pending";
    public string? ApprovedBy { get; set; }
    public DateTime? ApprovalDate { get; set; }
    public string? ApprovalComments { get; set; }
    public List<ThreeWayMatchLineDto> Lines { get; set; } = new();
}

public class RunThreeWayMatchDto
{
    public Guid PurchaseInvoiceId { get; set; }
    /// <summary>Yes | No | Not Applicable — COA / delivery note / tax invoice etc. received.</summary>
    public string? DocumentsComplete { get; set; }
    public string? Exception { get; set; }
}

public class MatchDecisionDto
{
    /// <summary>Approved | Rejected | Returned for Clarification</summary>
    public string Decision { get; set; } = string.Empty;
    /// <summary>Required to approve a HOLD: how the exception was resolved.</summary>
    public string? Resolution { get; set; }
    public string? Comments { get; set; }
}

// ---------- payment voucher ----------

public class PaymentVoucherDto
{
    public Guid Id { get; set; }
    public string VoucherNumber { get; set; } = string.Empty;
    public Guid VendorId { get; set; }
    public string? VendorName { get; set; }
    public Guid PurchaseInvoiceId { get; set; }
    public string? VendorInvoiceNumber { get; set; }
    public Guid? BillId { get; set; }
    public Guid? PurchaseOrderId { get; set; }
    public string? PurchaseOrderNumber { get; set; }
    public string? GrnNumbers { get; set; }
    public Guid? MatchId { get; set; }
    public string? MatchNumber { get; set; }
    public string Currency { get; set; } = "PKR";
    public decimal InvoiceTotal { get; set; }
    public decimal ApprovedPayable { get; set; }
    public decimal AdvancePaid { get; set; }
    public decimal Withholding { get; set; }
    public decimal NetPayment { get; set; }
    public DateTime? PaymentDueDate { get; set; }
    public DateTime? PaymentDate { get; set; }
    public string PaymentMethod { get; set; } = "Bank Transfer";
    public Guid? BankAccountId { get; set; }
    public string? TransactionRef { get; set; }
    public string? PreparedBy { get; set; }
    public string? CheckedBy { get; set; }
    public string? AuthorizedBy { get; set; }
    public string Status { get; set; } = "Pending Approval";
    public Guid? PaymentId { get; set; }
    public string? RemittanceRef { get; set; }
    public string? Remarks { get; set; }
}

public class SavePaymentVoucherDto
{
    public Guid PurchaseInvoiceId { get; set; }
    public string? PaymentMethod { get; set; }
    public Guid? BankAccountId { get; set; }
    public DateTime? PaymentDueDate { get; set; }
    /// <summary>Leave empty to pay the bill's open balance.</summary>
    public decimal? ApprovedPayable { get; set; }
    public decimal? AdvancePaid { get; set; }
    /// <summary>Leave empty to use the withholding tax on the supplier invoice.</summary>
    public decimal? Withholding { get; set; }
    public string? Remarks { get; set; }
}

public class VoucherReasonDto
{
    public string? Reason { get; set; }
}

public class PayVoucherDto
{
    public DateTime? PaymentDate { get; set; }
    public string? TransactionRef { get; set; }
    public string? RemittanceRef { get; set; }
}
