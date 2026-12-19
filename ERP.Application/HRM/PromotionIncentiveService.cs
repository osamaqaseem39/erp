using ERP.Application.Core;
using ERP.Domain.HRM;
using ERP.Shared.DTOs.Core;
using ERP.Infrastructure.Database;
using ERP.Shared.DTOs.HRM;
using ERP.Shared.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace ERP.Application.HRM;

/// <summary>
/// Automatic promotion &amp; incentive management (Questech HRMS MoM §7).
/// Automation level: the eligibility scan and incentive calculation run on rules ("automatic execution");
/// promotions are only proposed, and applying one needs an approval ("controlled execution").
/// Incentive statements are auto-approved only for pre-authorized schemes within their limit.
/// </summary>
public interface IPromotionIncentiveService
{
    Task<IReadOnlyList<PromotionRuleDto>> ListRulesAsync(Guid tenantId);
    Task<PromotionRuleDto> CreateRuleAsync(SavePromotionRuleDto dto, Guid tenantId, Guid userId);
    Task<PromotionRuleDto> UpdateRuleAsync(Guid id, SavePromotionRuleDto dto, Guid tenantId, Guid userId);

    Task<EligibilityScanResultDto> RunEligibilityScanAsync(Guid tenantId, Guid userId, DateTime? asOf = null);
    Task<IReadOnlyList<PromotionRecommendationDto>> ListRecommendationsAsync(Guid tenantId, string? status = null);
    Task<PromotionRecommendationDto> ApproveRecommendationAsync(Guid id, PromotionDecisionDto dto, Guid tenantId, Guid userId);
    Task<PromotionRecommendationDto> RejectRecommendationAsync(Guid id, PromotionDecisionDto dto, Guid tenantId, Guid userId);

    Task<IReadOnlyList<IncentiveSchemeDto>> ListSchemesAsync(Guid tenantId);
    Task<IncentiveSchemeDto> CreateSchemeAsync(SaveIncentiveSchemeDto dto, Guid tenantId, Guid userId);
    Task<IncentiveSchemeDto> UpdateSchemeAsync(Guid id, SaveIncentiveSchemeDto dto, Guid tenantId, Guid userId);

    Task<IncentiveStatementDto> CalculateIncentiveAsync(CalculateIncentiveDto dto, Guid tenantId, Guid userId);
    Task<IReadOnlyList<IncentiveStatementDto>> ListStatementsAsync(Guid tenantId, Guid? employeeId = null, string? status = null);
    Task<IncentiveStatementDto> ApproveStatementAsync(Guid id, IncentiveDecisionDto dto, Guid tenantId, Guid userId);
    Task<IncentiveStatementDto> RejectStatementAsync(Guid id, IncentiveDecisionDto dto, Guid tenantId, Guid userId);
}

/// <summary>Pure rule evaluation, kept separate so it is unit-testable and explainable (auditable rationale).</summary>
public static class PromotionEligibility
{
    public record Facts(string? JobTitle, DateTime? DateHired, decimal? LatestRating, int CompletedTrainings);
    public record Result(bool Eligible, int ServiceMonths, IReadOnlyList<string> Reasons);

    public static int ServiceMonths(DateTime? hired, DateTime asOf)
    {
        if (hired == null || hired.Value.Date > asOf.Date) return 0;
        var h = hired.Value.Date;
        var months = (asOf.Year - h.Year) * 12 + asOf.Month - h.Month;
        if (asOf.Day < h.Day) months--;
        return Math.Max(0, months);
    }

    public static Result Evaluate(PromotionRule rule, Facts f, DateTime asOf)
    {
        var reasons = new List<string>();
        var ok = true;
        var months = ServiceMonths(f.DateHired, asOf);

        if (!string.IsNullOrWhiteSpace(rule.FromJobTitle)
            && !string.Equals(rule.FromJobTitle.Trim(), f.JobTitle?.Trim(), StringComparison.OrdinalIgnoreCase))
            return new Result(false, months, new[] { $"Job title '{f.JobTitle}' is not '{rule.FromJobTitle}'." });

        if (string.Equals(rule.ToJobTitle.Trim(), f.JobTitle?.Trim(), StringComparison.OrdinalIgnoreCase))
            return new Result(false, months, new[] { $"Already holds '{rule.ToJobTitle}'." });

        if (f.DateHired == null && rule.MinServiceMonths > 0) { ok = false; reasons.Add("Hire date unknown."); }
        else if (months < rule.MinServiceMonths) { ok = false; reasons.Add($"Service {months} months < {rule.MinServiceMonths}."); }
        else reasons.Add($"Service {months} months ≥ {rule.MinServiceMonths}.");

        if (rule.MinPerformanceRating.HasValue)
        {
            if (f.LatestRating == null) { ok = false; reasons.Add("No approved performance review."); }
            else if (f.LatestRating < rule.MinPerformanceRating) { ok = false; reasons.Add($"Rating {f.LatestRating:0.##} < {rule.MinPerformanceRating:0.##}."); }
            else reasons.Add($"Rating {f.LatestRating:0.##} ≥ {rule.MinPerformanceRating:0.##}.");
        }

        if (rule.MinCompletedTrainings > 0)
        {
            if (f.CompletedTrainings < rule.MinCompletedTrainings) { ok = false; reasons.Add($"Trainings {f.CompletedTrainings} < {rule.MinCompletedTrainings}."); }
            else reasons.Add($"Trainings {f.CompletedTrainings} ≥ {rule.MinCompletedTrainings}.");
        }

        return new Result(ok, months, reasons);
    }
}

