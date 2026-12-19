using ERP.Application.Core;
using ERP.Application.HRM;
using ERP.Domain.HRM;
using ERP.Infrastructure.Database;
using ERP.Shared.DTOs.HRM;
using ERP.Shared.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace ERP.Tests.HRM;

public class PromotionIncentiveTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid OtherTenant = Guid.NewGuid();
    private static readonly Guid User = Guid.NewGuid();
    private static readonly Guid Approver = Guid.NewGuid();

    internal static PromotionIncentiveService Svc(ERPDbContext db) =>
        new(db, new ApprovalEngine(db, new IApprovalCompletionHandler[] { new PromotionApprovalHandler(db), new IncentiveApprovalHandler(db) }));
    private static readonly DateTime AsOf = new(2026, 12, 1);

    private static ERPDbContext Db() => new(new DbContextOptionsBuilder<ERPDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private static Employee Emp(Guid tenant, string code, string title, DateTime hired) => new()
    {
        Id = Guid.NewGuid(), TenantId = tenant, EmployeeCode = code, FirstName = code, LastName = "Test",
        JobTitle = title, DateHired = hired, Status = "Active", IsActive = true
    };

    private static SavePromotionRuleDto Rule() => new()
    {
        Name = "Dev to Senior", FromJobTitle = "Developer", ToJobTitle = "Senior Developer", ProposedGrade = "G5",
        MinServiceMonths = 24, MinPerformanceRating = 4m, MinCompletedTrainings = 1, SalaryIncreasePercent = 10m
    };

    [Fact]
    public void ServiceMonths_CountsCompletedMonths()
    {
        Assert.Equal(23, PromotionEligibility.ServiceMonths(new DateTime(2024, 12, 15), new DateTime(2026, 12, 1)));
        Assert.Equal(24, PromotionEligibility.ServiceMonths(new DateTime(2024, 12, 1), new DateTime(2026, 12, 1)));
        Assert.Equal(0, PromotionEligibility.ServiceMonths(null, AsOf));
    }

    [Fact]
    public async Task Scan_ProposesOnlyEligible_IsIdempotent_AndApprovalAppliesPromotion()
    {
        await using var db = Db();
        var eligible = Emp(Tenant, "E1", "Developer", new DateTime(2023, 1, 1));
        var lowRating = Emp(Tenant, "E2", "Developer", new DateTime(2023, 1, 1));
        var tooNew = Emp(Tenant, "E3", "Developer", new DateTime(2026, 1, 1));
        var otherTitle = Emp(Tenant, "E4", "Tester", new DateTime(2020, 1, 1));
        var otherTenant = Emp(OtherTenant, "X1", "Developer", new DateTime(2020, 1, 1));
        db.Employees.AddRange(eligible, lowRating, tooNew, otherTitle, otherTenant);
        foreach (var (e, rating) in new[] { (eligible, 4.5m), (lowRating, 3m), (tooNew, 5m), (otherTenant, 5m) })
            db.PerformanceReviews.Add(new PerformanceReview
            {
                TenantId = e.TenantId, EmployeeId = e.Id, ReviewerId = e.Id, ReviewDate = AsOf.AddMonths(-1),
                OverallRating = rating, Status = "Approved"
            });
        foreach (var e in new[] { eligible, lowRating, tooNew, otherTenant })
            db.TrainingEnrollments.Add(new TrainingEnrollment { TenantId = e.TenantId, EmployeeId = e.Id, TrainingId = Guid.NewGuid(), Status = "Completed" });
        db.EmploymentContracts.Add(new EmploymentContract
        {
            TenantId = Tenant, EmployeeId = eligible.Id, StartDate = new DateTime(2023, 1, 1), BaseSalary = 100_000m, Status = "Active"
        });
        await db.SaveChangesAsync();

        var svc = Svc(db);
        await svc.CreateRuleAsync(Rule(), Tenant, User);

        var scan = await svc.RunEligibilityScanAsync(Tenant, User, AsOf);
        Assert.Equal(4, scan.EmployeesEvaluated);
        Assert.Equal(1, scan.RecommendationsCreated);

        var rec = Assert.Single(await svc.ListRecommendationsAsync(Tenant, "Proposed"));
        Assert.Equal(eligible.Id, rec.EmployeeId);
        Assert.Equal(110_000m, rec.ProposedSalary);
        Assert.Contains("Rating 4.5", rec.Rationale);
        Assert.Empty(await svc.ListRecommendationsAsync(OtherTenant));

        var again = await svc.RunEligibilityScanAsync(Tenant, User, AsOf);
        Assert.Equal(0, again.RecommendationsCreated);
        Assert.Equal(1, again.AlreadyPending);

        await Assert.ThrowsAsync<NotFoundException>(() => svc.ApproveRecommendationAsync(rec.Id, new(), OtherTenant, Approver));
        var applied = await svc.ApproveRecommendationAsync(rec.Id, new PromotionDecisionDto { Notes = "ok" }, Tenant, Approver);
        Assert.Equal("Applied", applied.Status);
        Assert.Equal("Senior Developer", (await db.Employees.AsNoTracking().FirstAsync(e => e.Id == eligible.Id)).JobTitle);
        Assert.Equal(110_000m, (await db.EmploymentContracts.AsNoTracking().FirstAsync(c => c.EmployeeId == eligible.Id)).BaseSalary);
        await Assert.ThrowsAsync<ConflictException>(() => svc.ApproveRecommendationAsync(rec.Id, new(), Tenant, Approver));

        // Now holds the target title → rule no longer matches.
        Assert.Equal(0, (await svc.RunEligibilityScanAsync(Tenant, User, AsOf)).RecommendationsCreated);
    }

    [Fact]
    public async Task Reject_RequiresReason_AndApprovalRefusesStaleTitle()
    {
        await using var db = Db();
        var e = Emp(Tenant, "E1", "Developer", new DateTime(2020, 1, 1));
        db.Employees.Add(e);
        await db.SaveChangesAsync();
        var svc = Svc(db);
        var dto = Rule(); dto.MinPerformanceRating = null; dto.MinCompletedTrainings = 0;
        await svc.CreateRuleAsync(dto, Tenant, User);
        await svc.RunEligibilityScanAsync(Tenant, User, AsOf);
        var rec = Assert.Single(await svc.ListRecommendationsAsync(Tenant));
        Assert.Null(rec.ProposedSalary); // no active contract

        await Assert.ThrowsAsync<ValidationException>(() => svc.RejectRecommendationAsync(rec.Id, new(), Tenant, Approver));

        var tracked = await db.Employees.FirstAsync(x => x.Id == e.Id);
        tracked.JobTitle = "Team Lead";
        await db.SaveChangesAsync();
        await Assert.ThrowsAsync<ConflictException>(() => svc.ApproveRecommendationAsync(rec.Id, new(), Tenant, Approver));

        var rejected = await svc.RejectRecommendationAsync(rec.Id, new PromotionDecisionDto { Notes = "Moved to lead" }, Tenant, Approver);
        Assert.Equal("Rejected", rejected.Status);
    }

    [Theory]
    [InlineData("PercentOfAchieved", 1000, 1500, 150, 75)]   // 5% of 1500
    [InlineData("FixedOnTarget", 1000, 999, 99.9, 0)]
    [InlineData("FixedOnTarget", 1000, 1000, 100, 200)]
    [InlineData("ProRataFixed", 1000, 500, 50, 100)]
    [InlineData("ProRataFixed", 1000, 2000, 200, 200)]       // capped at 100% achievement
    public void Calculator_Methods(string method, decimal target, decimal achieved, decimal pct, decimal amount)
    {
        var s = new IncentiveScheme { CalculationMethod = method, Rate = 5m, FixedAmount = 200m };
        var r = IncentiveCalculator.Calculate(s, target, achieved);
        Assert.Equal(pct, r.achievementPercent);
        Assert.Equal(amount, r.amount);
    }

    [Fact]
    public void Calculator_AppliesCap()
    {
        var s = new IncentiveScheme { CalculationMethod = "PercentOfAchieved", Rate = 10m, CapAmount = 50m };
        Assert.Equal(50m, IncentiveCalculator.Calculate(s, 0, 10_000m).amount);
    }

    [Fact]
    public async Task Statements_AutoApproveWithinLimit_RequireApprovalAbove_AndBlockOverlap()
    {
        await using var db = Db();
        var e1 = Emp(Tenant, "S1", "Sales Rep", new DateTime(2024, 1, 1));
        var e2 = Emp(Tenant, "S2", "Sales Rep", new DateTime(2024, 1, 1));
        db.Employees.AddRange(e1, e2);
        await db.SaveChangesAsync();
        var svc = Svc(db);

        await Assert.ThrowsAsync<ValidationException>(() => svc.CreateSchemeAsync(new SaveIncentiveSchemeDto
        {
            Name = "Bad", SchemeType = "SalesCommission", CalculationMethod = "PercentOfAchieved", Rate = 2m, AutoApprove = true
        }, Tenant, User));

        var scheme = await svc.CreateSchemeAsync(new SaveIncentiveSchemeDto
        {
            Name = "Commission 2%", SchemeType = "SalesCommission", CalculationMethod = "PercentOfAchieved",
            Rate = 2m, TargetValue = 100_000m, AutoApprove = true, AutoApproveLimit = 5_000m
        }, Tenant, User);

        var small = await svc.CalculateIncentiveAsync(new CalculateIncentiveDto
        {
            IncentiveSchemeId = scheme.Id, EmployeeId = e1.Id, PeriodStart = new(2026, 11, 1), PeriodEnd = new(2026, 11, 30), AchievedValue = 120_000m
        }, Tenant, User);
        Assert.Equal(2_400m, small.Amount);
        Assert.Equal("Approved", small.Status);
        Assert.True(small.AutoApproved);

        var big = await svc.CalculateIncentiveAsync(new CalculateIncentiveDto
        {
            IncentiveSchemeId = scheme.Id, EmployeeId = e2.Id, PeriodStart = new(2026, 11, 1), PeriodEnd = new(2026, 11, 30), AchievedValue = 400_000m
        }, Tenant, User);
        Assert.Equal(8_000m, big.Amount);
        Assert.Equal("Calculated", big.Status);

        await Assert.ThrowsAsync<ConflictException>(() => svc.CalculateIncentiveAsync(new CalculateIncentiveDto
        {
            IncentiveSchemeId = scheme.Id, EmployeeId = e1.Id, PeriodStart = new(2026, 11, 15), PeriodEnd = new(2026, 12, 15), AchievedValue = 1m
        }, Tenant, User));
        await Assert.ThrowsAsync<NotFoundException>(() => svc.CalculateIncentiveAsync(new CalculateIncentiveDto
        {
            IncentiveSchemeId = scheme.Id, EmployeeId = e1.Id, PeriodStart = new(2026, 12, 1), PeriodEnd = new(2026, 12, 31), AchievedValue = 1m
        }, OtherTenant, User));

        var approved = await svc.ApproveStatementAsync(big.Id, new IncentiveDecisionDto(), Tenant, Approver);
        Assert.Equal("Approved", approved.Status);
        await Assert.ThrowsAsync<ConflictException>(() => svc.RejectStatementAsync(big.Id, new IncentiveDecisionDto { Notes = "x" }, Tenant, Approver));
        Assert.Equal(2, (await svc.ListStatementsAsync(Tenant, status: "Approved")).Count);
    }

    [Fact]
    public async Task EmployeeCannotApproveOwnPromotion_AndScanRequesterCannotApprove()
    {
        await using var db = Db();
        var e = Emp(Tenant, "E1", "Developer", new DateTime(2020, 1, 1));
        db.Employees.Add(e);
        var selfUser = Guid.NewGuid();
        db.Users.Add(new ERP.Domain.Core.User
        {
            Id = selfUser, TenantId = Tenant, Username = "self", Email = "s@x.test", PrimaryEmail = "s@x.test",
            FirstName = "S", LastName = "U", FullName = "S U", PasswordSalt = "s", EmployeeId = e.Id
        });
        await db.SaveChangesAsync();
        var svc = Svc(db);
        var dto = Rule(); dto.MinPerformanceRating = null; dto.MinCompletedTrainings = 0;
        await svc.CreateRuleAsync(dto, Tenant, User);
        await svc.RunEligibilityScanAsync(Tenant, User, AsOf);
        var rec = Assert.Single(await svc.ListRecommendationsAsync(Tenant));

        await Assert.ThrowsAsync<ForbiddenException>(() => svc.ApproveRecommendationAsync(rec.Id, new(), Tenant, User));
        await Assert.ThrowsAsync<ForbiddenException>(() => svc.ApproveRecommendationAsync(rec.Id, new(), Tenant, selfUser));
        Assert.Equal("Proposed", Assert.Single(await svc.ListRecommendationsAsync(Tenant)).Status);
        Assert.Equal("Applied", (await svc.ApproveRecommendationAsync(rec.Id, new(), Tenant, Approver)).Status);
    }
}
