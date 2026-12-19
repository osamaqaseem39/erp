using ERP.Domain;

namespace ERP.Domain.HRM;

/// <summary>
/// Configurable promotion eligibility rule (Questech HRMS MoM §7). The eligibility scan evaluates every
/// active employee against active rules and raises <see cref="PromotionRecommendation"/>s; applying one
/// always needs an approval decision (sensitive action — MoM §6 "AI action levels").
/// </summary>
public class PromotionRule : BaseEntity
{
    public Guid? CompanyId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    /// <summary>Only employees currently holding this job title qualify; null = any title.</summary>
    public string? FromJobTitle { get; set; }
    public string ToJobTitle { get; set; } = string.Empty;
    public string? ProposedGrade { get; set; }
    public int MinServiceMonths { get; set; }
    /// <summary>Minimum overall rating on the latest approved/completed performance review; null = not checked.</summary>
    public decimal? MinPerformanceRating { get; set; }
    public int MinCompletedTrainings { get; set; }
    public decimal SalaryIncreasePercent { get; set; }
}

public class PromotionRecommendation : BaseEntity
{
    public Guid? CompanyId { get; set; }
    public Guid EmployeeId { get; set; }
    public Guid PromotionRuleId { get; set; }
    public string? CurrentJobTitle { get; set; }
    public string ProposedJobTitle { get; set; } = string.Empty;
    public string? ProposedGrade { get; set; }
    public decimal? CurrentSalary { get; set; }
    public decimal? ProposedSalary { get; set; }
    public int ServiceMonths { get; set; }
    public decimal? LatestRating { get; set; }
    public int CompletedTrainings { get; set; }
    public string Rationale { get; set; } = string.Empty;
    public string Status { get; set; } = "Proposed"; // Proposed, Applied, Rejected
    public DateTime? EffectiveDate { get; set; }
    public string? DecidedBy { get; set; }
    public DateTime? DecidedAt { get; set; }
    public string? DecisionNotes { get; set; }

    public Employee Employee { get; set; } = null!;
    public PromotionRule PromotionRule { get; set; } = null!;
}

/// <summary>Incentive scheme: commissions, productivity, attendance, performance rewards, special awards.</summary>
public class IncentiveScheme : BaseEntity
{
    public Guid? CompanyId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string SchemeType { get; set; } = "Performance"; // SalesCommission, Productivity, Attendance, Performance, SpecialAward
    /// <summary>PercentOfAchieved: Rate% of the achieved value. FixedOnTarget: FixedAmount once AchievedValue ≥ TargetValue.
    /// ProRataFixed: FixedAmount × achievement% (capped at 100% unless AllowOverAchievement).</summary>
    public string CalculationMethod { get; set; } = "FixedOnTarget";
    public decimal TargetValue { get; set; }
    public decimal Rate { get; set; }
    public decimal FixedAmount { get; set; }
    public decimal? CapAmount { get; set; }
    public bool AllowOverAchievement { get; set; }
    /// <summary>Pre-authorized, low-risk scheme: statements at or below AutoApproveLimit are approved automatically (MoM §7).</summary>
    public bool AutoApprove { get; set; }
    public decimal? AutoApproveLimit { get; set; }
    public DateTime? ValidFrom { get; set; }
    public DateTime? ValidTo { get; set; }
}

public class IncentiveStatement : BaseEntity
{
    public Guid? CompanyId { get; set; }
    public Guid IncentiveSchemeId { get; set; }
    public Guid EmployeeId { get; set; }
    public DateTime PeriodStart { get; set; }
    public DateTime PeriodEnd { get; set; }
    public decimal TargetValue { get; set; }
    public decimal AchievedValue { get; set; }
    public decimal AchievementPercent { get; set; }
    public decimal Amount { get; set; }
    public string Status { get; set; } = "Calculated"; // Calculated, Approved, Rejected, Paid
    public bool AutoApproved { get; set; }
    public string? Notes { get; set; }
    public string? DecidedBy { get; set; }
    public DateTime? DecidedAt { get; set; }
    /// <summary>Payroll run that pays this approved statement (reserved while the run is open; Paid when it posts).</summary>
    public Guid? PayrollId { get; set; }
    public DateTime? PaidAt { get; set; }

    public Employee Employee { get; set; } = null!;
    public IncentiveScheme IncentiveScheme { get; set; } = null!;
}