public static class IncentiveCalculator
{
    public static readonly string[] Methods = { "PercentOfAchieved", "FixedOnTarget", "ProRataFixed" };

    public static (decimal achievementPercent, decimal amount) Calculate(IncentiveScheme s, decimal target, decimal achieved)
    {
        var pct = target > 0 ? Math.Round(achieved / target * 100m, 2) : (achieved > 0 ? 100m : 0m);
        decimal amount = s.CalculationMethod switch
        {
            "PercentOfAchieved" => achieved * s.Rate / 100m,
            "FixedOnTarget" => achieved >= target ? s.FixedAmount : 0m,
            "ProRataFixed" => s.FixedAmount * (s.AllowOverAchievement ? pct : Math.Min(pct, 100m)) / 100m,
            _ => throw new ValidationException($"Unknown calculation method '{s.CalculationMethod}'.")
        };
        if (amount < 0) amount = 0;
        if (s.CapAmount.HasValue && amount > s.CapAmount.Value) amount = s.CapAmount.Value;
        return (pct, Math.Round(amount, 2));
    }
}

public class PromotionIncentiveService : IPromotionIncentiveService
{
    private static readonly string[] SchemeTypes = { "SalesCommission", "Productivity", "Attendance", "Performance", "SpecialAward" };
    private static readonly string[] ReviewDoneStatuses = { "Approved", "Completed" };
    public const string PromotionDocType = "hrm.promotion";
    public const string IncentiveDocType = "hrm.incentive";
    private readonly ERPDbContext _db;
    private readonly IApprovalEngine _approvals;

    public PromotionIncentiveService(ERPDbContext db, IApprovalEngine approvals)
    {
        _db = db;
        _approvals = approvals;
    }

    private static string? Actor(Guid userId) => userId == Guid.Empty ? null : userId.ToString();

    private static void RequireTenant(Guid tenantId)
    {
        if (tenantId == Guid.Empty) throw new ValidationException("Tenant is required.");
    }

    // ---------------- Promotion rules ----------------

    public async Task<IReadOnlyList<PromotionRuleDto>> ListRulesAsync(Guid tenantId) =>
        (await _db.PromotionRules.AsNoTracking().Where(r => r.TenantId == tenantId).OrderBy(r => r.Name).ToListAsync())
            .Select(Map).ToList();

    public async Task<PromotionRuleDto> CreateRuleAsync(SavePromotionRuleDto dto, Guid tenantId, Guid userId)
    {
        RequireTenant(tenantId);
        var e = new PromotionRule { Id = Guid.NewGuid(), TenantId = tenantId, CreatedBy = Actor(userId) };
        Apply(e, dto);
        _db.PromotionRules.Add(e);
        await _db.SaveChangesAsync();
        return Map(e);
    }

    public async Task<PromotionRuleDto> UpdateRuleAsync(Guid id, SavePromotionRuleDto dto, Guid tenantId, Guid userId)
    {
        RequireTenant(tenantId);
        var e = await _db.PromotionRules.FirstOrDefaultAsync(r => r.Id == id && r.TenantId == tenantId)
                ?? throw new NotFoundException("Promotion rule not found.");
        Apply(e, dto);
        e.UpdatedAt = DateTime.UtcNow;
        e.UpdatedBy = Actor(userId);
        await _db.SaveChangesAsync();
        return Map(e);
    }

