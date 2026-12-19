using ERP.Domain;

namespace ERP.Domain.Procurement;

public class PurchaseOrder : BaseEntity
{
    public Guid CompanyId { get; set; }
    public Guid? RFQId { get; set; } // nullable, if derived from RFQ
    public Guid VendorId { get; set; }
    public string PurchaseOrderNumber { get; set; } = string.Empty;
    public DateTime OrderDate { get; set; } = DateTime.UtcNow;
    public DateTime ExpectedDeliveryDate { get; set; }
    public string Currency { get; set; } = "USD";
    public decimal TotalAmount { get; set; } = 0;
    public string PaymentTerms { get; set; } = string.Empty;
    public string DeliveryTerms { get; set; } = string.Empty;
    public string Status { get; set; } = "Draft"; // Draft, Issued, PartiallyReceived, Completed, Cancelled
    public new string CreatedBy { get; set; } = string.Empty;
    public string ApprovedBy { get; set; } = string.Empty;

    // PO controls (client audit: PO register / packaging & chemical PO / approval hierarchy)
    /// <summary>Registered | Unregistered (vendor tax registration drives the approval chain).</summary>
    public string? PoType { get; set; }
    /// <summary>Chemical | Packaging — chemicals and packaging are never combined in one PO.</summary>
    public string? MaterialCategory { get; set; }
    public string? VendorTaxStatus { get; set; }
    public Guid? PurchaseRequisitionId { get; set; }
    public string? ScheduleType { get; set; }
    public DateTime? ScheduleStartDate { get; set; }
    public DateTime? ScheduleEndDate { get; set; }
    public string? ShipTo { get; set; }
    /// <summary>Yes | No | Included in Price</summary>
    public string? TaxApplicable { get; set; }
    public decimal AdvancePaymentPercent { get; set; }
    /// <summary>Not Submitted | Pending | Approved | Rejected | Returned for Revision</summary>
    public string ApprovalStatus { get; set; } = "Not Submitted";
    public string? Remarks { get; set; }
    
    // Navigation properties
    public virtual Core.Company Company { get; set; } = null!;
    public virtual RequestForQuotation? RequestForQuotation { get; set; }
    public virtual Vendor Vendor { get; set; } = null!;
    public virtual ICollection<PurchaseOrderDetail> Details { get; set; } = new List<PurchaseOrderDetail>();
    public virtual ICollection<GoodsReceiptNote> GoodsReceiptNotes { get; set; } = new List<GoodsReceiptNote>();
    public virtual ICollection<PurchaseInvoice> PurchaseInvoices { get; set; } = new List<PurchaseInvoice>();
}
