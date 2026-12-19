using ERP.Domain;

namespace ERP.Domain.Procurement;

public class PurchaseInvoice : BaseEntity
{
    public Guid CompanyId { get; set; }
    public Guid? POId { get; set; } // nullable, if directly invoiced
    public Guid VendorId { get; set; }
    public string InvoiceNumber { get; set; } = string.Empty;
    public DateTime InvoiceDate { get; set; }
    public DateTime DueDate { get; set; }
    public string Currency { get; set; } = "USD";
    public decimal TotalAmount { get; set; }
    public decimal TaxAmount { get; set; } = 0;
    public decimal NetPayable { get; set; }
    public string Status { get; set; } = "Pending"; // Pending, Paid, PartiallyPaid, Cancelled

    // Supplier invoice register (client audit)
    public Guid? GrnId { get; set; }
    public decimal FreightAmount { get; set; }
    public decimal WithholdingTax { get; set; }
    public string? PaymentTerms { get; set; }
    public string? ReceivedBy { get; set; }
    public string? AttachmentRef { get; set; }
    public string? Remarks { get; set; }
    /// <summary>null | Under Verification | On Hold | Matched | Mismatch — set by the 3-way match.</summary>
    public string? MatchStatus { get; set; }
    
    // Navigation properties
    public virtual Core.Company Company { get; set; } = null!;
    public virtual PurchaseOrder? PurchaseOrder { get; set; }
    public virtual Vendor Vendor { get; set; } = null!;
    public virtual ICollection<PurchaseInvoiceDetail> Details { get; set; } = new List<PurchaseInvoiceDetail>();
}