    private static void Apply(PromotionRule e, SavePromotionRuleDto d)
    {
        if (string.IsNullOrWhiteSpace(d.Name)) throw new ValidationException("Name is required.");
        if (string.IsNullOrWhiteSpace(d.ToJobTitle)) throw new ValidationException("Target job title is required.");
        if (d.MinServiceMonths < 0) throw new ValidationException("Minimum service months cannot be negative.");
        if (d.MinCompletedTrainings < 0) throw new ValidationException("Minimum trainings cannot be negative.");
        if (d.SalaryIncreasePercent < 0 || d.SalaryIncreasePercent > 200)
            throw new ValidationException("Salary increase must be between 0 and 200%.");
        if (d.MinPerformanceRating is < 0) throw new ValidationException("Minimum rating cannot be negative.");
        if (!string.IsNullOrWhiteSpace(d.FromJobTitle)
            && string.Equals(d.FromJobTitle.Trim(), d.ToJobTitle.Trim(), StringComparison.OrdinalIgnoreCase))
            throw new ValidationException("From and To job titles must differ.");

        e.CompanyId = d.CompanyId;
        e.Name = d.Name.Trim();
        e.Description = d.Description?.Trim();
        e.FromJobTitle = string.IsNullOrWhiteSpace(d.FromJobTitle) ? null : d.FromJobTitle.Trim();
        e.ToJobTitle = d.ToJobTitle.Trim();
        e.ProposedGrade = string.IsNullOrWhiteSpace(d.ProposedGrade) ? null : d.ProposedGrade.Trim();
        e.MinServiceMonths = d.MinServiceMonths;
        e.MinPerformanceRating = d.MinPerformanceRating;
        e.MinCompletedTrainings = d.MinCompletedTrainings;
        e.SalaryIncreasePercent = d.SalaryIncreasePercent;
        e.IsActive = d.IsActive;
    }

    // ---------------- Eligibility scan ----------------

    public async Task<EligibilityScanResultDto> RunEligibilityScanAsync(Guid tenantId, Guid userId, DateTime? asOf = null)
    {
        RequireTenant(tenantId);
        var when = (asOf ?? DateTime.UtcNow).Date;
        var rules = await _db.PromotionRules.AsNoTracking().Where(r => r.TenantId == tenantId && r.IsActive).ToListAsync();
        var employees = await _db.Employees.AsNoTracking()
            .Where(e => e.TenantId == tenantId && e.IsActive && !e.IsDeleted && e.Status == "Active" && e.DateTerminated == null)
            .ToListAsync();
        var result = new EligibilityScanResultDto { EmployeesEvaluated = employees.Count, RulesEvaluated = rules.Count };
        if (rules.Count == 0 || employees.Count == 0) return result;

        var empIds = employees.Select(e => e.Id).ToList();
        var ratings = (await _db.PerformanceReviews.AsNoTracking()
                .Where(r => r.TenantId == tenantId && empIds.Contains(r.EmployeeId) && ReviewDoneStatuses.Contains(r.Status))
                .Select(r => new { r.EmployeeId, r.ReviewDate, r.OverallRating })
                .ToListAsync())
            .GroupBy(r => r.EmployeeId)
            .ToDictionary(g => g.Key, g => (decimal?)g.OrderByDescending(r => r.ReviewDate).First().OverallRating);
        var trainings = (await _db.TrainingEnrollments.AsNoTracking()
                .Where(t => t.TenantId == tenantId && empIds.Contains(t.EmployeeId) && t.Status == "Completed")
                .Select(t => t.EmployeeId).ToListAsync())
            .GroupBy(x => x).ToDictionary(g => g.Key, g => g.Count());
        var salaries = await CurrentSalariesAsync(tenantId, empIds);
        var pending = (await _db.PromotionRecommendations.AsNoTracking()
                .Where(p => p.TenantId == tenantId && p.Status == "Proposed")
                .Select(p => new { p.EmployeeId, p.PromotionRuleId }).ToListAsync())
            .Select(p => (p.EmployeeId, p.PromotionRuleId)).ToHashSet();

        foreach (var emp in employees)
        {
            var facts = new PromotionEligibility.Facts(emp.JobTitle, emp.DateHired,
                ratings.GetValueOrDefault(emp.Id), trainings.GetValueOrDefault(emp.Id));
            foreach (var rule in rules)
            {
                if (rule.CompanyId.HasValue && emp.CompanyId != rule.CompanyId) continue;
                var eval = PromotionEligibility.Evaluate(rule, facts, when);
                if (!eval.Eligible) continue;
                if (pending.Contains((emp.Id, rule.Id))) { result.AlreadyPending++; continue; }

                var current = salaries.GetValueOrDefault(emp.Id);
                var rec = new PromotionRecommendation
                {
                    Id = Guid.NewGuid(),
                    TenantId = tenantId,
                    CompanyId = emp.CompanyId,
                    EmployeeId = emp.Id,
                    PromotionRuleId = rule.Id,
                    CurrentJobTitle = emp.JobTitle,
                    ProposedJobTitle = rule.ToJobTitle,
                    ProposedGrade = rule.ProposedGrade,
                    CurrentSalary = current,
                    ProposedSalary = current.HasValue ? Math.Round(current.Value * (1 + rule.SalaryIncreasePercent / 100m), 2) : null,
                    ServiceMonths = eval.ServiceMonths,
                    LatestRating = facts.LatestRating,
                    CompletedTrainings = facts.CompletedTrainings,
                    Rationale = $"Rule '{rule.Name}': " + string.Join(" ", eval.Reasons),
                    Status = "Proposed",
                    CreatedBy = Actor(userId)
                };
                _db.PromotionRecommendations.Add(rec);
                // MoM §5/§7: promotions always need human authorization through the central approval engine.
                await _approvals.StageAsync(new SubmitApprovalDto
                {
                    DocumentType = PromotionDocType,
                    DocumentId = rec.Id,
                    CompanyId = rec.CompanyId,
                    Title = $"Promotion: {emp.FirstName} {emp.LastName} → {rec.ProposedJobTitle}".Trim(),
                    Summary = rec.Rationale,
                    Amount = rec.ProposedSalary - rec.CurrentSalary
                }, tenantId, userId);
                result.RecommendationsCreated++;
            }
        }

        await _db.SaveChangesAsync();
        return result;
    }

