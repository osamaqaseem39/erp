using ERP.Shared.DTOs;

namespace ERP.Shared.DTOs.CRM;

public class CampaignDto : BaseDto
{
    public Guid? CompanyId { get; set; }
    public string? CampaignName { get; set; }
    public string? CampaignType { get; set; }
    public string? Status { get; set; } = "Draft";
    public DateTime? StartDate { get; set; }
    public DateTime? EndDate { get; set; }
    public decimal? Budget { get; set; }
    public decimal? ActualCost { get; set; }
    public int? ExpectedResponse { get; set; }
    public int? ActualResponse { get; set; }
    public string? Description { get; set; }
    public string? Currency { get; set; }
    public string? TargetAudience { get; set; }
    public string? Goals { get; set; }
    public Guid? OwnerUserId { get; set; }
    public DateTime? LaunchDate { get; set; }
    public DateTime? PausedDate { get; set; }
    public DateTime? CompletedDate { get; set; }
    /// <summary>Actual spend ÷ actual responses.</summary>
    public decimal? CostPerResponse { get; set; }
    /// <summary>Actual spend as a percentage of budget.</summary>
    public decimal? BudgetUsedPercent { get; set; }
    /// <summary>Actual responses as a percentage of expected responses.</summary>
    public decimal? ResponseRatePercent { get; set; }
    /// <summary>Leads and opportunities tagged with this campaign.</summary>
    public int LeadCount { get; set; }
    public int ConvertedLeadCount { get; set; }
    public int OpportunityCount { get; set; }
    public int WonCount { get; set; }
    /// <summary>Value of open opportunities from this campaign.</summary>
    public decimal PipelineValue { get; set; }
    /// <summary>Value of won opportunities from this campaign.</summary>
    public decimal WonRevenue { get; set; }
    /// <summary>(Won revenue − actual spend) ÷ actual spend × 100.</summary>
    public decimal? RoiPercent { get; set; }
    public new bool? IsActive { get; set; } = true;
}

public class CreateCampaignDto : CreateDto
{
    public Guid? CompanyId { get; set; }
    public string? CampaignName { get; set; }
    public string? CampaignType { get; set; }
    public string? Status { get; set; } = "Draft";
    public DateTime? StartDate { get; set; }
    public DateTime? EndDate { get; set; }
    public decimal? Budget { get; set; }
    public decimal? ActualCost { get; set; }
    public int? ExpectedResponse { get; set; }
    public int? ActualResponse { get; set; }
    public string? Description { get; set; }
    public string? Currency { get; set; }
    public string? TargetAudience { get; set; }
    public string? Goals { get; set; }
    public Guid? OwnerUserId { get; set; }
}

public class UpdateCampaignDto : UpdateDto
{
    public Guid? CompanyId { get; set; }
    public string? CampaignName { get; set; }
    public string? CampaignType { get; set; }
    public string? Status { get; set; } = "Draft";
    public DateTime? StartDate { get; set; }
    public DateTime? EndDate { get; set; }
    public decimal? Budget { get; set; }
    public decimal? ActualCost { get; set; }
    public int? ExpectedResponse { get; set; }
    public int? ActualResponse { get; set; }
    public string? Description { get; set; }
    public string? Currency { get; set; }
    public string? TargetAudience { get; set; }
    public string? Goals { get; set; }
    public Guid? OwnerUserId { get; set; }
}