using ERP.Domain;

namespace ERP.Domain.Procurement;

// Vendor selection (client forms: Supplier Quotation & Sample Receipt, Sample Submission to Quality,
// Sample Quality Approval/Rejection, Vendor Evaluation & Selection Scorecard, Supplier Evaluation
// Scorecard, Approved-Sample Quotation Comparison & Vendor Selection).

/// <summary>One vendor's quotation and sample for one item, through sample QC to selection.</summary>
public class SupplierSample : BaseEntity
{
    public string SampleNumber { get; set; } = string.Empty;
    public Guid? RfqId { get; set; }
    public Guid VendorId { get; set; }
    public Guid ItemId { get; set; }
    /// <summary>Chemical | Packaging</summary>
    public string MaterialType { get; set; } = "Chemical";

    // quotation
    public string? QuoteRef { get; set; }
    public DateTime? QuoteDate { get; set; }
    public decimal QuotedUnitPrice { get; set; }
    public string Currency { get; set; } = "PKR";
    public decimal FreightCost { get; set; }
    public decimal Moq { get; set; }
    public int LeadTimeDays { get; set; }
    public string? PaymentTerms { get; set; }
    public DateTime? QuoteValidUntil { get; set; }

    // sample receipt
    public DateTime ReceivedDate { get; set; } = DateTime.UtcNow;
    public decimal SampleQty { get; set; }
    public string? Uom { get; set; }
    public string? BatchLotNumber { get; set; }
    public string? SampleCondition { get; set; }
    /// <summary>TDS / COA / SDS received with the sample.</summary>
    public bool DocumentsReceived { get; set; }

    // submission to QC
    public DateTime? SentToQcAt { get; set; }
    public string? SentBy { get; set; }
    public string? QcOwner { get; set; }
    public string? RequiredTests { get; set; }
    public string? AcceptanceCriteria { get; set; }

    // QC decision
    /// <summary>Received | SentToQc | Approved | Rejected | Conditional</summary>
    public string Status { get; set; } = "Received";
    public string? QcReportRef { get; set; }
    public DateTime? DecidedAt { get; set; }
    public string? DecidedBy { get; set; }
    public string? DeviationCapaRef { get; set; }

    // selection
    /// <summary>null | Selected | NotSelected</summary>
    public string? SelectionDecision { get; set; }
    public string? SelectionReason { get; set; }
    public string? Remarks { get; set; }

    public ICollection<SupplierSampleTest> Tests { get; set; } = new List<SupplierSampleTest>();
}

public class SupplierSampleTest : BaseEntity
{
    public Guid SampleId { get; set; }
    public string Parameter { get; set; } = string.Empty;
    public string? AcceptanceCriteria { get; set; }
    public string? Result { get; set; }
    public bool? Passed { get; set; }

    public SupplierSample Sample { get; set; } = null!;
}

/// <summary>Weighted vendor scorecard with mandatory qualification gates.</summary>
public class VendorEvaluation : BaseEntity
{
    public string EvaluationNumber { get; set; } = string.Empty;
    public Guid VendorId { get; set; }
    /// <summary>Chemical | Packaging</summary>
    public string SupplierCategory { get; set; } = "Chemical";
    public string? MaterialProduct { get; set; }
    public Guid? RfqId { get; set; }
    public DateTime EvaluationDate { get; set; } = DateTime.UtcNow;
    public string? EvaluatedBy { get; set; }

    // scores 1..5 (0 = not scored)
    public int QualityScore { get; set; }
    public int CommercialScore { get; set; }
    public int DeliveryScore { get; set; }
    public int TechnicalScore { get; set; }
    public int CapacityScore { get; set; }
    public int ComplianceScore { get; set; }
    public int ServiceScore { get; set; }
    public int RiskScore { get; set; }

    // mandatory gates: Yes only after evidence is verified
    public bool QualityGate { get; set; }
    public bool CapacityGate { get; set; }
    public bool ComplianceGate { get; set; }

    public decimal WeightedScore { get; set; }
    /// <summary>Preferred | Approved | Conditional | Not Approved</summary>
    public string Recommendation { get; set; } = "Not Approved";
    /// <summary>Draft | Submitted | Approved | Rejected</summary>
    public string Status { get; set; } = "Draft";
    public string? ApprovedBy { get; set; }
    public DateTime? ApprovedAt { get; set; }
    public string? Evidence { get; set; }
}