    private async Task<Dictionary<Guid, decimal?>> CurrentSalariesAsync(Guid tenantId, List<Guid> empIds)
    {
        var contracts = await _db.EmploymentContracts.AsNoTracking()
            .Where(c => c.TenantId == tenantId && empIds.Contains(c.EmployeeId) && c.Status == "Active")
            .Select(c => new { c.EmployeeId, c.StartDate, c.BaseSalary }).ToListAsync();
        return contracts.GroupBy(c => c.EmployeeId)
            .ToDictionary(g => g.Key, g => (decimal?)g.OrderByDescending(c => c.StartDate).First().BaseSalary);
    }

    public async Task<IReadOnlyList<PromotionRecommendationDto>> ListRecommendationsAsync(Guid tenantId, string? status = null)
    {
        var q = _db.PromotionRecommendations.AsNoTracking()
            .Include(p => p.Employee).Include(p => p.PromotionRule)
            .Where(p => p.TenantId == tenantId);
        if (!string.IsNullOrWhiteSpace(status)) q = q.Where(p => p.Status == status);
        return (await q.OrderByDescending(p => p.CreatedAt).ToListAsync()).Select(Map).ToList();
    }

    public async Task<PromotionRecommendationDto> ApproveRecommendationAsync(Guid id, PromotionDecisionDto dto, Guid tenantId, Guid userId)
    {
        var rec = await LoadPendingAsync(id, tenantId);
        if (dto.EffectiveDate.HasValue)
        {
            rec.EffectiveDate = dto.EffectiveDate.Value.Date;
            await _db.SaveChangesAsync();
        }
        await _approvals.DecideByDocumentAsync(PromotionDocType, rec.Id,
            new ApprovalDecisionDto { Decision = "Approve", Comments = dto.Notes }, tenantId, userId);
        return Map(await ReloadAsync(rec.Id));
    }

    public async Task<PromotionRecommendationDto> RejectRecommendationAsync(Guid id, PromotionDecisionDto dto, Guid tenantId, Guid userId)
    {
        if (string.IsNullOrWhiteSpace(dto.Notes)) throw new ValidationException("A reason is required to reject.");
        var rec = await LoadPendingAsync(id, tenantId);
        await _approvals.DecideByDocumentAsync(PromotionDocType, rec.Id,
            new ApprovalDecisionDto { Decision = "Reject", Comments = dto.Notes }, tenantId, userId);
        return Map(await ReloadAsync(rec.Id));
    }

    private async Task<PromotionRecommendation> LoadPendingAsync(Guid id, Guid tenantId)
    {
        RequireTenant(tenantId);
        var rec = await _db.PromotionRecommendations.FirstOrDefaultAsync(p => p.Id == id && p.TenantId == tenantId)
                  ?? throw new NotFoundException("Promotion recommendation not found.");
        if (rec.Status != "Proposed") throw new ConflictException($"Recommendation is already {rec.Status}.");
        return rec;
    }

    private Task<PromotionRecommendation> ReloadAsync(Guid id) =>
        _db.PromotionRecommendations.AsNoTracking().Include(p => p.Employee).Include(p => p.PromotionRule)
            .FirstAsync(p => p.Id == id);

    // ---------------- Incentive schemes ----------------

    public async Task<IReadOnlyList<IncentiveSchemeDto>> ListSchemesAsync(Guid tenantId) =>
        (await _db.IncentiveSchemes.AsNoTracking().Where(s => s.TenantId == tenantId).OrderBy(s => s.Name).ToListAsync())
            .Select(Map).ToList();

    public async Task<IncentiveSchemeDto> CreateSchemeAsync(SaveIncentiveSchemeDto dto, Guid tenantId, Guid userId)
    {
        RequireTenant(tenantId);
        var e = new IncentiveScheme { Id = Guid.NewGuid(), TenantId = tenantId, CreatedBy = Actor(userId) };
        Apply(e, dto);
        _db.IncentiveSchemes.Add(e);
        await _db.SaveChangesAsync();
        return Map(e);
    }

    public async Task<IncentiveSchemeDto> UpdateSchemeAsync(Guid id, SaveIncentiveSchemeDto dto, Guid tenantId, Guid userId)
    {
        RequireTenant(tenantId);
        var e = await _db.IncentiveSchemes.FirstOrDefaultAsync(s => s.Id == id && s.TenantId == tenantId)
                ?? throw new NotFoundException("Incentive scheme not found.");
        Apply(e, dto);
        e.UpdatedAt = DateTime.UtcNow;
        e.UpdatedBy = Actor(userId);
        await _db.SaveChangesAsync();
        return Map(e);
    }

