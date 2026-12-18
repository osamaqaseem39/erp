using ERP.Application.Core.Settings;
using ERP.Application.Procurement;
using ERP.Domain.Procurement;
using ERP.Domain.SCM;
using ERP.Infrastructure.Database;
using ERP.Shared.DTOs.Procurement;
using ERP.Shared.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace ERP.Tests.Procurement;

/// <summary>Client audit: sample QC, weighted vendor scorecard with mandatory gates, bid comparison, PO gate.</summary>
public class VendorSelectionTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Preparer = Guid.NewGuid();
    private static readonly Guid Approver = Guid.NewGuid();

    private sealed record World(ERPDbContext Db, VendorSelectionService Svc, TestCoreSettings Settings,
        Guid VendorA, Guid VendorB, Guid ItemId, Guid RfqId);

    private static async Task<World> SetupAsync()
    {
        var db = TestFiscalYears.Open(new(new DbContextOptionsBuilder<ERPDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options), Tenant);
        var a = new Vendor { TenantId = Tenant, VendorCode = "VA", VendorName = "Alpha Chem" };
        var b = new Vendor { TenantId = Tenant, VendorCode = "VB", VendorName = "Beta Chem" };
        var item = new Item { TenantId = Tenant, ItemCode = "RM-001", ItemName = "SLES 70%" };
        var rfq = new RequestForQuotation { TenantId = Tenant, RFQNumber = "RFQ-1", Status = "Open" };
        db.AddRange(a, b, item, rfq, new RFQDetail { TenantId = Tenant, RFQId = rfq.Id, ItemId = item.Id, QuantityRequested = 100 });
        await db.SaveChangesAsync();
        var settings = new TestCoreSettings();
        return new World(db, new VendorSelectionService(db, settings), settings, a.Id, b.Id, item.Id, rfq.Id);
    }

    private static SaveVendorEvaluationDto Scorecard(Guid vendor, int score = 4, bool gates = true) => new()
    {
        VendorId = vendor, QualityScore = score, CommercialScore = score, DeliveryScore = score, TechnicalScore = score,
        CapacityScore = score, ComplianceScore = score, ServiceScore = score, RiskScore = score,
        QualityGate = gates, CapacityGate = gates, ComplianceGate = gates,
    };

    private static async Task ApprovedVendorAsync(World w, Guid vendor)
    {
        var e = await w.Svc.CreateEvaluationAsync(Scorecard(vendor), Tenant, Preparer);
        await w.Svc.SubmitEvaluationAsync(e.Id, Tenant, Preparer);
        await w.Svc.ApproveEvaluationAsync(e.Id, Tenant, Approver);
    }

    private static async Task<SupplierSampleDto> ApprovedSampleAsync(World w, Guid vendor, decimal price, decimal freight = 0)
    {
        var s = await w.Svc.CreateSampleAsync(new SaveSupplierSampleDto
        {
            RfqId = w.RfqId, VendorId = vendor, ItemId = w.ItemId, QuotedUnitPrice = price, FreightCost = freight,
            DocumentsReceived = true,
            Tests = [new SaveSupplierSampleTestDto { Parameter = "Assay", Result = "70.2%", Outcome = "Pass" }],
        }, Tenant, Preparer);
        await w.Svc.SendSampleToQcAsync(s.Id, new SendSampleToQcDto { QcOwner = "QA" }, Tenant, Preparer);
        return await w.Svc.DecideSampleAsync(s.Id, new SampleDecisionDto { Decision = "Approved" }, Tenant, Approver);
    }

    [Fact]
    public void WeightedScore_UsesClientWeights_AndGatesOverrideRecommendation()
    {
        Assert.Equal(100, VendorSelectionService.Weights.Sum(x => x.Weight));
        var all4 = new VendorEvaluation { QualityScore = 4, CommercialScore = 4, DeliveryScore = 4, TechnicalScore = 4,
            CapacityScore = 4, ComplianceScore = 4, ServiceScore = 4, RiskScore = 4, QualityGate = true, CapacityGate = true, ComplianceGate = true };
        Assert.Equal(80m, VendorSelectionService.WeightedScoreOf(all4));
        Assert.Equal("Approved", VendorSelectionService.RecommendationOf(all4));
        // quality 5 (30%) alone outweighs risk 5 (5%)
        all4.QualityScore = 5;
        Assert.Equal(86m, VendorSelectionService.WeightedScoreOf(all4));
        Assert.Equal("Preferred", VendorSelectionService.RecommendationOf(all4));
        all4.CapacityGate = false;
        Assert.Equal("Not Approved", VendorSelectionService.RecommendationOf(all4));
    }

    [Fact]
    public async Task Evaluation_NeedsAllScores_ADifferentApprover_AndPassingGates()
    {
        var w = await SetupAsync();
        var draft = await w.Svc.CreateEvaluationAsync(Scorecard(w.VendorA, score: 0), Tenant, Preparer);
        await Assert.ThrowsAsync<ValidationException>(() => w.Svc.SubmitEvaluationAsync(draft.Id, Tenant, Preparer));

        var e = await w.Svc.CreateEvaluationAsync(Scorecard(w.VendorA), Tenant, Preparer);
        await w.Svc.SubmitEvaluationAsync(e.Id, Tenant, Preparer);
        await Assert.ThrowsAnyAsync<Exception>(() => w.Svc.ApproveEvaluationAsync(e.Id, Tenant, Preparer)); // maker-checker
        Assert.Equal("Approved", (await w.Svc.ApproveEvaluationAsync(e.Id, Tenant, Approver)).Status);

        var gated = await w.Svc.CreateEvaluationAsync(Scorecard(w.VendorB, score: 5, gates: false), Tenant, Preparer);
        Assert.Equal("Not Approved", gated.Recommendation);
        await w.Svc.SubmitEvaluationAsync(gated.Id, Tenant, Preparer);
        await Assert.ThrowsAsync<ConflictException>(() => w.Svc.ApproveEvaluationAsync(gated.Id, Tenant, Approver));
    }

    [Fact]
    public async Task SampleApproval_NeedsPassedTests_AndChemicalDocuments()
    {
        var w = await SetupAsync();
        var s = await w.Svc.CreateSampleAsync(new SaveSupplierSampleDto
        {
            VendorId = w.VendorA, ItemId = w.ItemId,
            Tests = [new SaveSupplierSampleTestDto { Parameter = "pH", Outcome = "Fail" }],
        }, Tenant, Preparer);
        // must go to QC first
        await Assert.ThrowsAsync<ConflictException>(() => w.Svc.DecideSampleAsync(s.Id, new SampleDecisionDto { Decision = "Approved" }, Tenant, Approver));
        await w.Svc.SendSampleToQcAsync(s.Id, new SendSampleToQcDto(), Tenant, Preparer);
        await Assert.ThrowsAsync<ValidationException>(() => w.Svc.DecideSampleAsync(s.Id, new SampleDecisionDto { Decision = "Approved" }, Tenant, Approver));

        // conditional -> retest passes, but no COA/SDS/TDS yet
        await w.Svc.DecideSampleAsync(s.Id, new SampleDecisionDto { Decision = "Conditional", DeviationCapaRef = "CAPA-1" }, Tenant, Approver);
        await w.Svc.UpdateSampleAsync(s.Id, new SaveSupplierSampleDto
        {
            VendorId = w.VendorA, ItemId = w.ItemId, Tests = [new SaveSupplierSampleTestDto { Parameter = "pH", Outcome = "Pass" }],
        }, Tenant, Preparer);
        await Assert.ThrowsAsync<ValidationException>(() => w.Svc.DecideSampleAsync(s.Id, new SampleDecisionDto { Decision = "Approved" }, Tenant, Approver));
    }

    [Fact]
    public async Task BidComparison_RanksGreenBidsByEvaluatedCost_AndHoldsTheRest()
    {
        var w = await SetupAsync();
        await ApprovedVendorAsync(w, w.VendorA);
        await ApprovedVendorAsync(w, w.VendorB);
        var a = await ApprovedSampleAsync(w, w.VendorA, price: 5, freight: 100);  // 600
        var b = await ApprovedSampleAsync(w, w.VendorB, price: 5.5m);             // 550
        var pending = await w.Svc.CreateSampleAsync(new SaveSupplierSampleDto
        { RfqId = w.RfqId, VendorId = w.VendorA, ItemId = w.ItemId, QuotedUnitPrice = 1 }, Tenant, Preparer);

        var rows = await w.Svc.GetBidComparisonAsync(Tenant, w.RfqId);
        Assert.Equal(1, rows.Single(r => r.Id == b.Id).Rank);
        Assert.Equal(2, rows.Single(r => r.Id == a.Id).Rank);
        Assert.Equal(600, rows.Single(r => r.Id == a.Id).TotalEvaluatedCost);
        var hold = rows.Single(r => r.Id == pending.Id);
        Assert.Equal("HOLD", hold.GreenLight);
        Assert.Null(hold.Rank);

        await Assert.ThrowsAsync<ConflictException>(() => w.Svc.SelectBidAsync(pending.Id, new SelectVendorDto(), Tenant, Approver));
        await Assert.ThrowsAsync<ValidationException>(() => w.Svc.SelectBidAsync(a.Id, new SelectVendorDto(), Tenant, Approver)); // not rank 1: reason needed
        var picked = await w.Svc.SelectBidAsync(b.Id, new SelectVendorDto(), Tenant, Approver);
        Assert.Equal("Selected", picked.SelectionDecision);
        Assert.Equal("NotSelected", (await w.Svc.GetBidComparisonAsync(Tenant, w.RfqId)).Single(r => r.Id == a.Id).SelectionDecision);
    }

    [Fact]
    public async Task PoGate_WhenOn_NeedsApprovedVendorAndSamplePerItem()
    {
        var w = await SetupAsync();
        var po = new PurchaseOrder { TenantId = Tenant, VendorId = w.VendorA, PurchaseOrderNumber = "PO-9" };

        await w.Svc.EnsurePoMayIssueAsync(po, [w.ItemId]); // default off
        await w.Settings.SetValueAsync(SettingsCatalog.VendorApprovalGateKey, "true");
        var ex = await Assert.ThrowsAsync<ConflictException>(() => w.Svc.EnsurePoMayIssueAsync(po, [w.ItemId]));
        Assert.Contains("approved evaluation", ex.Message);
        Assert.Contains("RM-001", ex.Message);

        await ApprovedVendorAsync(w, w.VendorA);
        await ApprovedSampleAsync(w, w.VendorA, 5);
        await w.Svc.EnsurePoMayIssueAsync(po, [w.ItemId]);
    }
}
