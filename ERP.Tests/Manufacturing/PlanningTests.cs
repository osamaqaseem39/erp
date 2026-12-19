using System.Reflection;
using ERP.Application.Interfaces.Procurement;
using ERP.Application.Manufacturing;
using ERP.Domain.Manufacturing;
using ERP.Domain.Procurement;
using ERP.Domain.SCM;
using ERP.Domain.Sales;
using ERP.Infrastructure.Database;
using ERP.Shared.DTOs.Manufacturing;
using ERP.Shared.DTOs.Procurement;
using ERP.Shared.Exceptions;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ERP.Tests.Manufacturing;

/// <summary>Client audit forms 1-3: sales forecast -> demand forecast -> production plan -> materials -> PR.</summary>
public class PlanningTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Sales = Guid.NewGuid();
    private static readonly Guid Planner = Guid.NewGuid();
    private static readonly Guid Manager = Guid.NewGuid();
    private static readonly DateTime Start = new(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>Records CreateAsync calls of the purchase requisition service; everything else throws.</summary>
    public class FakeRequisitions : DispatchProxy
    {
        public List<CreatePurchaseRequisitionDto> Created { get; } = new();
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method?.Name == nameof(IPurchaseRequisitionService.CreateAsync) && args?[0] is CreatePurchaseRequisitionDto dto)
            {
                Created.Add(dto);
                return Task.FromResult(Guid.NewGuid());
            }
            throw new NotImplementedException(method?.Name);
        }
    }

    private sealed record World(ERPDbContext Db, PlanningService Svc, FakeRequisitions Prs, Item Fg, Item Rm, Item Pk);

    private static async Task<World> SetupAsync()
    {
        var db = TestFiscalYears.Open(new(new DbContextOptionsBuilder<ERPDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options), Tenant);
        var cat = new ItemCategory { TenantId = Tenant, CategoryCode = "FG", CategoryName = "Shampoo", Name = "Shampoo" };
        var uom = new UnitOfMeasure { TenantId = Tenant, UnitCode = "PCS", UnitName = "Pieces", Name = "Pieces" };
        Item NewItem(string code, decimal reorder = 0) => new()
        {
            TenantId = Tenant, ItemCode = code, ItemName = code, CategoryId = cat.Id, UnitOfMeasureId = uom.Id, ItemType = "Stock", ReorderLevel = reorder,
        };
        var fg = NewItem("FG-SH-250", reorder: 50);
        var rm = NewItem("RM-SLES");
        var pk = NewItem("PK-BOTTLE");
        db.AddRange(cat, uom, fg, rm, pk);
        var bom = new BillOfMaterial { TenantId = Tenant, BomNumber = "BOM-1", Name = "Shampoo", FinishedGoodItemId = fg.Id, Version = "1", Status = "Active", IsDefault = true };
        db.BillOfMaterials.Add(bom);
        db.BillOfMaterialLines.AddRange(
            new BillOfMaterialLine { TenantId = Tenant, BillOfMaterialId = bom.Id, LineNumber = 1, ComponentItemId = rm.Id, QuantityPer = 0.5m, ScrapPercent = 10 },
            new BillOfMaterialLine { TenantId = Tenant, BillOfMaterialId = bom.Id, LineNumber = 2, ComponentItemId = pk.Id, QuantityPer = 1 });
        // Stock: FG 100, RM 40; open PO for 30 bottles (50 ordered, 20 received).
        db.StockBalances.AddRange(
            new StockBalance { TenantId = Tenant, ItemId = fg.Id, WarehouseId = Guid.NewGuid(), CurrentQuantity = 100 },
            new StockBalance { TenantId = Tenant, ItemId = rm.Id, WarehouseId = Guid.NewGuid(), CurrentQuantity = 40 });
        var po = new PurchaseOrder { TenantId = Tenant, PurchaseOrderNumber = "PO-1", Status = "Issued", VendorId = Guid.NewGuid() };
        db.PurchaseOrders.Add(po);
        db.PurchaseOrderDetails.Add(new PurchaseOrderDetail { TenantId = Tenant, POId = po.Id, ItemId = pk.Id, QuantityOrdered = 50, ReceivedQuantity = 20, CreatedBy = "x" });
        await db.SaveChangesAsync();
        var prs = DispatchProxy.Create<IPurchaseRequisitionService, FakeRequisitions>();
        return new World(db, new PlanningService(db, prs), (FakeRequisitions)(object)prs, fg, rm, pk);
    }

    [Fact]
    public async Task SalesForecast_Workflow_SubmitApprove_NotByPreparer_AndLocks()
    {
        var w = await SetupAsync();
        var sf = await w.Svc.CreateSalesForecastAsync(new SaveSalesForecastDto
        {
            StartMonth = Start.AddDays(14), Owner = "Sales head",
            Lines = [new SalesForecastLineDto { ItemId = w.Fg.Id, Month1 = 1000, Month2 = 1100, Month3 = 1200 }],
        }, Tenant, Sales);
        Assert.StartsWith("SF", sf.ForecastNumber);
        Assert.Equal(Start, sf.StartMonth);              // normalized to the 1st
        Assert.Equal("PCS", sf.Lines.Single().Uom);       // from the item
        Assert.Equal(3300, sf.TotalQty);

        await Assert.ThrowsAsync<ConflictException>(() => w.Svc.DecideSalesForecastAsync(sf.Id, new PlanDecisionDto(), Tenant, Manager)); // not submitted
        await w.Svc.SubmitSalesForecastAsync(sf.Id, Tenant, Sales);
        await Assert.ThrowsAsync<ConflictException>(() => w.Svc.UpdateSalesForecastAsync(sf.Id, new SaveSalesForecastDto { Owner = "x" }, Tenant, Sales));
        await Assert.ThrowsAsync<ForbiddenException>(() => w.Svc.DecideSalesForecastAsync(sf.Id, new PlanDecisionDto(), Tenant, Sales));
        await Assert.ThrowsAsync<ValidationException>(() => w.Svc.DecideSalesForecastAsync(sf.Id, new PlanDecisionDto { Decision = "Return" }, Tenant, Manager));

        var returned = await w.Svc.DecideSalesForecastAsync(sf.Id, new PlanDecisionDto { Decision = "Return", Comments = "Check Feb" }, Tenant, Manager);
        Assert.Equal("Returned", returned.Status);
        await w.Svc.UpdateSalesForecastAsync(sf.Id, new SaveSalesForecastDto { Owner = "Sales head 2" }, Tenant, Sales); // editable again
        await w.Svc.SubmitSalesForecastAsync(sf.Id, Tenant, Sales);
        Assert.Equal("Approved", (await w.Svc.DecideSalesForecastAsync(sf.Id, new PlanDecisionDto(), Tenant, Manager)).Status);
    }

    [Fact]
    public async Task SalesForecast_RejectsDuplicateItemsAndNegatives()
    {
        var w = await SetupAsync();
        await Assert.ThrowsAsync<ValidationException>(() => w.Svc.CreateSalesForecastAsync(new SaveSalesForecastDto
        {
            Lines = [new SalesForecastLineDto { ItemId = w.Fg.Id, Month1 = 1 }, new SalesForecastLineDto { ItemId = w.Fg.Id, Month1 = 2 }],
        }, Tenant, Sales));
        await Assert.ThrowsAsync<ValidationException>(() => w.Svc.CreateSalesForecastAsync(new SaveSalesForecastDto
        {
            Lines = [new SalesForecastLineDto { ItemId = w.Fg.Id, Month1 = -1 }],
        }, Tenant, Sales));
        await Assert.ThrowsAsync<ValidationException>(() => w.Svc.CreateSalesForecastAsync(new SaveSalesForecastDto
        {
            Lines = [new SalesForecastLineDto { ItemId = Guid.NewGuid(), Month1 = 1 }],
        }, Tenant, Sales));
    }

    [Fact]
    public async Task DemandForecast_FromApprovedSalesForecast_AppliesGrowth()
    {
        var w = await SetupAsync();
        var sf = await w.Svc.CreateSalesForecastAsync(new SaveSalesForecastDto
        {
            StartMonth = Start, Lines = [new SalesForecastLineDto { ItemId = w.Fg.Id, Month1 = 1000, Month2 = 1000, Month3 = 2000 }],
        }, Tenant, Sales);
        var gen = new GenerateDemandForecastDto { ForecastMethod = "Sales Forecast", SalesForecastId = sf.Id, GrowthPercent = 10, Planner = "PPC" };
        await Assert.ThrowsAsync<ConflictException>(() => w.Svc.GenerateDemandForecastAsync(gen, Tenant, Planner)); // not approved
        await w.Svc.SubmitSalesForecastAsync(sf.Id, Tenant, Sales);
        await w.Svc.DecideSalesForecastAsync(sf.Id, new PlanDecisionDto(), Tenant, Manager);

        var df = await w.Svc.GenerateDemandForecastAsync(gen, Tenant, Planner);
        var l = df.Lines.Single();
        Assert.Equal((1100m, 1100m, 2200m), (l.Month1, l.Month2, l.Month3));
        Assert.Equal("Shampoo", l.SubCategory);
        Assert.Equal(sf.ForecastNumber, df.SalesForecastNumber);
        Assert.Equal(Start, df.StartMonth);
        await Assert.ThrowsAsync<ConflictException>(() => w.Svc.DeleteSalesForecastAsync(sf.Id, Tenant)); // approved & used
    }

    [Fact]
    public async Task DemandForecast_FromSalesHistory_AveragesPostedInvoices()
    {
        var w = await SetupAsync();
        void Inv(DateTime date, string status, decimal qty)
        {
            var inv = new SalesInvoice { TenantId = Tenant, InvoiceNumber = "SI-" + Guid.NewGuid(), InvoiceDate = date, DueDate = date, Status = status, CustomerId = Guid.NewGuid() };
            w.Db.SalesInvoices.Add(inv);
            w.Db.SalesInvoiceLines.Add(new SalesInvoiceLine { TenantId = Tenant, SalesInvoiceId = inv.Id, ItemId = w.Fg.Id, Description = "x", Quantity = qty });
        }
        Inv(Start.AddMonths(-1), "Posted", 300);
        Inv(Start.AddMonths(-2), "Posted", 200);
        Inv(Start.AddMonths(-3), "Paid", 100);
        Inv(Start.AddMonths(-2), "Draft", 9999);   // ignored
        Inv(Start.AddMonths(-4), "Posted", 9999);  // outside the window
        await w.Db.SaveChangesAsync();

        var df = await w.Svc.GenerateDemandForecastAsync(new GenerateDemandForecastDto
        {
            ForecastMethod = "Sales History", StartMonth = Start, HistoryMonths = 3, GrowthPercent = 10,
        }, Tenant, Planner);
        var l = df.Lines.Single();
        Assert.Equal(200m, l.BaseMonthSales);
        Assert.Equal((220m, 242m, 266.2m), (l.Month1, l.Month2, l.Month3));
        Assert.Equal("Sales History", df.ForecastMethod);

        await Assert.ThrowsAsync<ConflictException>(() => w.Svc.GenerateDemandForecastAsync(new GenerateDemandForecastDto
        {
            ForecastMethod = "Sales History", StartMonth = Start.AddYears(5),
        }, Tenant, Planner));
    }

    [Fact]
    public async Task ManualDemandLine_ComputesMonthsFromBaseAndGrowth()
    {
        var w = await SetupAsync();
        var df = await w.Svc.CreateDemandForecastAsync(new SaveDemandForecastDto
        {
            StartMonth = Start, Lines = [new DemandForecastLineDto { ItemId = w.Fg.Id, BaseMonthSales = 100, GrowthPercent = 0 }],
        }, Tenant, Planner);
        Assert.Equal((100m, 100m, 100m), (df.Lines[0].Month1, df.Lines[0].Month2, df.Lines[0].Month3));
        Assert.Equal("Manual", df.ForecastMethod);
    }

    [Fact]
    public void Recalculate_NetProduction_CarriesClosingForward()
    {
        var l = new ProductionPlanLine
        {
            OpeningStock = 100,
            Month1Demand = 300, Month1TargetClosing = 50,   // 300 + 50 - 100 = 250, closing 50
            Month2Demand = 20, Month2TargetClosing = 10,    // 20 + 10 - 50 = -20 -> 0, closing 30
            Month3Demand = 100, Month3TargetClosing = 50,   // 100 + 50 - 30 = 120
        };
        PlanningService.Recalculate(l);
        Assert.Equal((250m, 0m, 120m), (l.Month1NetProduction, l.Month2NetProduction, l.Month3NetProduction));
    }

    private static async Task<ProductionPlanDto> ApprovedPlanAsync(World w, decimal? cover = null)
    {
        var df = await w.Svc.CreateDemandForecastAsync(new SaveDemandForecastDto
        {
            StartMonth = Start, Lines = [new DemandForecastLineDto { ItemId = w.Fg.Id, Month1 = 300, Month2 = 200, Month3 = 100 }],
        }, Tenant, Planner);
        await Assert.ThrowsAsync<ConflictException>(() => w.Svc.GenerateProductionPlanAsync(new GenerateProductionPlanDto { DemandForecastId = df.Id }, Tenant, Planner));
        await w.Svc.SubmitDemandForecastAsync(df.Id, Tenant, Planner);
        await w.Svc.DecideDemandForecastAsync(df.Id, new PlanDecisionDto(), Tenant, Manager);
        var plan = await w.Svc.GenerateProductionPlanAsync(new GenerateProductionPlanDto { DemandForecastId = df.Id, CoverMonths = cover }, Tenant, Planner);
        await w.Svc.SubmitProductionPlanAsync(plan.Id, Tenant, Planner);
        return await w.Svc.DecideProductionPlanAsync(plan.Id, new PlanDecisionDto(), Tenant, Manager);
    }

    [Fact]
    public async Task ProductionPlan_FromDemand_UsesStockAndReorderLevel()
    {
        var w = await SetupAsync();
        var plan = await ApprovedPlanAsync(w);
        var l = plan.Lines.Single();
        Assert.Equal(100, l.OpeningStock);                      // stock balance
        Assert.Equal(50, l.Month1TargetClosing);                // item reorder level
        Assert.Equal((250m, 200m, 100m), (l.Month1NetProduction, l.Month2NetProduction, l.Month3NetProduction));
        Assert.Equal(550, plan.TotalNetProduction);
        Assert.StartsWith("PP", plan.PlanNumber);
        await Assert.ThrowsAsync<ConflictException>(() => w.Svc.UpdateProductionPlanAsync(plan.Id, new SaveProductionPlanDto { Planner = "x" }, Tenant, Planner));

        var covered = await ApprovedPlanAsync(w, cover: 0.5m);
        Assert.Equal(100, covered.Lines[0].Month1TargetClosing); // half of month-2 demand (200)
    }

    [Fact]
    public async Task Materials_ExplodeBom_LessStockAndOpenPo_ThenRaiseRequisitionOnce()
    {
        var w = await SetupAsync();
        var plan = await ApprovedPlanAsync(w);   // net production 250 / 200 / 100 = 550
        var req = await w.Svc.GetMaterialRequirementAsync(plan.Id, Tenant);
        Assert.Empty(req.ItemsWithoutBom);
        var rm = req.Materials.Single(m => m.ItemId == w.Rm.Id);
        Assert.Equal(302.5m, rm.RequiredQty);   // 550 x 0.5 x 1.10 scrap
        Assert.Equal(40, rm.StockOnHand);
        Assert.Equal(262.5m, rm.NetRequirement);
        Assert.Equal(1, rm.NeededInMonth);
        var pk = req.Materials.Single(m => m.ItemId == w.Pk.Id);
        Assert.Equal(550, pk.RequiredQty);
        Assert.Equal(30, pk.OpenPoQty);          // 50 ordered - 20 received
        Assert.Equal(520, pk.NetRequirement);

        var updated = await w.Svc.CreateRequisitionAsync(plan.Id, Tenant, Planner);
        Assert.NotNull(updated.PurchaseRequisitionId);
        var pr = w.Prs.Created.Single();
        Assert.Equal(2, pr.Details.Count);
        Assert.Equal(262.5m, pr.Details.Single(d => d.ItemId == w.Rm.Id).Quantity);
        Assert.Equal(Start, pr.RequiredDate);
        Assert.Contains(plan.PlanNumber, pr.Remarks);
        await Assert.ThrowsAsync<ConflictException>(() => w.Svc.CreateRequisitionAsync(plan.Id, Tenant, Planner));
    }

    [Fact]
    public async Task Materials_FlagFinishedGoodsWithoutBom()
    {
        var w = await SetupAsync();
        var plan = await w.Svc.CreateProductionPlanAsync(new SaveProductionPlanDto
        {
            StartMonth = Start, Lines = [new ProductionPlanLineDto { ItemId = w.Rm.Id, Month1Demand = 10 }],
        }, Tenant, Planner);
        var req = await w.Svc.GetMaterialRequirementAsync(plan.Id, Tenant);
        Assert.Equal(["RM-SLES"], req.ItemsWithoutBom);
        Assert.Empty(req.Materials);
        await Assert.ThrowsAsync<ConflictException>(() => w.Svc.CreateRequisitionAsync(plan.Id, Tenant, Planner)); // not approved
    }
}
