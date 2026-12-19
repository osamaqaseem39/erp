namespace ERP.Shared.DTOs.Procurement;

// ---------- Inward gate pass / supply arrival ----------

public class InwardGatePassLineDto
{
    public Guid Id { get; set; }
    public Guid ItemId { get; set; }
    public string? ItemCode { get; set; }
    public string? ItemName { get; set; }
    public string? MaterialDescription { get; set; }
    public string MaterialCategory { get; set; } = "Chemical";
    public string? Packages { get; set; }
    public decimal DeclaredQty { get; set; }
    public string? Uom { get; set; }
    public decimal PoQty { get; set; }
    public decimal DeliveredQty { get; set; }
    public decimal ShortQty { get; set; }
    public decimal ExcessQty { get; set; }
    public string? InitialCondition { get; set; }
}

public class InwardGatePassDto
{
    public Guid Id { get; set; }
    public string GatePassNumber { get; set; } = string.Empty;
    public Guid? PurchaseOrderId { get; set; }
    public string? PurchaseOrderNumber { get; set; }
    public Guid? VendorId { get; set; }
    public string? VendorName { get; set; }
    public string VehicleNumber { get; set; } = string.Empty;
    public string DriverName { get; set; } = string.Empty;
    public string? DriverContact { get; set; }
    public string? DeliveryChallanNumber { get; set; }
    public string? PackingListRef { get; set; }
    public string? SealContainerNumber { get; set; }
    public DateTime GateInAt { get; set; }
    public string? SecurityOfficer { get; set; }
    public string? DocumentsChecked { get; set; }
    public string GateEntryDecision { get; set; } = "Allowed";
    public DateTime? ArrivedAt { get; set; }
    public string? ReceivingOfficer { get; set; }
    public string Status { get; set; } = "GateIn";
    public string? Remarks { get; set; }
    public List<InwardGatePassLineDto> Lines { get; set; } = new();
}

public class SaveInwardGatePassLineDto
{
    public Guid ItemId { get; set; }
    public string? MaterialDescription { get; set; }
    public string? MaterialCategory { get; set; }
    public string? Packages { get; set; }
    public decimal DeclaredQty { get; set; }
    public string? Uom { get; set; }
}

public class SaveInwardGatePassDto
{
    public Guid PurchaseOrderId { get; set; }
    public string VehicleNumber { get; set; } = string.Empty;
    public string DriverName { get; set; } = string.Empty;
    public string? DriverContact { get; set; }
    public string? DeliveryChallanNumber { get; set; }
    public string? PackingListRef { get; set; }
    public string? SealContainerNumber { get; set; }
    public DateTime? GateInAt { get; set; }
    public string? SecurityOfficer { get; set; }
    public string? DocumentsChecked { get; set; }
    /// <summary>Allowed | Refused. Refused closes the pass at the gate.</summary>
    public string? GateEntryDecision { get; set; }
    public string? Remarks { get; set; }
    /// <summary>Leave empty to take the PO's open lines.</summary>
    public List<SaveInwardGatePassLineDto>? Lines { get; set; }
}

public class ArrivalLineDto
{
    /// <summary>Gate pass line; or leave empty and give ItemId.</summary>
    public Guid? LineId { get; set; }
    public Guid? ItemId { get; set; }
    public decimal DeliveredQty { get; set; }
    public string? InitialCondition { get; set; }
}

public class RecordArrivalDto
{
    public DateTime? ArrivedAt { get; set; }
    public string? ReceivingOfficer { get; set; }
    public List<ArrivalLineDto> Lines { get; set; } = new();
}

public class QuarantineLineInputDto
{
    /// <summary>Gate pass line; or leave empty and give ItemId.</summary>
    public Guid? LineId { get; set; }
    public Guid? ItemId { get; set; }
    public string? BatchLotNumber { get; set; }
    public DateTime? ExpiryRetestDate { get; set; }
    public string? LabelTagNumber { get; set; }
}

public class SendToQuarantineDto
{
    public string? QuarantineLocation { get; set; }
    public string? Storekeeper { get; set; }
    public List<QuarantineLineInputDto>? Lines { get; set; }
}

// ---------- Quarantine ----------

