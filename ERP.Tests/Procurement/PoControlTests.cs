using ERP.Application.Core.Settings;
using ERP.Application.Procurement;
using ERP.Domain.Core;
using ERP.Domain.Procurement;
using ERP.Domain.SCM;
using ERP.Infrastructure.Database;
using ERP.Shared.DTOs.Procurement;
using ERP.Shared.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace ERP.Tests.Procurement;

/// <summary>Client audit: PO approval hierarchy, submission rules, delivery schedule, conversion, dispatch, print.</summary>
public class PoControlTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Buyer = Guid.NewGuid();
    private static readonly Guid[] Approvers = [Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()];

    private sealed record World(ERPDbContext Db, PoControlService Svc, TestCoreSettings Settings, Guid VendorId, Guid ItemId, Guid Item2Id);

    private static async Task<World> SetupAsync()
    {
        var db = TestFiscalYears.Open(new(new DbContextOptionsBuilder<ERPDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options), Tenant);
        var vendor = new Vendor { TenantId = Tenant, VendorCode = "VA", VendorName = "Alpha Chem", Email = "sales@alpha.test", ContactPerson = "Ali" };
        var item = new Item { TenantId = Tenant, ItemCode = "RM-001", ItemName = "SLES 70%" };
        var item2 = new Item { TenantId = Tenant, ItemCode = "PK-001", ItemName = "250ml bottle" };
        db.AddRange(vendor, item, item2, new Company { TenantId = Tenant, CompanyName = "Khyber Chemical" });
        await db.SaveChangesAsync();
        var settings = new TestCoreSettings();
        return new World(db, new PoControlService(db, settings), settings, vendor.Id, item.Id, item2.Id);
    }

    private static async Task<PurchaseOrder> DraftPoAsync(World w, string? type = "Unregistered", string? category = "Chemical",
        string? scheduleType = null, decimal qty = 100, Guid? itemId = null)
    {
        var po = new PurchaseOrder
        {
            TenantId = Tenant, VendorId = w.VendorId, PurchaseOrderNumber = "PO-" + Guid.NewGuid().ToString("N")[..6],
            Status = "Draft", CreatedBy = Buyer.ToString(), PoType = type, MaterialCategory = category,
            ScheduleType = scheduleType, TotalAmount = qty * 10, Currency = "PKR",
        };
        w.Db.PurchaseOrders.Add(po);
        w.Db.PurchaseOrderDetails.Add(new PurchaseOrderDetail
        {
            TenantId = Tenant, POId = po.Id, ItemId = itemId ?? w.ItemId, QuantityOrdered = qty, UnitPrice = 10, NetAmount = qty * 10,
            Specification = "Cosmetic grade", Origin = "China",
        });
        await w.Db.SaveChangesAsync();
        return po;
    }

    private static async Task<PurchaseOrder> ReloadAsync(World w, Guid id) =>
        await w.Db.PurchaseOrders.AsNoTracking().FirstAsync(p => p.Id == id);

    private static Task<PoApprovalStepDto> Approve(World w, Guid stepId, Guid user) =>
        w.Svc.DecideStepAsync(stepId, new PoApprovalDecisionDto { Decision = "Approved" }, Tenant, user);

    [Fact]
    public async Task Hierarchy_RunsInOrder_WithDistinctApprovers_ThenIssuesThePo()
    {
        var w = await SetupAsync();
        await w.Settings.SetValueAsync(SettingsCatalog.PoControlsKey, "true");
        var po = await DraftPoAsync(w);

        // With the setting on the plain approve is refused.
        await Assert.ThrowsAsync<ConflictException>(() => w.Svc.EnsureDirectApproveAllowedAsync(po));

        var steps = await w.Svc.SubmitForApprovalAsync(po.Id, Tenant, Buyer);
        Assert.Equal(6, steps.Count);
        Assert.Equal("Not Required", steps.Single(s => s.Sequence == 6).Decision); // unregistered PO
        Assert.True(steps.Single(s => s.Sequence == 1).IsCurrent);
        Assert.Equal("PendingApproval", (await ReloadAsync(w, po.Id)).Status);

        // Out of order is refused; the PO can't be edited while in approval.
        await Assert.ThrowsAsync<ConflictException>(() => Approve(w, steps.Single(s => s.Sequence == 2).Id, Approvers[0]));
        Assert.Throws<ConflictException>(() => w.Svc.EnsureEditable(w.Db.PurchaseOrders.First(p => p.Id == po.Id)));

        await Approve(w, steps.Single(s => s.Sequence == 1).Id, Buyer);               // requester confirms need
        var s2 = steps.Single(s => s.Sequence == 2).Id;
        await Assert.ThrowsAnyAsync<Exception>(() => Approve(w, s2, Buyer));           // creator can't approve level 2+
        await Approve(w, s2, Approvers[0]);
        await Assert.ThrowsAsync<ConflictException>(() => Approve(w, steps.Single(s => s.Sequence == 3).Id, Approvers[0])); // one level per person
        await Approve(w, steps.Single(s => s.Sequence == 3).Id, Approvers[1]);
        await Approve(w, steps.Single(s => s.Sequence == 4).Id, Approvers[2]);
        Assert.Equal("PendingApproval", (await ReloadAsync(w, po.Id)).Status);
        await Approve(w, steps.Single(s => s.Sequence == 5).Id, Approvers[3]);

        var issued = await ReloadAsync(w, po.Id);
        Assert.Equal("Issued", issued.Status);
        Assert.Equal("Approved", issued.ApprovalStatus);
    }

    [Fact]
    public async Task RegisteredPo_NeedsTaxStep_AndReturnStartsANewRound()
    {
        var w = await SetupAsync();
        var po = await DraftPoAsync(w, type: "Registered");
        var steps = await w.Svc.SubmitForApprovalAsync(po.Id, Tenant, Buyer);
        Assert.Equal("Pending", steps.Single(s => s.Sequence == 6).Decision);

        await Assert.ThrowsAsync<ValidationException>(() => w.Svc.DecideStepAsync(steps[0].Id,
            new PoApprovalDecisionDto { Decision = "Returned for Revision" }, Tenant, Buyer)); // reason required
        await w.Svc.DecideStepAsync(steps[0].Id,
            new PoApprovalDecisionDto { Decision = "Returned for Revision", Comments = "Quantity too high" }, Tenant, Buyer);
        var back = await ReloadAsync(w, po.Id);
        Assert.Equal("Draft", back.Status);
        Assert.Equal("Returned for Revision", back.ApprovalStatus);

        var round2 = await w.Svc.SubmitForApprovalAsync(po.Id, Tenant, Buyer);
        Assert.All(round2, s => Assert.Equal(2, s.Round));
        Assert.Equal(12, (await w.Svc.GetApprovalStepsAsync(Tenant, po.Id)).Count); // history kept

        await w.Svc.DecideStepAsync(round2[0].Id, new PoApprovalDecisionDto { Decision = "Rejected", Comments = "Not needed" }, Tenant, Buyer);
        Assert.Equal("Cancelled", (await ReloadAsync(w, po.Id)).Status);
    }

    [Fact]
    public async Task Submission_NeedsTypeAndCategory_NoMixing_AndScheduleCoverage()
    {
        var w = await SetupAsync();
        var noType = await DraftPoAsync(w, type: null, category: null);
        var ex = await Assert.ThrowsAsync<ConflictException>(() => w.Svc.SubmitForApprovalAsync(noType.Id, Tenant, Buyer));
        Assert.Contains("PO type", ex.Message);
        Assert.Contains("material category", ex.Message);

        // The bottle was sampled as packaging, so it can't go on a chemical PO.
        w.Db.SupplierSamples.Add(new SupplierSample { TenantId = Tenant, VendorId = w.VendorId, ItemId = w.Item2Id, MaterialType = "Packaging", SampleNumber = "SMP-1" });
        await w.Db.SaveChangesAsync();
        var mixed = await DraftPoAsync(w, itemId: w.Item2Id);
        ex = await Assert.ThrowsAsync<ConflictException>(() => w.Svc.SubmitForApprovalAsync(mixed.Id, Tenant, Buyer));
        Assert.Contains("PK-001", ex.Message);

        var scheduled = await DraftPoAsync(w, scheduleType: "Monthly Schedule", qty: 100);
        ex = await Assert.ThrowsAsync<ConflictException>(() => w.Svc.SubmitForApprovalAsync(scheduled.Id, Tenant, Buyer));
        Assert.Contains("delivery schedule", ex.Message);
        await w.Svc.CreateScheduleAsync(new SavePoScheduleDto { PurchaseOrderId = scheduled.Id, ItemId = w.ItemId, ScheduledDate = DateTime.UtcNow.AddDays(30), ScheduledQty = 60 }, Tenant, Buyer);
        await w.Svc.CreateScheduleAsync(new SavePoScheduleDto { PurchaseOrderId = scheduled.Id, ItemId = w.ItemId, ScheduledDate = DateTime.UtcNow.AddDays(60), ScheduledQty = 40 }, Tenant, Buyer);
        Assert.Equal(6, (await w.Svc.SubmitForApprovalAsync(scheduled.Id, Tenant, Buyer)).Count);
    }

    [Fact]
    public async Task Schedule_CannotExceedOrderedQty_AndStatusFollowsReceipts()
    {
        var w = await SetupAsync();
        var po = await DraftPoAsync(w, qty: 100);
        var first = await w.Svc.CreateScheduleAsync(new SavePoScheduleDto
            { PurchaseOrderId = po.Id, ItemId = w.ItemId, DeliveryType = "Partial", ScheduledDate = DateTime.UtcNow.AddDays(5), ScheduledQty = 70 }, Tenant, Buyer);
        Assert.Equal(1, first.LineNo);
        Assert.Equal("Planned", first.Status);
        await Assert.ThrowsAsync<ValidationException>(() => w.Svc.CreateScheduleAsync(new SavePoScheduleDto
            { PurchaseOrderId = po.Id, ItemId = w.ItemId, ScheduledDate = DateTime.UtcNow, ScheduledQty = 31 }, Tenant, Buyer));
        await Assert.ThrowsAsync<ValidationException>(() => w.Svc.CreateScheduleAsync(new SavePoScheduleDto
            { PurchaseOrderId = po.Id, ItemId = w.Item2Id, ScheduledDate = DateTime.UtcNow, ScheduledQty = 1 }, Tenant, Buyer));

        var partial = await w.Svc.UpdateScheduleAsync(first.Id, new SavePoScheduleDto
            { ItemId = w.ItemId, ScheduledDate = DateTime.UtcNow.AddDays(5), ScheduledQty = 70, ReceivedQty = 20 }, Tenant, Buyer);
        Assert.Equal("Partially Delivered", partial.Status);
        Assert.Equal(50, partial.BalanceQty);
        Assert.Equal("Delayed", PoControlService.ScheduleStatusOf(new PurchaseOrderSchedule { ScheduledDate = DateTime.UtcNow.AddDays(-2), ScheduledQty = 5 }, DateTime.UtcNow));
        Assert.Equal("Delivered", PoControlService.ScheduleStatusOf(new PurchaseOrderSchedule { ScheduledDate = DateTime.UtcNow.AddDays(-2), ScheduledQty = 5, ReceivedQty = 5 }, DateTime.UtcNow));
        await Assert.ThrowsAsync<ConflictException>(() => w.Svc.DeleteScheduleAsync(first.Id, Tenant));
    }

    [Fact]
    public async Task Conversion_OnlyFromApprovedPrOrSelectedQuote_AndIsLoggedEitherWay()
    {
        var w = await SetupAsync();
        var pr = new PurchaseRequisition { TenantId = Tenant, Status = "Submitted", RequiredByDate = DateTime.UtcNow.AddDays(20) };
        w.Db.PurchaseRequisitions.Add(pr);
        w.Db.PurchaseRequisitionDetails.Add(new PurchaseRequisitionDetail { TenantId = Tenant, PRId = pr.Id, ItemId = w.ItemId, QuantityRequested = 50, EstimatedUnitPrice = 12 });
        await w.Db.SaveChangesAsync();

        var blocked = await w.Svc.ConvertAsync(new ConvertToPoDto { SourceType = "Approved PR", PurchaseRequisitionId = pr.Id, VendorId = w.VendorId }, Tenant, Buyer);
        Assert.Equal("Blocked", blocked.Status);
        Assert.Contains("Submitted", blocked.ExceptionReason);
        Assert.Null(blocked.PurchaseOrderId);

        pr.Status = "Approved";
        await w.Db.SaveChangesAsync();
        var done = await w.Svc.ConvertAsync(new ConvertToPoDto { SourceType = "Approved PR", PurchaseRequisitionId = pr.Id, VendorId = w.VendorId, MaterialCategory = "Chemical" }, Tenant, Buyer);
        Assert.True(done.Status == "Converted", done.ExceptionReason);
        Assert.Equal(600m, done.SourceValue);
        var po = await w.Db.PurchaseOrders.AsNoTracking().FirstAsync(p => p.Id == done.PurchaseOrderId);
        Assert.Equal("Draft", po.Status);
        Assert.Equal(pr.Id, po.PurchaseRequisitionId);
        Assert.Equal("Chemical", po.MaterialCategory);
        Assert.Equal(600m, po.TotalAmount);
        Assert.Equal("ConvertedToPO", (await w.Db.PurchaseRequisitions.AsNoTracking().FirstAsync(p => p.Id == pr.Id)).Status);

        var again = await w.Svc.ConvertAsync(new ConvertToPoDto { SourceType = "PR", PurchaseRequisitionId = pr.Id, VendorId = w.VendorId }, Tenant, Buyer);
        Assert.Equal("Blocked", again.Status);

        // Selected quotation -> PO at the RFQ quantity and quoted price.
        var rfq = new RequestForQuotation { TenantId = Tenant, RFQNumber = "RFQ-9" };
        w.Db.RequestForQuotations.Add(rfq);
        w.Db.RFQDetails.Add(new RFQDetail { TenantId = Tenant, RFQId = rfq.Id, ItemId = w.ItemId, QuantityRequested = 200 });
        var quote = new SupplierSample { TenantId = Tenant, SampleNumber = "SMP-9", RfqId = rfq.Id, VendorId = w.VendorId, ItemId = w.ItemId,
            QuotedUnitPrice = 9, Currency = "PKR", Status = "Approved", SelectionDecision = null };
        w.Db.SupplierSamples.Add(quote);
        await w.Db.SaveChangesAsync();
        Assert.Equal("Blocked", (await w.Svc.ConvertAsync(new ConvertToPoDto { SourceType = "Quotation", SupplierSampleId = quote.Id }, Tenant, Buyer)).Status);
        quote.SelectionDecision = "Selected";
        await w.Db.SaveChangesAsync();
        var fromQuote = await w.Svc.ConvertAsync(new ConvertToPoDto { SourceType = "Quotation", SupplierSampleId = quote.Id }, Tenant, Buyer);
        Assert.Equal("Converted", fromQuote.Status);
        Assert.Equal(1800m, fromQuote.SourceValue);
        Assert.Equal(5, (await w.Svc.GetConversionsAsync(Tenant)).Count);
    }

    [Fact]
    public async Task Dispatch_OnlyForIssuedPo_ThenSendAndAcknowledge()
    {
        var w = await SetupAsync();
        var po = await DraftPoAsync(w);
        await Assert.ThrowsAsync<ConflictException>(() => w.Svc.CreateDispatchAsync(new SavePoDispatchDto { PurchaseOrderId = po.Id }, Tenant, Buyer));

        var tracked = await w.Db.PurchaseOrders.FirstAsync(p => p.Id == po.Id);
        tracked.Status = "Issued";
        await w.Db.SaveChangesAsync();
        var d = await w.Svc.CreateDispatchAsync(new SavePoDispatchDto { PurchaseOrderId = po.Id }, Tenant, Buyer);
        Assert.Equal("sales@alpha.test", d.VendorEmail);
        Assert.Equal("Draft", d.Status);
        await Assert.ThrowsAsync<ConflictException>(() => w.Svc.AcknowledgeDispatchAsync(d.Id, new PoAcknowledgeDto { Acknowledgement = "Acknowledged" }, Tenant, Buyer));

        var sent = await w.Svc.SendDispatchAsync(d.Id, Tenant, Buyer);
        Assert.Equal("Sent", sent.Status);
        Assert.Equal("Awaiting Acknowledgement", sent.Acknowledgement);
        var noReply = await w.Svc.AcknowledgeDispatchAsync(d.Id, new PoAcknowledgeDto { Acknowledgement = "No Response" }, Tenant, Buyer);
        Assert.Equal("Follow-up Required", noReply.Status);
        var ok = await w.Svc.AcknowledgeDispatchAsync(d.Id, new PoAcknowledgeDto { Acknowledgement = "Acknowledged", AcknowledgementRef = "Email 12/20" }, Tenant, Buyer);
        Assert.Equal("Acknowledged", ok.Status);
        await Assert.ThrowsAsync<ConflictException>(() => w.Svc.DeleteDispatchAsync(d.Id, Tenant));
    }

    [Fact]
    public async Task Print_UsesTheChemicalLayout_WithClientTerms()
    {
        var w = await SetupAsync();
        var po = await DraftPoAsync(w, category: "Chemical");
        var (title, lines) = await w.Svc.BuildPrintAsync(po.Id, Tenant);
        Assert.Equal("Purchase Order - Chemical", title);
        Assert.Contains(lines, l => l.Contains("COA, SDS and TDS"));
        Assert.Contains(lines, l => l.Contains("Origin: China"));
        Assert.Contains(lines, l => l.Contains("Technical / QA Approval"));

        var pack = await DraftPoAsync(w, category: "Packaging", itemId: w.Item2Id);
        var (packTitle, packLines) = await w.Svc.BuildPrintAsync(pack.Id, Tenant);
        Assert.Equal("Purchase Order - Packaging", packTitle);
        Assert.Contains(packLines, l => l.Contains("artwork"));
        Assert.DoesNotContain(packLines, l => l.Contains("Technical / QA Approval"));
    }
}