    private static void Apply(IncentiveScheme e, SaveIncentiveSchemeDto d)
    {
        if (string.IsNullOrWhiteSpace(d.Name)) throw new ValidationException("Name is required.");
        if (!SchemeTypes.Contains(d.SchemeType)) throw new ValidationException($"Scheme type must be one of: {string.Join(", ", SchemeTypes)}.");
        if (!IncentiveCalculator.Methods.Contains(d.CalculationMethod))
            throw new ValidationException($"Calculation method must be one of: {string.Join(", ", IncentiveCalculator.Methods)}.");
        if (d.TargetValue < 0 || d.Rate < 0 || d.FixedAmount < 0 || d.CapAmount is < 0 || d.AutoApproveLimit is < 0)
            throw new ValidationException("Amounts cannot be negative.");
        if (d.CalculationMethod == "PercentOfAchieved" && d.Rate <= 0) throw new ValidationException("Rate is required for percent-of-achieved schemes.");
        if (d.CalculationMethod != "PercentOfAchieved" && d.FixedAmount <= 0) throw new ValidationException("Fixed amount is required for this calculation method.");
        if (d.AutoApprove && d.AutoApproveLimit is null)
            throw new ValidationException("Auto-approved schemes need an auto-approve limit.");
        if (d.ValidFrom.HasValue && d.ValidTo.HasValue && d.ValidTo < d.ValidFrom)
            throw new ValidationException("Valid-to must be on or after valid-from.");

        e.CompanyId = d.CompanyId;
        e.Name = d.Name.Trim();
        e.SchemeType = d.SchemeType;
        e.CalculationMethod = d.CalculationMethod;
        e.TargetValue = d.TargetValue;
        e.Rate = d.Rate;
        e.FixedAmount = d.FixedAmount;
        e.CapAmount = d.CapAmount;
        e.AllowOverAchievement = d.AllowOverAchievement;
        e.AutoApprove = d.AutoApprove;
        e.AutoApproveLimit = d.AutoApproveLimit;
        e.ValidFrom = d.ValidFrom?.Date;
        e.ValidTo = d.ValidTo?.Date;
        e.IsActive = d.IsActive;
    }

    // ---------------- Incentive statements ----------------

