namespace ERP.Shared.DTOs.Procurement;

// ---------- supplier quotation & sample ----------

public class SupplierSampleTestDto
{
    public Guid Id { get; set; }
    public string Parameter { get; set; } = string.Empty;
    public string? AcceptanceCriteria { get; set; }
    public string? Result { get; set; }
    public bool? Passed { get; set; }
    /// <summary>Pass | Fail | blank.</summary>
    public string? Outcome { get; set; }
}

public class SupplierSampleDto
{
    public Guid Id { get; set; }
    public string SampleNumber { get; set; } = string.Empty;
    public Guid? RfqId { get; set; }
    public string? RfqNumber { get; set; }
    public Guid VendorId { get; set; }
    public string? VendorName { get; set; }
    public Guid ItemId { get; set; }
    public string? ItemCode { get; set; }
    public string? ItemName { get; set; }
    public string MaterialType { get; set; } = "Chemical";
    public string? QuoteRef { get; set; }
    public DateTime? QuoteDate { get; set; }
    public decimal QuotedUnitPrice { get; set; }
    public string Currency { get; set; } = "PKR";
    public decimal FreightCost { get; set; }
    public decimal Moq { get; set; }
    public int LeadTimeDays { get; set; }
    public string? PaymentTerms { get; set; }
    public DateTime? QuoteValidUntil { get; set; }
    public DateTime ReceivedDate { get; set; }
    public decimal SampleQty { get; set; }
    public string? Uom { get; set; }
    public string? BatchLotNumber { get; set; }
    public string? SampleCondition { get; set; }
    public bool DocumentsReceived { get; set; }
    public DateTime? SentToQcAt { get; set; }
    public string? SentBy { get; set; }
    public string? QcOwner { get; set; }
    public string? RequiredTests { get; set; }
    public string? AcceptanceCriteria { get; set; }
    public string Status { get; set; } = "Received";
    public string? QcReportRef { get; set; }
    public DateTime? DecidedAt { get; set; }
    public string? DecidedBy { get; set; }
    public string? DeviationCapaRef { get; set; }
    public string? SelectionDecision { get; set; }
    public string? SelectionReason { get; set; }
    public string? Remarks { get; set; }
    public List<SupplierSampleTestDto> Tests { get; set; } = new();
}

public class SaveSupplierSampleTestDto
{
    public string Parameter { get; set; } = string.Empty;
    public string? AcceptanceCriteria { get; set; }
    public string? Result { get; set; }
    /// <summary>Pass | Fail | blank.</summary>
    public string? Outcome { get; set; }
}

public class SaveSupplierSampleDto
{
    public Guid? RfqId { get; set; }
    public Guid VendorId { get; set; }
    public Guid ItemId { get; set; }
    public string? MaterialType { get; set; }
    public string? QuoteRef { get; set; }
    public DateTime? QuoteDate { get; set; }
    public decimal QuotedUnitPrice { get; set; }
    public string? Currency { get; set; }
    public decimal FreightCost { get; set; }
    public decimal Moq { get; set; }
    public int LeadTimeDays { get; set; }
    public string? PaymentTerms { get; set; }
    public DateTime? QuoteValidUntil { get; set; }
    public DateTime? ReceivedDate { get; set; }
    public decimal SampleQty { get; set; }
    public string? Uom { get; set; }
    public string? BatchLotNumber { get; set; }
    public string? SampleCondition { get; set; }
    public bool DocumentsReceived { get; set; }
    public string? QcReportRef { get; set; }
    public string? DeviationCapaRef { get; set; }
    public string? Remarks { get; set; }
    /// <summary>Sample tests and results (editable until the QC decision).</summary>
    public List<SaveSupplierSampleTestDto>? Tests { get; set; }
}

public class SendSampleToQcDto
{
    public string? QcOwner { get; set; }
    public string? RequiredTests { get; set; }
    public string? AcceptanceCriteria { get; set; }
}

