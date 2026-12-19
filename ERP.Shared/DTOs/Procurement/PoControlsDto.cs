namespace ERP.Shared.DTOs.Procurement;

// ---------- PO approval hierarchy ----------

public class PoApprovalStepDto
{
    public Guid Id { get; set; }
    public Guid PurchaseOrderId { get; set; }
    public string? PurchaseOrderNumber { get; set; }
    public string? PoType { get; set; }
    public string? MaterialCategory { get; set; }
    public string? VendorName { get; set; }
    public decimal PoValue { get; set; }
    public int Round { get; set; }
    public int Sequence { get; set; }
    public string Role { get; set; } = string.Empty;
    public string Rule { get; set; } = string.Empty;
    public string Decision { get; set; } = "Pending";
    /// <summary>True when this is the step waiting for a decision now.</summary>
    public bool IsCurrent { get; set; }
    public string? ApproverName { get; set; }
    public DateTime? DecisionDate { get; set; }
    public string? Comments { get; set; }
    public string? EvidenceRef { get; set; }
}

public class PoApprovalDecisionDto
{
    /// <summary>Approved | Rejected | Returned for Revision</summary>
    public string Decision { get; set; } = string.Empty;
    public string? Comments { get; set; }
    public string? EvidenceRef { get; set; }
}

// ---------- delivery schedule ----------

public class PoScheduleDto
{
    public Guid Id { get; set; }
    public Guid PurchaseOrderId { get; set; }
    public string? PurchaseOrderNumber { get; set; }
    public int LineNo { get; set; }
    public Guid ItemId { get; set; }
    public string? ItemCode { get; set; }
    public string? ItemName { get; set; }
    public string DeliveryType { get; set; } = "One-time";
    public DateTime ScheduledDate { get; set; }
    public decimal ScheduledQty { get; set; }
    public string? Uom { get; set; }
    public string? DeliveryLocation { get; set; }
    public string SupplierConfirmation { get; set; } = "Pending";
    public DateTime? ActualDeliveryDate { get; set; }
    public decimal ReceivedQty { get; set; }
    public decimal BalanceQty { get; set; }
    public string Status { get; set; } = "Planned";
    public string? Remarks { get; set; }
}

public class SavePoScheduleDto
{
    public Guid PurchaseOrderId { get; set; }
    public Guid ItemId { get; set; }
    public string? DeliveryType { get; set; }
    public DateTime ScheduledDate { get; set; }
    public decimal ScheduledQty { get; set; }
    public string? Uom { get; set; }
    public string? DeliveryLocation { get; set; }
    public string? SupplierConfirmation { get; set; }
    public DateTime? ActualDeliveryDate { get; set; }
    public decimal ReceivedQty { get; set; }
    /// <summary>Only Cancelled is accepted; the other statuses are derived.</summary>
    public string? Status { get; set; }
    public string? Remarks { get; set; }
}

// ---------- PR / quotation -> PO conversion ----------

public class PoConversionDto
{
    public Guid Id { get; set; }
    public string ConversionNumber { get; set; } = string.Empty;
    public string SourceType { get; set; } = string.Empty;
    public Guid SourceId { get; set; }
    public string? SourceNumber { get; set; }
    public Guid? VendorId { get; set; }
    public string? VendorName { get; set; }
    public string? Scope { get; set; }
    public decimal SourceQty { get; set; }
    public decimal SourceValue { get; set; }
    public Guid? PurchaseOrderId { get; set; }
    public string? PurchaseOrderNumber { get; set; }
    public DateTime ConversionDate { get; set; }
    public string? ConvertedBy { get; set; }
    public string Status { get; set; } = string.Empty;
    public string? ExceptionReason { get; set; }
}

public class ConvertToPoDto
{
    /// <summary>Approved PR | Approved RFQ / Quotation</summary>
    public string SourceType { get; set; } = string.Empty;
    /// <summary>Purchase requisition id (Approved PR).</summary>
    public Guid? PurchaseRequisitionId { get; set; }
    /// <summary>Supplier sample / quotation id (Approved RFQ / Quotation).</summary>
    public Guid? SupplierSampleId { get; set; }
    /// <summary>Vendor for a PR conversion (a quotation brings its own vendor).</summary>
    public Guid? VendorId { get; set; }
    public string? PoType { get; set; }
    public string? MaterialCategory { get; set; }
    public string? Remarks { get; set; }
}

// ---------- send PO to vendor ----------

public class PoDispatchDto
{
    public Guid Id { get; set; }
    public string DispatchNumber { get; set; } = string.Empty;
    public Guid PurchaseOrderId { get; set; }
    public string? PurchaseOrderNumber { get; set; }
    public DateTime? PoDate { get; set; }
    public string? PoType { get; set; }
    public string? VendorName { get; set; }
    public string SendMethod { get; set; } = "Email";
    public string? VendorEmail { get; set; }
    public string? VendorContact { get; set; }
    public string? AttachmentRef { get; set; }
    public string? Subject { get; set; }
    public string? Message { get; set; }
    public string? SentBy { get; set; }
    public DateTime? DispatchDate { get; set; }
    public string? Acknowledgement { get; set; }
    public DateTime? AcknowledgementDate { get; set; }
    public string? AcknowledgementRef { get; set; }
    public string Status { get; set; } = "Draft";
    public DateTime? FollowUpDate { get; set; }
    public string? Remarks { get; set; }
}

public class SavePoDispatchDto
{
    public Guid PurchaseOrderId { get; set; }
    public string? SendMethod { get; set; }
    public string? VendorEmail { get; set; }
    public string? VendorContact { get; set; }
    public string? AttachmentRef { get; set; }
    public string? Subject { get; set; }
    public string? Message { get; set; }
    public DateTime? FollowUpDate { get; set; }
    public string? Remarks { get; set; }
}

public class PoAcknowledgeDto
{
    /// <summary>Acknowledged | Acknowledged with Changes | Rejected by Vendor | No Response</summary>
    public string Acknowledgement { get; set; } = string.Empty;
    public DateTime? AcknowledgementDate { get; set; }
    public string? AcknowledgementRef { get; set; }
    public DateTime? FollowUpDate { get; set; }
    public string? Remarks { get; set; }
}
