namespace ERP.Shared.DTOs.HRM;

public class PromotionRuleDto
{
    public Guid Id { get; set; }
    public Guid? CompanyId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string? FromJobTitle { get; set; }
    public string ToJobTitle { get; set; } = string.Empty;
    public string? ProposedGrade { get; set; }
    public int MinServiceMonths { get; set; }
    public decimal? MinPerformanceRating { get; set; }
    public int MinCompletedTrainings { get; set; }
    public decimal SalaryIncreasePercent { get; set; }
    public bool IsActive { get; set; }
}

public class SavePromotionRuleDto
{
    public Guid? CompanyId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string? FromJobTitle { get; set; }
    public string ToJobTitle { get; set; } = string.Empty;
    public string? ProposedGrade { get; set; }
    public int MinServiceMonths { get; set; }
    public decimal? MinPerformanceRating { get; set; }
    public int MinCompletedTrainings { get; set; }
    public decimal SalaryIncreasePercent { get; set; }
    public bool IsActive { get; set; } = true;
}

public class PromotionRecommendationDto
{
    public Guid Id { get; set; }
    public Guid EmployeeId { get; set; }
    public string EmployeeName { get; set; } = string.Empty;
    public string? EmployeeCode { get; set; }
    public Guid PromotionRuleId { get; set; }
    public string RuleName { get; set; } = string.Empty;
    public string? CurrentJobTitle { get; set; }
    public string ProposedJobTitle { get; set; } = string.Empty;
    public string? ProposedGrade { get; set; }
    public decimal? CurrentSalary { get; set; }
    public decimal? ProposedSalary { get; set; }
    public int ServiceMonths { get; set; }
    public decimal? LatestRating { get; set; }
    public int CompletedTrainings { get; set; }
    public string Rationale { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public DateTime? EffectiveDate { get; set; }
    public string? DecidedBy { get; set; }
    public DateTime? DecidedAt { get; set; }
    public string? DecisionNotes { get; set; }
    public DateTime CreatedAt { get; set; }
}

public class EligibilityScanResultDto
{
    public int EmployeesEvaluated { get; set; }
    public int RulesEvaluated { get; set; }
    public int RecommendationsCreated { get; set; }
    public int AlreadyPending { get; set; }
}

public class PromotionDecisionDto
{
    public string? Notes { get; set; }
    public DateTime? EffectiveDate { get; set; }
}

public class IncentiveSchemeDto
{
    public Guid Id { get; set; }
    public Guid? CompanyId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string SchemeType { get; set; } = string.Empty;
    public string CalculationMethod { get; set; } = string.Empty;
    public decimal TargetValue { get; set; }
    public decimal Rate { get; set; }
    public decimal FixedAmount { get; set; }
    public decimal? CapAmount { get; set; }
    public bool AllowOverAchievement { get; set; }
    public bool AutoApprove { get; set; }
    public decimal? AutoApproveLimit { get; set; }
    public DateTime? ValidFrom { get; set; }
    public DateTime? ValidTo { get; set; }
    public bool IsActive { get; set; }
}

public class SaveIncentiveSchemeDto
{
    public Guid? CompanyId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string SchemeType { get; set; } = "Performance";
    public string CalculationMethod { get; set; } = "FixedOnTarget";
    public decimal TargetValue { get; set; }
    public decimal Rate { get; set; }
    public decimal FixedAmount { get; set; }
    public decimal? CapAmount { get; set; }
    public bool AllowOverAchievement { get; set; }
    public bool AutoApprove { get; set; }
    public decimal? AutoApproveLimit { get; set; }
    public DateTime? ValidFrom { get; set; }
    public DateTime? ValidTo { get; set; }
    public bool IsActive { get; set; } = true;
}

public class CalculateIncentiveDto
{
    public Guid IncentiveSchemeId { get; set; }
    public Guid EmployeeId { get; set; }
    public DateTime PeriodStart { get; set; }
    public DateTime PeriodEnd { get; set; }
    /// <summary>Overrides the scheme's target for this employee/period when set.</summary>
    public decimal? TargetValue { get; set; }
    public decimal AchievedValue { get; set; }
    public string? Notes { get; set; }
}

public class IncentiveStatementDto
{
    public Guid Id { get; set; }
    public Guid IncentiveSchemeId { get; set; }
    public string SchemeName { get; set; } = string.Empty;
    public Guid EmployeeId { get; set; }
    public string EmployeeName { get; set; } = string.Empty;
    public DateTime PeriodStart { get; set; }
    public DateTime PeriodEnd { get; set; }
    public decimal TargetValue { get; set; }
    public decimal AchievedValue { get; set; }
    public decimal AchievementPercent { get; set; }
    public decimal Amount { get; set; }
    public string Status { get; set; } = string.Empty;
    public bool AutoApproved { get; set; }
    public string? Notes { get; set; }
    public string? DecidedBy { get; set; }
    public DateTime? DecidedAt { get; set; }
    public Guid? PayrollId { get; set; }
    public DateTime? PaidAt { get; set; }
}

public class IncentiveDecisionDto
{
    public string? Notes { get; set; }
}