public class SampleDecisionDto
{
    /// <summary>Approved | Rejected | Conditional</summary>
    public string Decision { get; set; } = string.Empty;
    public string? QcReportRef { get; set; }
    public string? DeviationCapaRef { get; set; }
    public string? Remarks { get; set; }
}

public class SelectVendorDto
{
    public string? Reason { get; set; }
}

// ---------- vendor evaluation ----------

public class VendorEvaluationDto
{
    public Guid Id { get; set; }
    public string EvaluationNumber { get; set; } = string.Empty;
    public Guid VendorId { get; set; }
    public string? VendorName { get; set; }
    public string SupplierCategory { get; set; } = "Chemical";
    public string? MaterialProduct { get; set; }
    public Guid? RfqId { get; set; }
    public DateTime EvaluationDate { get; set; }
    public string? EvaluatedBy { get; set; }
    public int QualityScore { get; set; }
    public int CommercialScore { get; set; }
    public int DeliveryScore { get; set; }
    public int TechnicalScore { get; set; }
    public int CapacityScore { get; set; }
    public int ComplianceScore { get; set; }
    public int ServiceScore { get; set; }
    public int RiskScore { get; set; }
    public bool QualityGate { get; set; }
    public bool CapacityGate { get; set; }
    public bool ComplianceGate { get; set; }
    public bool MandatoryGatesPass { get; set; }
    public decimal WeightedScore { get; set; }
    public string Recommendation { get; set; } = "Not Approved";
    public string Status { get; set; } = "Draft";
    public string? ApprovedBy { get; set; }
    public DateTime? ApprovedAt { get; set; }
    public string? Evidence { get; set; }
}

public class SaveVendorEvaluationDto
{
    public Guid VendorId { get; set; }
    public string? SupplierCategory { get; set; }
    public string? MaterialProduct { get; set; }
    public Guid? RfqId { get; set; }
    public DateTime? EvaluationDate { get; set; }
    public string? EvaluatedBy { get; set; }
    public int QualityScore { get; set; }
    public int CommercialScore { get; set; }
    public int DeliveryScore { get; set; }
    public int TechnicalScore { get; set; }
    public int CapacityScore { get; set; }
    public int ComplianceScore { get; set; }
    public int ServiceScore { get; set; }
    public int RiskScore { get; set; }
    public bool QualityGate { get; set; }
    public bool CapacityGate { get; set; }
    public bool ComplianceGate { get; set; }
    public string? Evidence { get; set; }
}

// ---------- bid comparison ----------

public class BidComparisonRowDto
{
    /// <summary>The supplier sample / quotation row.</summary>
    public Guid Id { get; set; }
    public string SampleNumber { get; set; } = string.Empty;
    public Guid? RfqId { get; set; }
    public string? RfqNumber { get; set; }
    public Guid ItemId { get; set; }
    public string? ItemCode { get; set; }
    public string? ItemName { get; set; }
    public Guid VendorId { get; set; }
    public string? VendorName { get; set; }
    public string SampleQcDecision { get; set; } = string.Empty;
    public string? QuoteRef { get; set; }
    public decimal UnitPrice { get; set; }
    public string Currency { get; set; } = string.Empty;
    public decimal FreightCost { get; set; }
    public decimal Quantity { get; set; }
    public decimal TotalEvaluatedCost { get; set; }
    public decimal Moq { get; set; }
    public int LeadTimeDays { get; set; }
    public string? PaymentTerms { get; set; }
    public DateTime? QuoteValidUntil { get; set; }
    public decimal? WeightedVendorScore { get; set; }
    public bool MandatoryGatesPass { get; set; }
    /// <summary>GREEN when the sample and vendor are approved, gates pass and the quote is still valid; else HOLD.</summary>
    public string GreenLight { get; set; } = "HOLD";
    public string? HoldReason { get; set; }
    /// <summary>1 = lowest evaluated cost among green-lit bids for the same RFQ and item.</summary>
    public int? Rank { get; set; }
    public string? SelectionDecision { get; set; }
    public string? SelectionReason { get; set; }
}
