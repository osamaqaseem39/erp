using ERP.Domain;

namespace ERP.Domain.Procurement;

// Receiving & incoming QC (client forms: Inward Gate Pass, Supply Arrival against PO,
// Quarantine Store Receipt, Packaging/Chemical QC Parameters, Chemical/Packaging Incoming
// Inspection, QA Release & Warehouse Putaway). Flow:
// gate pass (gate in) -> arrival recorded -> quarantine receipts -> inspection -> release -> draft GRN.

/// <summary>Inward gate pass; also carries the supply-arrival record against the PO.</summary>
public class InwardGatePass : BaseEntity
{
    public string GatePassNumber { get; set; } = string.Empty;
    public Guid? PurchaseOrderId { get; set; }
    public Guid? VendorId { get; set; }
    public string VehicleNumber { get; set; } = string.Empty;
    public string DriverName { get; set; } = string.Empty;
    public string? DriverContact { get; set; }
    public string? DeliveryChallanNumber { get; set; }
    public string? PackingListRef { get; set; }
    public string? SealContainerNumber { get; set; }
    public DateTime GateInAt { get; set; } = DateTime.UtcNow;
    public string? SecurityOfficer { get; set; }
    public string? DocumentsChecked { get; set; }
    /// <summary>Allowed | Refused</summary>
    public string GateEntryDecision { get; set; } = "Allowed";
    public DateTime? ArrivedAt { get; set; }
    public string? ReceivingOfficer { get; set; }
    /// <summary>GateIn | Arrived | Quarantined | Refused | Cancelled</summary>
    public string Status { get; set; } = "GateIn";
    public string? Remarks { get; set; }

    public ICollection<InwardGatePassLine> Lines { get; set; } = new List<InwardGatePassLine>();
}

public class InwardGatePassLine : BaseEntity
{
    public Guid GatePassId { get; set; }
    public Guid ItemId { get; set; }
    public string? MaterialDescription { get; set; }
    /// <summary>Chemical | Packaging | Other</summary>
    public string MaterialCategory { get; set; } = "Chemical";
    public string? Packages { get; set; }
    public decimal DeclaredQty { get; set; }
    public string? Uom { get; set; }
    public decimal PoQty { get; set; }
    public decimal DeliveredQty { get; set; }
    public decimal ShortQty { get; set; }
    public decimal ExcessQty { get; set; }
    public string? InitialCondition { get; set; }

    public InwardGatePass GatePass { get; set; } = null!;
}

/// <summary>One quarantined lot of one item, held until QA/QC disposition.</summary>
public class QuarantineReceipt : BaseEntity
{
    public string QuarantineNumber { get; set; } = string.Empty;
    public Guid GatePassId { get; set; }
    public Guid? GatePassLineId { get; set; }
    public Guid? PurchaseOrderId { get; set; }
    public Guid? VendorId { get; set; }
    public Guid ItemId { get; set; }
    public string MaterialCategory { get; set; } = "Chemical";
    public decimal ReceivedQty { get; set; }
    public string? Uom { get; set; }
    public string? QuarantineLocation { get; set; }
    public DateTime QuarantineDate { get; set; } = DateTime.UtcNow;
    public string? LabelTagNumber { get; set; }
    public string? BatchLotNumber { get; set; }
    public DateTime? ExpiryRetestDate { get; set; }
    public string? Storekeeper { get; set; }
    /// <summary>Quarantined | UnderInspection | Approved | Rejected | Released</summary>
    public string Status { get; set; } = "Quarantined";
    public decimal ApprovedQty { get; set; }
    public decimal RejectedQty { get; set; }
    public Guid? InspectionId { get; set; }
    // QA release & warehouse putaway
    public Guid? DestinationWarehouseId { get; set; }
    public Guid? DestinationLocationId { get; set; }
    public DateTime? ReleasedAt { get; set; }
    public string? ReleasedBy { get; set; }
    public Guid? GoodsReceiptNoteId { get; set; }
    public string? Remarks { get; set; }
}

