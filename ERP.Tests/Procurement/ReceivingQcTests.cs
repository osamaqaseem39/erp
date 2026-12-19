using ERP.Application.Core.Settings;
using ERP.Application.Procurement;
using ERP.Domain.Procurement;
using ERP.Domain.SCM;
using ERP.Infrastructure.Database;
using ERP.Shared.DTOs.Procurement;
using ERP.Shared.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace ERP.Tests.Procurement;

/// <summary>Client audit: gate pass -> arrival -> quarantine -> incoming QC -> QA release -> GRN, and its controls.</summary>
public class ReceivingQcTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid User = Guid.NewGuid();

    private sealed record World(ERPDbContext Db, ReceivingQcService Svc, TestCoreSettings Settings, Guid PoId, Guid ItemId, Guid WarehouseId);

    private static async Task<World> SetupAsync(string category = "Chemical")
    {
        var db = TestFiscalYears.Open(new(new DbContextOptionsBuilder<ERPDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options), Tenant);
        var vendor = new Vendor { TenantId = Tenant, VendorCode = "V1", VendorName = "Acme Chem" };
        var item = new Item { TenantId = Tenant, ItemCode = "RM-001", ItemName = "SLES 70%" };
        var wh = new Warehouse { TenantId = Tenant, WarehouseName = "Main" };
        var po = new PurchaseOrder { TenantId = Tenant, VendorId = vendor.Id, PurchaseOrderNumber = "PO-1", Status = "Issued" };
        db.AddRange(vendor, item, wh, po,
            new PurchaseOrderDetail { TenantId = Tenant, POId = po.Id, ItemId = item.Id, QuantityOrdered = 100, UnitPrice = 5 });
        await db.SaveChangesAsync();
        var settings = new TestCoreSettings();
        var svc = new ReceivingQcService(db, settings);
        await svc.SeedQcParametersAsync(Tenant, User);
        return new World(db, svc, settings, po.Id, item.Id, wh.Id);
    }

    private static async Task<QuarantineReceiptDto> QuarantinedLotAsync(World w, decimal delivered = 90)
    {
        var gp = await w.Svc.CreateGatePassAsync(new SaveInwardGatePassDto
        {
            PurchaseOrderId = w.PoId, VehicleNumber = "LES-1234", DriverName = "Ali",
        }, Tenant, User);
        Assert.Equal(100, gp.Lines.Single().PoQty);

        var arrived = await w.Svc.RecordArrivalAsync(gp.Id, new RecordArrivalDto
        {
            Lines = [new ArrivalLineDto { LineId = gp.Lines[0].Id, DeliveredQty = delivered }],
        }, Tenant, User);
        Assert.Equal(100 - delivered, arrived.Lines[0].ShortQty);

        var lots = await w.Svc.SendToQuarantineAsync(gp.Id, new SendToQuarantineDto
        {
            QuarantineLocation = "Q-01",
            Lines = [new QuarantineLineInputDto { LineId = gp.Lines[0].Id, BatchLotNumber = "B-77" }],
        }, Tenant, User);
        return lots.Single();
    }

    private static async Task PassAllAsync(World w, IncomingInspectionDto insp, bool docs = true) =>
        await w.Svc.UpdateInspectionAsync(insp.Id, new UpdateIncomingInspectionDto
        {
            DocumentsVerified = docs,
            Lines = insp.Lines.Select(l => new SaveIncomingInspectionLineDto
            {
                QcParameterId = l.QcParameterId, Parameter = l.Parameter, SpecLimit = l.SpecLimit,
                Criticality = l.Criticality, Result = "OK", Passed = true,
            }).ToList(),
        }, Tenant, User);

    [Fact]
    public async Task HappyPath_ReleaseRaisesDraftGrnForApprovedQty()
    {
        var w = await SetupAsync();
        var lot = await QuarantinedLotAsync(w);
        Assert.Equal(90, lot.ReceivedQty);

        var insp = await w.Svc.CreateInspectionAsync(new CreateIncomingInspectionDto { QuarantineReceiptId = lot.Id }, Tenant, User);
        Assert.Equal("Chemical", insp.MaterialType);
        Assert.NotEmpty(insp.Lines); // prefilled from the parameter library
        await PassAllAsync(w, insp);
        await w.Svc.DecideInspectionAsync(insp.Id, new InspectionDecisionDto { Decision = "Approved", ReleasedQty = 85 }, Tenant, User);

        var released = await w.Svc.ReleaseAsync(lot.Id, new ReleaseQuarantineDto { WarehouseId = w.WarehouseId }, Tenant, User);
        Assert.Equal("Released", released.Status);
        Assert.Equal(5, released.RejectedQty);

        var grn = await w.Db.GoodsReceiptNotes.Include(g => g.Details).SingleAsync();
        Assert.Equal("Draft", grn.Status);
        Assert.Equal(lot.Id, grn.QuarantineReceiptId);
        Assert.Equal(85, grn.Details.Single().QuantityReceived);
        Assert.Equal(5, grn.Details.Single().UnitPrice);
        await w.Svc.EnsureGrnMayPostAsync(grn); // allowed even with the gate on
    }

    [Fact]
    public async Task Approve_Blocked_WhenCriticalFailsOrChemicalDocsNotVerified()
    {
        var w = await SetupAsync();
        var lot = await QuarantinedLotAsync(w);
        var insp = await w.Svc.CreateInspectionAsync(new CreateIncomingInspectionDto { QuarantineReceiptId = lot.Id }, Tenant, User);

        // untested
        await Assert.ThrowsAsync<ValidationException>(() =>
            w.Svc.DecideInspectionAsync(insp.Id, new InspectionDecisionDto { Decision = "Approved" }, Tenant, User));

        // all passed but COA/SDS/TDS not verified
        await PassAllAsync(w, insp, docs: false);
        await Assert.ThrowsAsync<ValidationException>(() =>
            w.Svc.DecideInspectionAsync(insp.Id, new InspectionDecisionDto { Decision = "Approved" }, Tenant, User));

        // a critical parameter failed
        var current = await w.Svc.GetInspectionAsync(insp.Id, Tenant);
        await w.Svc.UpdateInspectionAsync(insp.Id, new UpdateIncomingInspectionDto
        {
            DocumentsVerified = true,
            Lines = current.Lines.Select(l => new SaveIncomingInspectionLineDto
            {
                Parameter = l.Parameter, Criticality = l.Criticality, Passed = l.Criticality != "Critical",
            }).ToList(),
        }, Tenant, User);
        await Assert.ThrowsAsync<ValidationException>(() =>
            w.Svc.DecideInspectionAsync(insp.Id, new InspectionDecisionDto { Decision = "Approved" }, Tenant, User));

        // rejected lots can't be released
        await w.Svc.DecideInspectionAsync(insp.Id, new InspectionDecisionDto { Decision = "Rejected" }, Tenant, User);
        await Assert.ThrowsAsync<ConflictException>(() =>
            w.Svc.ReleaseAsync(lot.Id, new ReleaseQuarantineDto { WarehouseId = w.WarehouseId }, Tenant, User));
    }

    [Fact]
    public async Task OutcomeColumn_DrivesPassed_AndKeepsParameterLinks()
    {
        var w = await SetupAsync();
        var lot = await QuarantinedLotAsync(w);
        var insp = await w.Svc.CreateInspectionAsync(new CreateIncomingInspectionDto { QuarantineReceiptId = lot.Id }, Tenant, User);
        var updated = await w.Svc.UpdateInspectionAsync(insp.Id, new UpdateIncomingInspectionDto
        {
            DocumentsVerified = true,
            // as a grid sends it back: no ids, outcome as text
            Lines = insp.Lines.Select(l => new SaveIncomingInspectionLineDto { Parameter = l.Parameter, Criticality = l.Criticality, Outcome = "Pass" }).ToList(),
        }, Tenant, User);
        Assert.All(updated.Lines, l => { Assert.True(l.Passed); Assert.Equal("Pass", l.Outcome); Assert.NotNull(l.QcParameterId); });
        var done = await w.Svc.DecideInspectionAsync(insp.Id, new InspectionDecisionDto { Decision = "Approved" }, Tenant, User);
        Assert.Equal(90, done.ReleasedQty);
    }

    [Fact]
    public async Task Release_Blocked_BeforeQcDecision()
    {
        var w = await SetupAsync();
        var lot = await QuarantinedLotAsync(w);
        await Assert.ThrowsAsync<ConflictException>(() =>
            w.Svc.ReleaseAsync(lot.Id, new ReleaseQuarantineDto { WarehouseId = w.WarehouseId }, Tenant, User));
    }

    [Fact]
    public async Task QcGate_OnlyBlocksManualGrns_WhenSettingOn()
    {
        var w = await SetupAsync();
        var manual = new GoodsReceiptNote { TenantId = Tenant, POId = w.PoId };

        await w.Svc.EnsureGrnMayPostAsync(manual); // default off: SMB-safe
        await w.Settings.SetValueAsync(SettingsCatalog.IncomingQcGateKey, "true");
        await Assert.ThrowsAsync<ConflictException>(() => w.Svc.EnsureGrnMayPostAsync(manual));
        Assert.Equal("false", SettingsCatalog.Find(SettingsCatalog.IncomingQcGateKey)!.Default);
    }

    [Fact]
    public async Task GatePass_RequiresIssuedPo_AndPoItems()
    {
        var w = await SetupAsync();
        await Assert.ThrowsAsync<ValidationException>(() => w.Svc.CreateGatePassAsync(
            new SaveInwardGatePassDto { VehicleNumber = "X", DriverName = "Y" }, Tenant, User));
        await Assert.ThrowsAsync<ValidationException>(() => w.Svc.CreateGatePassAsync(new SaveInwardGatePassDto
        {
            PurchaseOrderId = w.PoId, VehicleNumber = "X", DriverName = "Y",
            Lines = [new SaveInwardGatePassLineDto { ItemId = Guid.NewGuid(), DeclaredQty = 1 }],
        }, Tenant, User));
    }

    [Fact]
    public async Task SeedDefaults_IsIdempotent_AndCoversBothTypes()
    {
        var w = await SetupAsync();
        Assert.Equal(0, await w.Svc.SeedQcParametersAsync(Tenant, User));
        var all = await w.Svc.GetQcParametersAsync(Tenant, null);
        Assert.Equal(18, all.Count(p => p.MaterialType == "Packaging"));
        Assert.Contains(all, p => p.MaterialType == "Chemical");
    }

    [Fact]
    public async Task Release_OpensWarehouseTransfer_WarehouseConfirms_ThenGrnMayPost()
    {
        var w = await SetupAsync();
        var bin = new WarehouseLocation { TenantId = Tenant, WarehouseId = w.WarehouseId, Code = "R1-B2", Name = "Rack 1 bin 2" };
        var otherBin = new WarehouseLocation { TenantId = Tenant, WarehouseId = Guid.NewGuid(), Code = "X", Name = "Elsewhere" };
        w.Db.AddRange(bin, otherBin);
        await w.Db.SaveChangesAsync();
        var lot = await QuarantinedLotAsync(w);
        var insp = await w.Svc.CreateInspectionAsync(new CreateIncomingInspectionDto { QuarantineReceiptId = lot.Id }, Tenant, User);
        await PassAllAsync(w, insp);
        await w.Svc.DecideInspectionAsync(insp.Id, new InspectionDecisionDto { Decision = "Approved", ReleasedQty = 85 }, Tenant, User);
        await w.Svc.ReleaseAsync(lot.Id, new ReleaseQuarantineDto { WarehouseId = w.WarehouseId, IssuedBy = "Storekeeper Q" }, Tenant, User);

        var t = (await w.Svc.GetPutawaysAsync(Tenant, "Pending")).Single();
        Assert.StartsWith("WT", t.TransferNumber);
        Assert.Equal((lot.QuarantineNumber, "PO-1", "RM-001", "SLES 70%", "Chemical"), (t.QuarantineNumber, t.PurchaseOrderNumber, t.ItemCode, t.MaterialDescription, t.MaterialCategory));
        Assert.Equal((85m, 5m), (t.ApprovedQty, t.RejectedQty));
        Assert.Contains(insp.InspectionNumber, t.QcDecisionRef);
        Assert.Equal(("Main", "Storekeeper Q", "B-77"), (t.DestinationWarehouseName, t.IssuedBy, t.BatchLotNumber));
        Assert.NotNull(t.GrnNumber);
        Assert.Null(t.StockLedgerRef);

        // Gate on: the GRN waits for the warehouse to confirm the putaway.
        await w.Settings.SetValueAsync(SettingsCatalog.IncomingQcGateKey, "true");
        var grn = await w.Db.GoodsReceiptNotes.SingleAsync();
        await Assert.ThrowsAsync<ConflictException>(() => w.Svc.EnsureGrnMayPostAsync(grn));

        var keeper = Guid.NewGuid();
        await Assert.ThrowsAsync<ForbiddenException>(() => w.Svc.ConfirmPutawayAsync(t.Id, new ConfirmPutawayDto(), Tenant, User)); // issuer
        await Assert.ThrowsAsync<ValidationException>(() => w.Svc.ConfirmPutawayAsync(t.Id, new ConfirmPutawayDto { WarehouseLocationId = otherBin.Id }, Tenant, keeper));
        var done = await w.Svc.ConfirmPutawayAsync(t.Id, new ConfirmPutawayDto { ReceivedBy = "WH Ahmed", WarehouseLocationId = bin.Id }, Tenant, keeper);
        Assert.Equal(("Put Away", "WH Ahmed", "R1-B2"), (done.PutawayStatus, done.ReceivedBy, done.BinLocation));
        Assert.NotNull(done.TransferDate);
        Assert.Equal(bin.Id, (await w.Db.QuarantineReceipts.SingleAsync()).DestinationLocationId);
        await Assert.ThrowsAsync<ConflictException>(() => w.Svc.ConfirmPutawayAsync(t.Id, new ConfirmPutawayDto(), Tenant, keeper));

        await w.Svc.EnsureGrnMayPostAsync(grn); // now allowed
        grn.Status = "Posted";
        await w.Db.SaveChangesAsync();
        Assert.Equal($"GRN {grn.GRNNumber}", (await w.Svc.GetPutawayAsync(t.Id, Tenant)).StockLedgerRef);

        // One transfer per lot; only released lots.
        await Assert.ThrowsAsync<ConflictException>(() => w.Svc.CreatePutawayAsync(new CreateWarehousePutawayDto { QuarantineReceiptId = lot.Id }, Tenant, User));
        var lot2 = await QuarantinedLotAsync(w);
        await Assert.ThrowsAsync<ConflictException>(() => w.Svc.CreatePutawayAsync(new CreateWarehousePutawayDto { QuarantineReceiptId = lot2.Id }, Tenant, User));
    }
}