public class QuarantineReceiptDto
{
    public Guid Id { get; set; }
    public string QuarantineNumber { get; set; } = string.Empty;
    public Guid GatePassId { get; set; }
    public string? GatePassNumber { get; set; }
    public Guid? PurchaseOrderId { get; set; }
    public string? PurchaseOrderNumber { get; set; }
    public Guid? VendorId { get; set; }
    public string? VendorName { get; set; }
    public Guid ItemId { get; set; }
    public string? ItemCode { get; set; }
    public string? ItemName { get; set; }
    public string MaterialCategory { get; set; } = "Chemical";
    public decimal ReceivedQty { get; set; }
    public string? Uom { get; set; }
    public string? QuarantineLocation { get; set; }
    public DateTime QuarantineDate { get; set; }
    public string? LabelTagNumber { get; set; }
    public string? BatchLotNumber { get; set; }
    public DateTime? ExpiryRetestDate { get; set; }
    public string? Storekeeper { get; set; }
    public string Status { get; set; } = "Quarantined";
    public decimal ApprovedQty { get; set; }
    public decimal RejectedQty { get; set; }
    public Guid? InspectionId { get; set; }
    public Guid? DestinationWarehouseId { get; set; }
    public Guid? DestinationLocationId { get; set; }
    public DateTime? ReleasedAt { get; set; }
    public string? ReleasedBy { get; set; }
    public Guid? GoodsReceiptNoteId { get; set; }
    public string? GrnNumber { get; set; }
    public string? Remarks { get; set; }
}

public class ReleaseQuarantineDto
{
    public Guid WarehouseId { get; set; }
    public Guid? WarehouseLocationId { get; set; }
    /// <summary>Quarantine storekeeper handing the material over (warehouse transfer "Issued by").</summary>
    public string? IssuedBy { get; set; }
    public string? Remarks { get; set; }
}

// ---------- QC parameters ----------

public class QcParameterDto
{
    public Guid Id { get; set; }
    public string MaterialType { get; set; } = "Packaging";
    public string MaterialCategory { get; set; } = string.Empty;
    public string InspectionArea { get; set; } = string.Empty;
    public string WhatToCheck { get; set; } = string.Empty;
    public string? SuggestedTest { get; set; }
    public string? AcceptanceCriteria { get; set; }
    public string? SamplingFrequency { get; set; }
    public string Criticality { get; set; } = "Major";
    public int SortOrder { get; set; }
    public bool IsActive { get; set; } = true;
}

public class SaveQcParameterDto
{
    public string MaterialType { get; set; } = "Packaging";
    public string MaterialCategory { get; set; } = string.Empty;
    public string InspectionArea { get; set; } = string.Empty;
    public string WhatToCheck { get; set; } = string.Empty;
    public string? SuggestedTest { get; set; }
    public string? AcceptanceCriteria { get; set; }
    public string? SamplingFrequency { get; set; }
    public string? Criticality { get; set; }
    public int? SortOrder { get; set; }
    public bool? IsActive { get; set; }
}

// ---------- Incoming inspection ----------

public class IncomingInspectionLineDto
{
    public Guid Id { get; set; }
    public Guid? QcParameterId { get; set; }
    public string Parameter { get; set; } = string.Empty;
    public string? SpecLimit { get; set; }
    public string? Result { get; set; }
    public string? Uom { get; set; }
    public string Criticality { get; set; } = "Major";
    public bool? Passed { get; set; }
    /// <summary>Pass | Fail | blank (not tested yet).</summary>
    public string? Outcome { get; set; }
    public string? Remarks { get; set; }
}

public class IncomingInspectionDto
{
    public Guid Id { get; set; }
    public string InspectionNumber { get; set; } = string.Empty;
    public Guid QuarantineReceiptId { get; set; }
    public string? QuarantineNumber { get; set; }
    public string? ItemCode { get; set; }
    public string? ItemName { get; set; }
    public string? VendorName { get; set; }
    public string? PurchaseOrderNumber { get; set; }
    public decimal ReceivedQty { get; set; }
    public string MaterialType { get; set; } = "Chemical";
    public string? SampleId { get; set; }
    public DateTime? SampleDate { get; set; }
    public string? SupplierBatchNumber { get; set; }
    public bool DocumentsVerified { get; set; }
    public string? ArtworkSpecRef { get; set; }
    public string Decision { get; set; } = "Pending";
    public string? QcOfficer { get; set; }
    public DateTime? InspectionDate { get; set; }
    public string? QcReportRef { get; set; }
    public decimal ReleasedQty { get; set; }
    public decimal RejectedQty { get; set; }
    public string? Remarks { get; set; }
    public List<IncomingInspectionLineDto> Lines { get; set; } = new();
}

