using ERP.Domain;

namespace ERP.Domain.Manufacturing;

// Planning (client forms 1-3: Sales Forecast, Demand Forecast - 3 month, Monthly Production Planning - 3 months).
// Flow: sales forecast -> demand forecast -> production plan -> material requirement -> purchase requisition.
// Statuses for all three: Draft -> Submitted -> Approved, or Returned (back to editable).

/// <summary>Common approval fields of the three planning documents.</summary>
public interface IPlanDocument
{
    string Status { get; set; }
    string? ApprovedBy { get; set; }
    DateTime? ApprovedAt { get; set; }
    string? Remarks { get; set; }
    string? CreatedBy { get; set; }
    string? UpdatedBy { get; set; }
    DateTime? UpdatedAt { get; set; }
}

/// <summary>Sales team's 3-month forecast by SKU.</summary>
public class SalesForecast : BaseEntity, IPlanDocument
{
    public string ForecastNumber { get; set; } = string.Empty;
    /// <summary>First day of month 1.</summary>
    public DateTime StartMonth { get; set; }
    public string? Owner { get; set; }
    public DateTime PreparedDate { get; set; } = DateTime.UtcNow;
    public string Status { get; set; } = "Draft";
    public string? ApprovedBy { get; set; }
    public DateTime? ApprovedAt { get; set; }
    public string? Remarks { get; set; }
}

public class SalesForecastLine : BaseEntity
{
    public Guid SalesForecastId { get; set; }
    public int LineNo { get; set; }
    public Guid ItemId { get; set; }
    public string? PackSize { get; set; }
    public string? Uom { get; set; }
    public decimal Month1 { get; set; }
    public decimal Month2 { get; set; }
    public decimal Month3 { get; set; }
    public decimal GrowthPercent { get; set; }
}

/// <summary>Planner's 3-month demand forecast by SKU (from the sales forecast or from sales history).</summary>
public class DemandForecast : BaseEntity, IPlanDocument
{
    public string ForecastNumber { get; set; } = string.Empty;
    public DateTime StartMonth { get; set; }
    public Guid? SalesForecastId { get; set; }
    /// <summary>Sales Forecast | Sales History | Manual</summary>
    public string ForecastMethod { get; set; } = "Manual";
    public string? Planner { get; set; }
    /// <summary>Draft | Submitted | Approved | Returned (form's "Review Status").</summary>
    public string Status { get; set; } = "Draft";
    public string? ApprovedBy { get; set; }
    public DateTime? ApprovedAt { get; set; }
    public string? Remarks { get; set; }
}

public class DemandForecastLine : BaseEntity
{
    public Guid DemandForecastId { get; set; }
    public int LineNo { get; set; }
    public Guid ItemId { get; set; }
    public string? SubCategory { get; set; }
    public decimal BaseMonthSales { get; set; }
    public decimal GrowthPercent { get; set; }
    public decimal Month1 { get; set; }
    public decimal Month2 { get; set; }
    public decimal Month3 { get; set; }
    public string? Remarks { get; set; }
}

/// <summary>Monthly production plan for 3 months: demand + target closing stock - opening = net production.</summary>
public class ProductionPlan : BaseEntity, IPlanDocument
{
    public string PlanNumber { get; set; } = string.Empty;
    public DateTime StartMonth { get; set; }
    public Guid? DemandForecastId { get; set; }
    public string? Planner { get; set; }
    public string Status { get; set; } = "Draft";
    public string? ApprovedBy { get; set; }
    public DateTime? ApprovedAt { get; set; }
    /// <summary>Draft purchase requisition raised from the plan's material requirement.</summary>
    public Guid? PurchaseRequisitionId { get; set; }
    public string? Remarks { get; set; }
}

public class ProductionPlanLine : BaseEntity
{
    public Guid ProductionPlanId { get; set; }
    public int LineNo { get; set; }
    public Guid ItemId { get; set; }
    public string? Uom { get; set; }
    public decimal OpeningStock { get; set; }
    public decimal Month1Demand { get; set; }
    public decimal Month1TargetClosing { get; set; }
    public decimal Month1NetProduction { get; set; }
    public decimal Month2Demand { get; set; }
    public decimal Month2TargetClosing { get; set; }
    public decimal Month2NetProduction { get; set; }
    public decimal Month3Demand { get; set; }
    public decimal Month3TargetClosing { get; set; }
    public decimal Month3NetProduction { get; set; }
    public string? ProductionLine { get; set; }
}
