namespace ERP.Shared.DTOs.Manufacturing;

// Planning: sales forecast -> demand forecast -> production plan -> material requirement -> PR.

public class SalesForecastLineDto
{
    public Guid? Id { get; set; }
    public int LineNo { get; set; }
    public Guid ItemId { get; set; }
    public string? ItemCode { get; set; }
    public string? ItemName { get; set; }
    public string? PackSize { get; set; }
    public string? Uom { get; set; }
    public decimal Month1 { get; set; }
    public decimal Month2 { get; set; }
    public decimal Month3 { get; set; }
    public decimal GrowthPercent { get; set; }
    public decimal Total { get; set; }
}

public class SalesForecastDto
{
    public Guid Id { get; set; }
    public string ForecastNumber { get; set; } = string.Empty;
    public DateTime StartMonth { get; set; }
    public string? Owner { get; set; }
    public DateTime PreparedDate { get; set; }
    public string Status { get; set; } = "Draft";
    public string? ApprovedBy { get; set; }
    public DateTime? ApprovedAt { get; set; }
    public string? Notes { get; set; }
    public int LineCount { get; set; }
    public decimal TotalQty { get; set; }
    public string? CreatedBy { get; set; }
    public List<SalesForecastLineDto> Lines { get; set; } = new();
}

public class SaveSalesForecastDto
{
    public DateTime? StartMonth { get; set; }
    public string? Owner { get; set; }
    public DateTime? PreparedDate { get; set; }
    public string? Notes { get; set; }
    public List<SalesForecastLineDto>? Lines { get; set; }
}

public class DemandForecastLineDto
{
    public Guid? Id { get; set; }
    public int LineNo { get; set; }
    public Guid ItemId { get; set; }
    public string? ItemCode { get; set; }
    public string? ItemName { get; set; }
    public string? SubCategory { get; set; }
    public decimal BaseMonthSales { get; set; }
    public decimal GrowthPercent { get; set; }
    /// <summary>Leave months empty (0) to compute them from base month sales and growth.</summary>
    public decimal Month1 { get; set; }
    public decimal Month2 { get; set; }
    public decimal Month3 { get; set; }
    public string? Remarks { get; set; }
}

public class DemandForecastDto
{
    public Guid Id { get; set; }
    public string ForecastNumber { get; set; } = string.Empty;
    public DateTime StartMonth { get; set; }
    public Guid? SalesForecastId { get; set; }
    public string? SalesForecastNumber { get; set; }
    public string ForecastMethod { get; set; } = "Manual";
    public string? Planner { get; set; }
    public string Status { get; set; } = "Draft";
    public string? ApprovedBy { get; set; }
    public DateTime? ApprovedAt { get; set; }
    public string? Notes { get; set; }
    public int LineCount { get; set; }
    public decimal TotalQty { get; set; }
    public string? CreatedBy { get; set; }
    public List<DemandForecastLineDto> Lines { get; set; } = new();
}

public class SaveDemandForecastDto
{
    public DateTime? StartMonth { get; set; }
    public string? Planner { get; set; }
    public string? Notes { get; set; }
    public List<DemandForecastLineDto>? Lines { get; set; }
}

/// <summary>Build a demand forecast from an approved sales forecast, or from posted sales history.</summary>
public class GenerateDemandForecastDto
{
    /// <summary>Sales Forecast | Sales History</summary>
    public string ForecastMethod { get; set; } = "Sales Forecast";
    public Guid? SalesForecastId { get; set; }
    /// <summary>Sales History: first month to forecast (default next month).</summary>
    public DateTime? StartMonth { get; set; }
    /// <summary>Sales History: months of history averaged into base month sales (default 3).</summary>
    public int? HistoryMonths { get; set; }
    /// <summary>Growth applied to every line (Sales History) or added on top (Sales Forecast).</summary>
    public decimal? GrowthPercent { get; set; }
    public string? Planner { get; set; }
}

public class ProductionPlanLineDto
{
    public Guid? Id { get; set; }
    public int LineNo { get; set; }
    public Guid ItemId { get; set; }
    public string? ItemCode { get; set; }
    public string? ItemName { get; set; }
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
    public decimal TotalNetProduction { get; set; }
    public string? ProductionLine { get; set; }
}

public class ProductionPlanDto
{
    public Guid Id { get; set; }
    public string PlanNumber { get; set; } = string.Empty;
    public DateTime StartMonth { get; set; }
    public Guid? DemandForecastId { get; set; }
    public string? DemandForecastNumber { get; set; }
    public string? Planner { get; set; }
    public string Status { get; set; } = "Draft";
    public string? ApprovedBy { get; set; }
    public DateTime? ApprovedAt { get; set; }
    public Guid? PurchaseRequisitionId { get; set; }
    public string? Notes { get; set; }
    public int LineCount { get; set; }
    public decimal TotalNetProduction { get; set; }
    public string? CreatedBy { get; set; }
    public List<ProductionPlanLineDto> Lines { get; set; } = new();
}

public class SaveProductionPlanDto
{
    public DateTime? StartMonth { get; set; }
    public string? Planner { get; set; }
    public string? Notes { get; set; }
    public List<ProductionPlanLineDto>? Lines { get; set; }
}

public class GenerateProductionPlanDto
{
    public Guid DemandForecastId { get; set; }
    public string? Planner { get; set; }
    /// <summary>Target closing stock as months of the next month's demand (default 0 = item reorder level).</summary>
    public decimal? CoverMonths { get; set; }
}

public class PlanDecisionDto
{
    /// <summary>Approve | Return</summary>
    public string Decision { get; set; } = "Approve";
    public string? Comments { get; set; }
}

/// <summary>One raw / packaging material needed for a production plan (form 4 PR columns).</summary>
public class MaterialRequirementDto
{
    public Guid ItemId { get; set; }
    public string? ItemCode { get; set; }
    public string? ItemName { get; set; }
    public string? SubCategory { get; set; }
    public Guid? UnitOfMeasureId { get; set; }
    public string? Uom { get; set; }
    public decimal RequiredQty { get; set; }
    public decimal StockOnHand { get; set; }
    public decimal OpenPoQty { get; set; }
    public decimal NetRequirement { get; set; }
    /// <summary>First month the material is needed (1-3).</summary>
    public int NeededInMonth { get; set; }
    public DateTime RequiredByDate { get; set; }
}

public class MaterialRequirementResultDto
{
    public Guid ProductionPlanId { get; set; }
    public string PlanNumber { get; set; } = string.Empty;
    public List<MaterialRequirementDto> Materials { get; set; } = new();
    /// <summary>Finished goods with planned production but no active BOM.</summary>
    public List<string> ItemsWithoutBom { get; set; } = new();
}
