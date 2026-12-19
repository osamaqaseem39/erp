using ERP.Domain;

namespace ERP.Domain.Procurement;

// PO controls (client forms: PO Approval Workflow, PO Delivery Schedule, PR / Quotation to PO Conversion,
// PO Send to Vendor).

/// <summary>One step of the PO approval hierarchy (6 steps; step 6 only for registered POs).</summary>
public class PurchaseOrderApprovalStep : BaseEntity
{
    public Guid PurchaseOrderId { get; set; }
    /// <summary>Submission round — a PO returned for revision and resubmitted starts a new round.</summary>
    public int Round { get; set; } = 1;
    public int Sequence { get; set; }
    public string Role { get; set; } = string.Empty;
    public string Rule { get; set; } = string.Empty;
    /// <summary>Pending | Approved | Rejected | Returned for Revision | Not Required</summary>
    public string Decision { get; set; } = "Pending";
    public string? ApproverUserId { get; set; }
    public string? ApproverName { get; set; }
    public DateTime? DecisionDate { get; set; }
    public string? Comments { get; set; }
    public string? EvidenceRef { get; set; }
}

/// <summary>A scheduled delivery of part of a PO line.</summary>
public class PurchaseOrderSchedule : BaseEntity
{
    public Guid PurchaseOrderId { get; set; }
    public int LineNo { get; set; }
    public Guid ItemId { get; set; }
    /// <summary>One-time | Weekly | Monthly | Partial | Call-off</summary>
    public string DeliveryType { get; set; } = "One-time";
    public DateTime ScheduledDate { get; set; }
    public decimal ScheduledQty { get; set; }
    public string? Uom { get; set; }
    public string? DeliveryLocation { get; set; }
    /// <summary>Pending | Confirmed | Revised | Declined</summary>
    public string SupplierConfirmation { get; set; } = "Pending";
    public DateTime? ActualDeliveryDate { get; set; }
    public decimal ReceivedQty { get; set; }
    /// <summary>Planned | Confirmed | Partially Delivered | Delivered | Delayed | Cancelled</summary>
    public string Status { get; set; } = "Planned";
    public string? Remarks { get; set; }
}

/// <summary>Log of an approved PR / selected quotation converted (or blocked from converting) to a PO.</summary>
public class PoConversion : BaseEntity
{
    public string ConversionNumber { get; set; } = string.Empty;
    /// <summary>Approved PR | Approved RFQ / Quotation</summary>
    public string SourceType { get; set; } = string.Empty;
    public Guid SourceId { get; set; }
    public string? SourceNumber { get; set; }
    public Guid? VendorId { get; set; }
    public string? Scope { get; set; }
    public decimal SourceQty { get; set; }
    public decimal SourceValue { get; set; }
    public Guid? PurchaseOrderId { get; set; }
    public DateTime ConversionDate { get; set; } = DateTime.UtcNow;
    public string? ConvertedBy { get; set; }
    /// <summary>Converted | Blocked</summary>
    public string Status { get; set; } = "Converted";
    public string? ExceptionReason { get; set; }
}

/// <summary>Sending an issued PO to the vendor and tracking the acknowledgement.</summary>
public class PoDispatch : BaseEntity
{
    public string DispatchNumber { get; set; } = string.Empty;
    public Guid PurchaseOrderId { get; set; }
    /// <summary>Email | Supplier Portal | Hand Delivery | Courier | Other</summary>
    public string SendMethod { get; set; } = "Email";
    public string? VendorEmail { get; set; }
    public string? VendorContact { get; set; }
    public string? AttachmentRef { get; set; }
    public string? Subject { get; set; }
    public string? Message { get; set; }
    public string? SentBy { get; set; }
    public DateTime? DispatchDate { get; set; }
    /// <summary>Awaiting Acknowledgement | Acknowledged | Acknowledged with Changes | Rejected by Vendor | No Response</summary>
    public string? Acknowledgement { get; set; }
    public DateTime? AcknowledgementDate { get; set; }
    public string? AcknowledgementRef { get; set; }
    /// <summary>Draft | Sent | Acknowledged | Follow-up Required | Closed</summary>
    public string Status { get; set; } = "Draft";
    public DateTime? FollowUpDate { get; set; }
    public string? Remarks { get; set; }
}