    public async Task<IncentiveStatementDto> CalculateIncentiveAsync(CalculateIncentiveDto dto, Guid tenantId, Guid userId)
    {
        RequireTenant(tenantId);
        if (dto.PeriodEnd.Date < dto.PeriodStart.Date) throw new ValidationException("Period end must be on or after period start.");
        if (dto.AchievedValue < 0 || dto.TargetValue is < 0) throw new ValidationException("Values cannot be negative.");

        var scheme = await _db.IncentiveSchemes.AsNoTracking()
                         .FirstOrDefaultAsync(s => s.Id == dto.IncentiveSchemeId && s.TenantId == tenantId)
                     ?? throw new NotFoundException("Incentive scheme not found.");
        if (!scheme.IsActive) throw new ValidationException("Incentive scheme is inactive.");
        if ((scheme.ValidFrom.HasValue && dto.PeriodEnd.Date < scheme.ValidFrom) || (scheme.ValidTo.HasValue && dto.PeriodStart.Date > scheme.ValidTo))
            throw new ValidationException("Period is outside the scheme's validity.");

        var emp = await _db.Employees.AsNoTracking().FirstOrDefaultAsync(e => e.Id == dto.EmployeeId && e.TenantId == tenantId)
                  ?? throw new NotFoundException("Employee not found.");
        if (scheme.CompanyId.HasValue && emp.CompanyId != scheme.CompanyId)
            throw new ValidationException("Employee is not in the scheme's company.");

        var start = dto.PeriodStart.Date;
        var end = dto.PeriodEnd.Date;
        var overlap = await _db.IncentiveStatements.AnyAsync(s => s.TenantId == tenantId && s.IncentiveSchemeId == scheme.Id
            && s.EmployeeId == emp.Id && s.Status != "Rejected" && s.PeriodStart <= end && s.PeriodEnd >= start);
        if (overlap) throw new ConflictException("An incentive statement already exists for this employee, scheme and period.");

        var target = dto.TargetValue ?? scheme.TargetValue;
        var (pct, amount) = IncentiveCalculator.Calculate(scheme, target, dto.AchievedValue);
        var auto = scheme.AutoApprove && scheme.AutoApproveLimit.HasValue && amount <= scheme.AutoApproveLimit.Value;
        var empName = $"{emp.FirstName} {emp.LastName}".Trim();

        var st = new IncentiveStatement
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            CompanyId = emp.CompanyId,
            IncentiveSchemeId = scheme.Id,
            EmployeeId = emp.Id,
            PeriodStart = start,
            PeriodEnd = end,
            TargetValue = target,
            AchievedValue = dto.AchievedValue,
            AchievementPercent = pct,
            Amount = amount,
            Status = "Calculated",
            Notes = dto.Notes?.Trim(),
            CreatedBy = Actor(userId)
        };
        _db.IncentiveStatements.Add(st);
        // Pre-authorized low-risk scheme → automatic approval (recorded in the engine); otherwise human authorization.
        await _approvals.StageAsync(new SubmitApprovalDto
        {
            DocumentType = IncentiveDocType,
            DocumentId = st.Id,
            CompanyId = st.CompanyId,
            Title = $"Incentive: {empName} – {scheme.Name} ({start:yyyy-MM-dd}..{end:yyyy-MM-dd})",
            Summary = $"Achieved {dto.AchievedValue:0.##} of {target:0.##} ({pct:0.##}%).",
            Amount = amount,
            PreApprovedReason = auto ? $"Scheme '{scheme.Name}' is pre-authorized up to {scheme.AutoApproveLimit:0.##}." : null
        }, tenantId, userId);
        await _db.SaveChangesAsync();
        return Map(await ReloadStatementAsync(st.Id));
    }

    public async Task<IReadOnlyList<IncentiveStatementDto>> ListStatementsAsync(Guid tenantId, Guid? employeeId = null, string? status = null)
    {
        var q = _db.IncentiveStatements.AsNoTracking().Include(s => s.Employee).Include(s => s.IncentiveScheme)
            .Where(s => s.TenantId == tenantId);
        if (employeeId.HasValue) q = q.Where(s => s.EmployeeId == employeeId);
        if (!string.IsNullOrWhiteSpace(status)) q = q.Where(s => s.Status == status);
        return (await q.OrderByDescending(s => s.PeriodEnd).ToListAsync()).Select(Map).ToList();
    }

    public Task<IncentiveStatementDto> ApproveStatementAsync(Guid id, IncentiveDecisionDto dto, Guid tenantId, Guid userId) =>
        DecideStatementAsync(id, "Approve", dto.Notes, tenantId, userId);

    public Task<IncentiveStatementDto> RejectStatementAsync(Guid id, IncentiveDecisionDto dto, Guid tenantId, Guid userId)
    {
        if (string.IsNullOrWhiteSpace(dto.Notes)) throw new ValidationException("A reason is required to reject.");
        return DecideStatementAsync(id, "Reject", dto.Notes, tenantId, userId);
    }

    private async Task<IncentiveStatementDto> DecideStatementAsync(Guid id, string decision, string? notes, Guid tenantId, Guid userId)
    {
        RequireTenant(tenantId);
        var st = await _db.IncentiveStatements.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id && s.TenantId == tenantId)
                 ?? throw new NotFoundException("Incentive statement not found.");
        if (st.Status != "Calculated") throw new ConflictException($"Statement is already {st.Status}.");
        await _approvals.DecideByDocumentAsync(IncentiveDocType, st.Id,
            new ApprovalDecisionDto { Decision = decision, Comments = notes }, tenantId, userId);
        return Map(await ReloadStatementAsync(st.Id));
    }

    private Task<IncentiveStatement> ReloadStatementAsync(Guid id) =>
        _db.IncentiveStatements.AsNoTracking().Include(s => s.Employee).Include(s => s.IncentiveScheme).FirstAsync(s => s.Id == id);

    // ---------------- Mapping ----------------

    private static string Name(Employee? e) => e == null ? string.Empty : $"{e.FirstName} {e.LastName}".Trim();

    private static PromotionRuleDto Map(PromotionRule r) => new()
    {
        Id = r.Id, CompanyId = r.CompanyId, Name = r.Name, Description = r.Description, FromJobTitle = r.FromJobTitle,
        ToJobTitle = r.ToJobTitle, ProposedGrade = r.ProposedGrade, MinServiceMonths = r.MinServiceMonths,
        MinPerformanceRating = r.MinPerformanceRating, MinCompletedTrainings = r.MinCompletedTrainings,
        SalaryIncreasePercent = r.SalaryIncreasePercent, IsActive = r.IsActive
    };

    private static PromotionRecommendationDto Map(PromotionRecommendation p) => new()
    {
        Id = p.Id, EmployeeId = p.EmployeeId, EmployeeName = Name(p.Employee), EmployeeCode = p.Employee?.EmployeeCode,
        PromotionRuleId = p.PromotionRuleId, RuleName = p.PromotionRule?.Name ?? string.Empty,
        CurrentJobTitle = p.CurrentJobTitle, ProposedJobTitle = p.ProposedJobTitle, ProposedGrade = p.ProposedGrade,
        CurrentSalary = p.CurrentSalary, ProposedSalary = p.ProposedSalary, ServiceMonths = p.ServiceMonths,
        LatestRating = p.LatestRating, CompletedTrainings = p.CompletedTrainings, Rationale = p.Rationale,
        Status = p.Status, EffectiveDate = p.EffectiveDate, DecidedBy = p.DecidedBy, DecidedAt = p.DecidedAt,
        DecisionNotes = p.DecisionNotes, CreatedAt = p.CreatedAt
    };

    private static IncentiveSchemeDto Map(IncentiveScheme s) => new()
    {
        Id = s.Id, CompanyId = s.CompanyId, Name = s.Name, SchemeType = s.SchemeType, CalculationMethod = s.CalculationMethod,
        TargetValue = s.TargetValue, Rate = s.Rate, FixedAmount = s.FixedAmount, CapAmount = s.CapAmount,
        AllowOverAchievement = s.AllowOverAchievement, AutoApprove = s.AutoApprove, AutoApproveLimit = s.AutoApproveLimit,
        ValidFrom = s.ValidFrom, ValidTo = s.ValidTo, IsActive = s.IsActive
    };

    private static IncentiveStatementDto Map(IncentiveStatement s) => new()
    {
        Id = s.Id, IncentiveSchemeId = s.IncentiveSchemeId, SchemeName = s.IncentiveScheme?.Name ?? string.Empty,
        EmployeeId = s.EmployeeId, EmployeeName = Name(s.Employee), PeriodStart = s.PeriodStart, PeriodEnd = s.PeriodEnd,
        TargetValue = s.TargetValue, AchievedValue = s.AchievedValue, AchievementPercent = s.AchievementPercent,
        Amount = s.Amount, Status = s.Status, AutoApproved = s.AutoApproved, Notes = s.Notes,
        DecidedBy = s.DecidedBy, DecidedAt = s.DecidedAt, PayrollId = s.PayrollId, PaidAt = s.PaidAt
    };
}