/// <summary>QC parameter library (Packaging Quality Parameters / Chemical QC Parameters sheets).</summary>
public class QcParameter : BaseEntity
{
    /// <summary>Chemical | Packaging</summary>
    public string MaterialType { get; set; } = "Packaging";
    public string MaterialCategory { get; set; } = string.Empty;
    public string InspectionArea { get; set; } = string.Empty;
    public string WhatToCheck { get; set; } = string.Empty;
    public string? SuggestedTest { get; set; }
    public string? AcceptanceCriteria { get; set; }
    public string? SamplingFrequency { get; set; }
    /// <summary>Critical | Major | Minor</summary>
    public string Criticality { get; set; } = "Major";
    public int SortOrder { get; set; }
}

/// <summary>Chemical or packaging sample &amp; incoming quality inspection of one quarantine receipt.</summary>
public class IncomingInspection : BaseEntity
{
    public string InspectionNumber { get; set; } = string.Empty;
    public Guid QuarantineReceiptId { get; set; }
    public string MaterialType { get; set; } = "Chemical";
    public string? SampleId { get; set; }
    public DateTime? SampleDate { get; set; }
    public string? SupplierBatchNumber { get; set; }
    /// <summary>Chemical: COA/SDS/TDS verified.</summary>
    public bool DocumentsVerified { get; set; }
    /// <summary>Packaging: approved artwork / specification reference.</summary>
    public string? ArtworkSpecRef { get; set; }
    /// <summary>Pending | Approved | Rejected | Conditional</summary>
    public string Decision { get; set; } = "Pending";
    public string? QcOfficer { get; set; }
    public DateTime? InspectionDate { get; set; }
    public string? QcReportRef { get; set; }
    public decimal ReleasedQty { get; set; }
    public decimal RejectedQty { get; set; }
    public string? Remarks { get; set; }

    public ICollection<IncomingInspectionLine> Lines { get; set; } = new List<IncomingInspectionLine>();
}

public class IncomingInspectionLine : BaseEntity
{
    public Guid InspectionId { get; set; }
    public Guid? QcParameterId { get; set; }
    public string Parameter { get; set; } = string.Empty;
    public string? SpecLimit { get; set; }
    public string? Result { get; set; }
    public string? Uom { get; set; }
    public string Criticality { get; set; } = "Major";
    /// <summary>null = not yet tested.</summary>
    public bool? Passed { get; set; }
    public string? Remarks { get; set; }

    public IncomingInspection Inspection { get; set; } = null!;
}

/// <summary>
/// QA release & warehouse putaway (client form 28): moves the QC-approved quantity of a released quarantine
/// lot from quarantine to its warehouse bin. Opened by the QA release; confirmed by the warehouse.
/// </summary>
public class WarehousePutaway : BaseEntity
{
    public string TransferNumber { get; set; } = string.Empty;
    public Guid QuarantineReceiptId { get; set; }
    public Guid? PurchaseOrderId { get; set; }
    public Guid ItemId { get; set; }
    public string MaterialCategory { get; set; } = "Other";
    /// <summary>QA/QC decision ref: the incoming inspection.</summary>
    public Guid? InspectionId { get; set; }
    public decimal ApprovedQty { get; set; }
    public decimal RejectedQty { get; set; }
    public Guid DestinationWarehouseId { get; set; }
    public Guid? DestinationLocationId { get; set; }
    public DateTime? TransferDate { get; set; }
    public string? IssuedBy { get; set; }
    public Guid? IssuedByUserId { get; set; }
    public string? ReceivedBy { get; set; }
    public Guid? ReceivedByUserId { get; set; }
    /// <summary>Pending | Put Away</summary>
    public string PutawayStatus { get; set; } = "Pending";
    public Guid? GoodsReceiptNoteId { get; set; }
    public string? Remarks { get; set; }
}
