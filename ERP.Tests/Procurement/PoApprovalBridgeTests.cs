using ERP.Application.Core;
using ERP.Application.Core.Settings;
using ERP.Application.Procurement;
using ERP.Domain.Core;
using ERP.Domain.Procurement;
using ERP.Domain.SCM;
using ERP.Infrastructure.Database;
using ERP.Shared.DTOs.Core;
using ERP.Shared.DTOs.Procurement;
using ERP.Shared.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace ERP.Tests.Procurement;

/// <summary>The client's PO approval hierarchy mirrored into the central approval inbox (QAAE bridge).</summary>
public class PoApprovalBridgeTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Buyer = Guid.NewGuid();
    private static readonly Guid[] Approvers = [Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()];

    private sealed class Provider : IServiceProvider
    {
        public IPoControlService? Svc;
        public object? GetService(Type t) => t == typeof(IPoControlService) ? Svc : null;
    }

    private static async Task<(ERPDbContext db, PoControlService svc, ApprovalEngine engine, PurchaseOrder po)> SetupAsync(string poType = "Unregistered")
    {
        var db = TestFiscalYears.Open(new(new DbContextOptionsBuilder<ERPDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options), Tenant);
        var vendor = new Vendor { TenantId = Tenant, VendorCode = "VA", VendorName = "Alpha Chem", Email = "sales@alpha.test", ContactPerson = "Ali" };
        var item = new Item { TenantId = Tenant, ItemCode = "RM-001", ItemName = "SLES 70%" };
        db.AddRange(vendor, item, new Company { TenantId = Tenant, CompanyName = "Khyber Chemical" });
        var po = new PurchaseOrder
        {
            TenantId = Tenant, VendorId = vendor.Id, PurchaseOrderNumber = "PO-" + Guid.NewGuid().ToString("N")[..6],
            Status = "Draft", CreatedBy = Buyer.ToString(), PoType = poType, MaterialCategory = "Chemical", TotalAmount = 1000, Currency = "PKR",
        };
        db.PurchaseOrders.Add(po);
        db.PurchaseOrderDetails.Add(new PurchaseOrderDetail
        {
            TenantId = Tenant, POId = po.Id, ItemId = item.Id, QuantityOrdered = 100, UnitPrice = 10, NetAmount = 1000,
            Specification = "Cosmetic grade", Origin = "China",
        });
        await db.SaveChangesAsync();

        var provider = new Provider();
        var engine = new ApprovalEngine(db, new IApprovalCompletionHandler[] { new PoApprovalBridge(provider, db) });
        var svc = new PoControlService(db, new TestCoreSettings(), null, engine);
        provider.Svc = svc;
        return (db, svc, engine, po);
    }

    private static Task<ApprovalRequestDto?> RequestAsync(ApprovalEngine e, Guid poId) =>
        e.GetLatestForDocumentAsync(PoControlService.PoDocType, poId, Tenant);

    private static Task<ApprovalRequestDto> DecideInInboxAsync(ApprovalEngine e, Guid reqId, Guid user, string decision = "Approve", string? comments = null) =>
        e.DecideAsync(reqId, new ApprovalDecisionDto { Decision = decision, Comments = comments }, Tenant, user);

    [Fact]
    public async Task Submitting_Lists_The_Po_In_The_Inbox_With_Its_Applicable_Steps()
    {
        var (_, svc, engine, po) = await SetupAsync();
        await svc.SubmitForApprovalAsync(po.Id, Tenant, Buyer);

        var req = await RequestAsync(engine, po.Id);
        Assert.Equal("Pending", req!.Status);
        Assert.Equal(1000, req.Amount);
        Assert.Equal(5, req.Steps.Count); // unregistered PO: tax step not required
        Assert.Contains(req.Id, (await engine.InboxAsync(Tenant, Approvers[0])).Select(r => r.Id));
        Assert.DoesNotContain(req.Id, (await engine.InboxAsync(Tenant, Buyer)).Select(r => r.Id));
    }

    [Fact]
    public async Task Inbox_Decisions_Walk_The_Po_Hierarchy_And_Issue_It()
    {
        var (db, svc, engine, po) = await SetupAsync();
        await svc.SubmitForApprovalAsync(po.Id, Tenant, Buyer);
        var reqId = (await RequestAsync(engine, po.Id))!.Id;

        // Step 1 (requesting department) decided on the PO screen, the rest from the inbox.
        var step1 = (await svc.GetApprovalStepsAsync(Tenant, po.Id)).Single(s => s.Sequence == 1);
        await svc.DecideStepAsync(step1.Id, new PoApprovalDecisionDto { Decision = "Approved" }, Tenant, Buyer);
        Assert.Equal(1, (await engine.GetAsync(reqId, Tenant))!.CurrentStepIndex);

        for (var i = 0; i < 3; i++) await DecideInInboxAsync(engine, reqId, Approvers[i]);
        // The PO's own rule still applies: one person can't decide two levels.
        await Assert.ThrowsAsync<ConflictException>(() => DecideInInboxAsync(engine, reqId, Approvers[0]));
        var last = await DecideInInboxAsync(engine, reqId, Approvers[3]);

        Assert.Equal("Approved", last.Status);
        var issued = await db.PurchaseOrders.AsNoTracking().FirstAsync(p => p.Id == po.Id);
        Assert.Equal("Issued", issued.Status);
        Assert.All((await svc.GetApprovalStepsAsync(Tenant, po.Id)).Where(s => s.Sequence <= 5), s => Assert.Equal("Approved", s.Decision));
    }

    [Fact]
    public async Task Return_From_Inbox_Sends_Po_To_Draft_And_Resubmit_Reopens_The_Request()
    {
        var (db, svc, engine, po) = await SetupAsync("Registered");
        await svc.SubmitForApprovalAsync(po.Id, Tenant, Buyer);
        var reqId = (await RequestAsync(engine, po.Id))!.Id;
        Assert.Equal(6, (await engine.GetAsync(reqId, Tenant))!.Steps.Count);

        var returned = await DecideInInboxAsync(engine, reqId, Approvers[0], "Return", "Wrong spec");
        Assert.Equal("Returned", returned.Status);
        Assert.Equal("Draft", (await db.PurchaseOrders.AsNoTracking().FirstAsync(p => p.Id == po.Id)).Status);
        await Assert.ThrowsAsync<ConflictException>(() =>
            engine.ResubmitAsync(reqId, new ResubmitApprovalDto(), Tenant, Buyer)); // resubmitted from the PO itself

        await svc.SubmitForApprovalAsync(po.Id, Tenant, Buyer);
        var again = await engine.GetAsync(reqId, Tenant);
        Assert.Equal("Pending", again!.Status);
        Assert.Equal(0, again.CurrentStepIndex);
    }

    [Fact]
    public async Task Reject_Needs_Comments_And_Cancels_The_Po()
    {
        var (db, svc, engine, po) = await SetupAsync();
        await svc.SubmitForApprovalAsync(po.Id, Tenant, Buyer);
        var reqId = (await RequestAsync(engine, po.Id))!.Id;
        await Assert.ThrowsAsync<ValidationException>(() => DecideInInboxAsync(engine, reqId, Approvers[0], "Reject"));
        Assert.Equal("Rejected", (await DecideInInboxAsync(engine, reqId, Approvers[0], "Reject", "Over budget")).Status);
        Assert.Equal("Cancelled", (await db.PurchaseOrders.AsNoTracking().FirstAsync(p => p.Id == po.Id)).Status);
    }

    [Fact]
    public async Task Po_Workflow_Cannot_Be_Configured_In_The_Engine()
    {
        var (_, _, engine, _) = await SetupAsync();
        await Assert.ThrowsAsync<ValidationException>(() => engine.SaveWorkflowAsync(null, new SaveApprovalWorkflowDto
        {
            DocumentType = PoControlService.PoDocType, Name = "PO",
            Steps = { new ApprovalStepDto { Sequence = 1, Name = "X", ApproverType = "Role", ApproverRole = "HR" } }
        }, Tenant, Buyer));
    }
}