/// <summary>Applies a promotion once the central approval engine fully authorizes it.</summary>
public class PromotionApprovalHandler : IApprovalCompletionHandler
{
    private readonly ERPDbContext _db;
    public PromotionApprovalHandler(ERPDbContext db) => _db = db;
    public string DocumentType => PromotionIncentiveService.PromotionDocType;

    public async Task OnApprovedAsync(ERP.Domain.Core.ApprovalRequest request, Guid actorUserId)
    {
        var rec = await _db.PromotionRecommendations.FirstOrDefaultAsync(p => p.Id == request.DocumentId && p.TenantId == request.TenantId)
                  ?? throw new NotFoundException("Promotion recommendation not found.");
        if (rec.Status != "Proposed") throw new ConflictException($"Recommendation is already {rec.Status}.");
        await ApprovalSubjectGuard.EnsureNotSubjectAsync(_db, actorUserId, rec.EmployeeId);
        var emp = await _db.Employees.FirstOrDefaultAsync(e => e.Id == rec.EmployeeId && e.TenantId == rec.TenantId)
                  ?? throw new NotFoundException("Employee not found.");
        if (!string.Equals(emp.JobTitle?.Trim(), rec.CurrentJobTitle?.Trim(), StringComparison.OrdinalIgnoreCase))
            throw new ConflictException("Employee's job title changed since this recommendation was raised; reject it and re-run the eligibility scan.");

        var actor = actorUserId == Guid.Empty ? "system:auto-approve" : actorUserId.ToString();
        emp.JobTitle = rec.ProposedJobTitle;
        emp.UpdatedAt = DateTime.UtcNow;
        emp.UpdatedBy = actor;
        if (rec.ProposedSalary.HasValue)
        {
            var contract = await _db.EmploymentContracts
                .Where(c => c.TenantId == rec.TenantId && c.EmployeeId == emp.Id && c.Status == "Active")
                .OrderByDescending(c => c.StartDate).FirstOrDefaultAsync();
            if (contract != null)
            {
                contract.BaseSalary = rec.ProposedSalary.Value;
                contract.UpdatedAt = DateTime.UtcNow;
                contract.UpdatedBy = actor;
            }
        }
        rec.Status = "Applied";
        rec.EffectiveDate ??= DateTime.UtcNow.Date;
        rec.DecidedBy = actor;
        rec.DecidedAt = DateTime.UtcNow;
        rec.DecisionNotes = request.Actions.OrderBy(a => a.At).LastOrDefault()?.Comments;
        rec.UpdatedAt = DateTime.UtcNow;
        rec.UpdatedBy = actor;
    }

    public async Task OnRejectedAsync(ERP.Domain.Core.ApprovalRequest request, Guid actorUserId, string? comments)
    {
        var rec = await _db.PromotionRecommendations.FirstOrDefaultAsync(p => p.Id == request.DocumentId && p.TenantId == request.TenantId);
        if (rec == null || rec.Status != "Proposed") return;
        rec.Status = "Rejected";
        rec.DecidedBy = actorUserId.ToString();
        rec.DecidedAt = DateTime.UtcNow;
        rec.DecisionNotes = comments?.Trim();
        rec.UpdatedAt = DateTime.UtcNow;
        rec.UpdatedBy = actorUserId.ToString();
    }
}