public class CreateIncomingInspectionDto
{
    public Guid QuarantineReceiptId { get; set; }
    public string? SampleId { get; set; }
    public DateTime? SampleDate { get; set; }
    public string? QcOfficer { get; set; }
}

public class SaveIncomingInspectionLineDto
{
    public Guid? Id { get; set; }
    public Guid? QcParameterId { get; set; }
    public string Parameter { get; set; } = string.Empty;
    public string? SpecLimit { get; set; }
    public string? Result { get; set; }
    public string? Uom { get; set; }
    public string? Criticality { get; set; }
    public bool? Passed { get; set; }
    /// <summary>Pass | Fail | blank (not tested yet). Wins over Passed when given.</summary>
    public string? Outcome { get; set; }
    public string? Remarks { get; set; }
}

public class UpdateIncomingInspectionDto
{
    public string? SampleId { get; set; }
    public DateTime? SampleDate { get; set; }
    public string? SupplierBatchNumber { get; set; }
    public bool? DocumentsVerified { get; set; }
    public string? ArtworkSpecRef { get; set; }
    public string? QcOfficer { get; set; }
    public DateTime? InspectionDate { get; set; }
    public string? QcReportRef { get; set; }
    public string? Remarks { get; set; }
    /// <summary>When given, replaces the result lines.</summary>
    public List<SaveIncomingInspectionLineDto>? Lines { get; set; }
}

public class InspectionDecisionDto
{
    /// <summary>Approved | Rejected | Conditional</summary>
    public string Decision { get; set; } = string.Empty;
    /// <summary>Approved: quantity released; the rest of the lot is rejected.</summary>
    public decimal? ReleasedQty { get; set; }
    public string? Remarks { get; set; }
}

// ---------- QA release & warehouse putaway (form 28) ----------

public class WarehousePutawayDto
{
    public Guid Id { get; set; }
    public string TransferNumber { get; set; } = string.Empty;
    public Guid QuarantineReceiptId { get; set; }
    public string? QuarantineNumber { get; set; }
    public Guid? PurchaseOrderId { get; set; }
    public string? PurchaseOrderNumber { get; set; }
    public Guid ItemId { get; set; }
    public string? ItemCode { get; set; }
    public string? MaterialDescription { get; set; }
    public string MaterialCategory { get; set; } = "Other";
    public Guid? InspectionId { get; set; }
    public string? QcDecisionRef { get; set; }
    public string? BatchLotNumber { get; set; }
    public decimal ApprovedQty { get; set; }
    public decimal RejectedQty { get; set; }
    public string? Uom { get; set; }
    public Guid DestinationWarehouseId { get; set; }
    public string? DestinationWarehouseName { get; set; }
    public Guid? DestinationLocationId { get; set; }
    public string? BinLocation { get; set; }
    public DateTime? TransferDate { get; set; }
    public string? IssuedBy { get; set; }
    public string? ReceivedBy { get; set; }
    public string PutawayStatus { get; set; } = "Pending";
    public Guid? GoodsReceiptNoteId { get; set; }
    public string? GrnNumber { get; set; }
    public string? GrnStatus { get; set; }
    /// <summary>The posted GRN that put the quantity into the stock ledger; empty until it posts.</summary>
    public string? StockLedgerRef { get; set; }
    public string? Notes { get; set; }
    public DateTime CreatedAt { get; set; }
}

/// <summary>Open a transfer for a released lot that has none (lots released before this form existed).</summary>
public class CreateWarehousePutawayDto
{
    public Guid QuarantineReceiptId { get; set; }
    public string? IssuedBy { get; set; }
    public string? Notes { get; set; }
}

public class ConfirmPutawayDto
{
    /// <summary>Warehouse person receiving the material.</summary>
    public string? ReceivedBy { get; set; }
    /// <summary>Bin / rack actually used (defaults to the one chosen at release).</summary>
    public Guid? WarehouseLocationId { get; set; }
    public DateTime? TransferDate { get; set; }
    public string? Notes { get; set; }
}