/// <summary>Marks incentive statements approved/rejected as the central approval engine decides them.</summary>
public class IncentiveApprovalHandler : IApprovalCompletionHandler
{
    private readonly ERPDbContext _db;
    public IncentiveApprovalHandler(ERPDbContext db) => _db = db;
    public string DocumentType => PromotionIncentiveService.IncentiveDocType;

    private async Task<IncentiveStatement?> FindAsync(ERP.Domain.Core.ApprovalRequest r) =>
        _db.IncentiveStatements.Local.FirstOrDefault(s => s.Id == r.DocumentId)
        ?? await _db.IncentiveStatements.FirstOrDefaultAsync(s => s.Id == r.DocumentId && s.TenantId == r.TenantId);

    public async Task OnApprovedAsync(ERP.Domain.Core.ApprovalRequest request, Guid actorUserId)
    {
        var st = await FindAsync(request) ?? throw new NotFoundException("Incentive statement not found.");
        if (st.Status != "Calculated") throw new ConflictException($"Statement is already {st.Status}.");
        await ApprovalSubjectGuard.EnsureNotSubjectAsync(_db, actorUserId, st.EmployeeId);
        st.Status = "Approved";
        st.AutoApproved = actorUserId == Guid.Empty;
        st.DecidedBy = actorUserId == Guid.Empty ? "system:auto-approve" : actorUserId.ToString();
        st.DecidedAt = DateTime.UtcNow;
        st.UpdatedAt = DateTime.UtcNow;
    }

    public async Task OnRejectedAsync(ERP.Domain.Core.ApprovalRequest request, Guid actorUserId, string? comments)
    {
        var st = await FindAsync(request);
        if (st == null || st.Status != "Calculated") return;
        st.Status = "Rejected";
        st.DecidedBy = actorUserId.ToString();
        st.DecidedAt = DateTime.UtcNow;
        if (!string.IsNullOrWhiteSpace(comments)) st.Notes = comments.Trim();
        st.UpdatedAt = DateTime.UtcNow;
    }
}

internal static class ApprovalSubjectGuard
{
    /// <summary>MoM §5.7 self-approval restriction: an approver may not decide a request about their own employee record.</summary>
    public static async Task EnsureNotSubjectAsync(ERPDbContext db, Guid actorUserId, Guid employeeId)
    {
        if (actorUserId == Guid.Empty) return; // rule-based automatic approval
        var actorEmployee = await db.Users.AsNoTracking().Where(u => u.Id == actorUserId).Select(u => u.EmployeeId).FirstOrDefaultAsync();
        if (actorEmployee == employeeId)
            throw new ForbiddenException("You cannot approve a request concerning your own employee record.");
    }
}

/// <summary>
/// Pays approved incentive statements through payroll (Questech HRMS §7): a run picks up every approved, unpaid
/// statement whose period ended by the run's period end, reserves it, and marks it Paid when the run posts.
/// </summary>
public static class IncentivePayrollPayout
{
    public sealed record Earning(string SchemeName, DateTime PeriodEnd, decimal Amount);

    public static async Task<ILookup<Guid, Earning>> ReserveAsync(ERPDbContext db, Guid payrollId, Guid tenantId,
        IReadOnlyCollection<Guid> employeeIds, DateTime periodEnd)
    {
        await ReleaseAsync(db, payrollId);
        var due = await db.IncentiveStatements.Include(s => s.IncentiveScheme)
            .Where(s => s.TenantId == tenantId && s.Status == "Approved" && s.PayrollId == null && s.Amount > 0
                && s.PeriodEnd <= periodEnd && employeeIds.Contains(s.EmployeeId))
            .ToListAsync();
        foreach (var s in due) s.PayrollId = payrollId;
        return due.ToLookup(s => s.EmployeeId, s => new Earning(s.IncentiveScheme?.Name ?? "Incentive", s.PeriodEnd, s.Amount));
    }

    public static async Task ReleaseAsync(ERPDbContext db, Guid payrollId)
    {
        var reserved = await db.IncentiveStatements.Where(s => s.PayrollId == payrollId && s.Status == "Approved").ToListAsync();
        foreach (var s in reserved) s.PayrollId = null;
    }

    /// <summary>Marks the run's statements Paid (no save).</summary>
    public static async Task SettleAsync(ERPDbContext db, Guid payrollId, string? actor)
    {
        var reserved = await db.IncentiveStatements.Where(s => s.PayrollId == payrollId && s.Status == "Approved").ToListAsync();
        foreach (var s in reserved)
        {
            s.Status = "Paid";
            s.PaidAt = DateTime.UtcNow;
            s.UpdatedAt = DateTime.UtcNow;
            s.UpdatedBy = actor;
        }
    }
}
