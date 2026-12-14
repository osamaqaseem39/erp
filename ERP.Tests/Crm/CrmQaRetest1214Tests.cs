using ERP.Application.CRM;
using ERP.Infrastructure.Database;
using ERP.Infrastructure.Numbering;
using ERP.Infrastructure.Repositories.CRM;
using ERP.Shared.Abstractions;
using ERP.Shared.DTOs.Core;
using ERP.Shared.DTOs.CRM;
using ERP.Shared.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace ERP.Tests.Crm;

/// <summary>CRM QA re-test 2026-12-14: backend findings.</summary>
public class CrmQaRetest1214Tests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid User = Guid.NewGuid();

    private sealed class FixedTenant : ITenantProvider { public Guid? GetTenantId() => Tenant; }

    private sealed class FakeNumbers : IDocumentNumberService
    {
        private int _n;
        public Task<string> NextAsync(string key, CancellationToken cancellationToken = default) => Task.FromResult($"{key}-{++_n:D4}");
        public Task<IReadOnlyList<DocumentSequenceDto>> ListAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<DocumentSequenceDto>>([]);
        public Task<DocumentSequenceDto> UpdateAsync(string key, UpdateDocumentSequenceDto dto, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private static ERPDbContext Db() => new(new DbContextOptionsBuilder<ERPDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    [Fact]
    public async Task Campaign_ActualsIgnoredOnCreate_RecordedAfterLaunch_WithKpis()
    {
        await using var db = Db();
        var svc = new CampaignService(new CampaignRepository(db, new FixedTenant()));
        var id = await svc.CreateAsync(new CreateCampaignDto
        {
            TenantId = Tenant, CampaignName = "Expo", CampaignType = "Event", StartDate = DateTime.UtcNow.Date,
            Budget = 100_000, ActualCost = 90_000, ExpectedResponse = 50, ActualResponse = 10
        }, Tenant, User);

        var created = (await svc.GetByIdAsync(id, Tenant))!;
        Assert.Null(created.ActualCost);
        Assert.Null(created.ActualResponse);
        Assert.Equal(50, created.ExpectedResponse);
        Assert.Equal(User, created.OwnerUserId);

        Assert.True(await svc.LaunchAsync(id, Tenant, User));
        Assert.True(await svc.UpdateAsync(new UpdateCampaignDto
        {
            Id = id, CampaignName = "renamed after launch", Budget = 1, ActualCost = 40_000, ActualResponse = 20
        }, Tenant, User));

        var live = (await svc.GetByIdAsync(id, Tenant))!;
        Assert.Equal("Expo", live.CampaignName);          // header frozen once launched
        Assert.Equal(100_000, live.Budget);
        Assert.Equal(40_000, live.ActualCost);
        Assert.Null(live.ActualResponse);               // typed value ignored; counted from leads
        Assert.Equal(40.0m, live.BudgetUsedPercent);

        await Assert.ThrowsAsync<ValidationException>(() => svc.UpdateAsync(new UpdateCampaignDto { Id = id, ActualCost = -1 }, Tenant, User));
    }

    [Fact]
    public async Task Territory_CannotBeOwnParent_OrChildOfItsDescendant()
    {
        await using var db = Db();
        var svc = new SalesTerritoryService(new SalesTerritoryRepository(db, new FixedTenant()));
        var root = await svc.CreateAsync(new CreateSalesTerritoryDto { TerritoryName = "Pakistan" }, Tenant, User);
        var mid = await svc.CreateAsync(new CreateSalesTerritoryDto { TerritoryName = "Punjab", ParentTerritoryId = root }, Tenant, User);
        var leaf = await svc.CreateAsync(new CreateSalesTerritoryDto { TerritoryName = "Lahore", ParentTerritoryId = mid }, Tenant, User);

        await Assert.ThrowsAsync<ValidationException>(() =>
            svc.UpdateAsync(new UpdateSalesTerritoryDto { Id = mid, TerritoryName = "Punjab", ParentTerritoryId = mid }, Tenant, User));
        await Assert.ThrowsAsync<ValidationException>(() =>
            svc.UpdateAsync(new UpdateSalesTerritoryDto { Id = root, TerritoryName = "Pakistan", ParentTerritoryId = leaf }, Tenant, User));
        await Assert.ThrowsAsync<ValidationException>(() =>
            svc.CreateAsync(new CreateSalesTerritoryDto { TerritoryName = "X", ParentTerritoryId = Guid.NewGuid() }, Tenant, User));
        Assert.True(await svc.UpdateAsync(new UpdateSalesTerritoryDto { Id = leaf, TerritoryName = "Lahore", ParentTerritoryId = root }, Tenant, User));
    }

    [Fact]
    public async Task Enquiry_KeepsUomFoilAndEstimate_PreCostCopiesThem_AndTotals()
    {
        await using var db = Db();
        var enquiries = new SaleEnquiryRepository(db);
        var preCostRepo = new SalePreCostRepository(db);
        var esvc = new SaleEnquiryService(enquiries, new FakeNumbers(), preCostRepo);
        var id = await esvc.CreateAsync(new CreateSaleEnquiryDto
        {
            EstimatedValue = 250_000,
            Lines = [new CreateSaleEnquiryLineDto { ItemDescription = "Stand-up pouch", Quantity = 1000, Uom = "Pcs", FoilType = "Alu 7mic" }]
        }, Tenant, User);
        var e = (await esvc.GetByIdAsync(id, Tenant))!;
        Assert.Equal(250_000, e.EstimatedValue);
        Assert.Equal("Pcs", e.Lines[0].Uom);
        Assert.Equal("Alu 7mic", e.Lines[0].FoilType);
        Assert.Equal(250_000, (await esvc.GetAllAsync(Tenant)).Single().EstimatedValue);

        var psvc = new SalePreCostService(preCostRepo, new FakeNumbers(), enquiries);
        var pc = await psvc.CreateAsync(new CreateSalePreCostDto
        {
            Lines =
            [
                new CreateSalePreCostLineDto { ItemDescription = "A", Quantity = 100, MaterialCost = 5, ProcessCost = 2, FohCost = 1, UnitRate = 10, Uom = "Pcs" },
                new CreateSalePreCostLineDto { ItemDescription = "B", Quantity = 10, MaterialCost = 20, MarginPercent = 50 }
            ]
        }, Tenant, User);
        var dto = (await psvc.GetByIdAsync(pc, Tenant))!;
        Assert.Equal(1000, dto.Lines[0].LineAmount);
        Assert.Equal(800, dto.Lines[0].LineCost);
        Assert.Equal("Pcs", dto.Lines[0].Uom);
        var header = (await psvc.GetAllAsync(Tenant)).Single();
        Assert.Equal(2, header.LineCount);
        Assert.Equal(110, header.TotalQuantity);
        Assert.Equal(1000, header.TotalCost);   // 800 + 200
        Assert.Equal(1300, header.TotalAmount); // 1000 + 10 × 30
        Assert.Equal(300, header.MarginAmount);
        Assert.Equal(30.0m, header.MarginPercent);
    }

    [Fact]
    public async Task Campaign_Roi_FromTaggedLeadsAndOpportunities()
    {
        await using var db = Db();
        var svc = new CampaignService(new CampaignRepository(db, new FixedTenant()), db);
        var id = await svc.CreateAsync(new CreateCampaignDto { TenantId = Tenant, CampaignName = "Expo", CampaignType = "Event", Budget = 100_000 }, Tenant, User);
        Assert.True(await svc.LaunchAsync(id, Tenant, User));
        Assert.True(await svc.UpdateAsync(new UpdateCampaignDto { Id = id, ActualCost = 50_000, ActualResponse = 3 }, Tenant, User));

        db.Leads.AddRange(
            new ERP.Domain.CRM.Lead { Id = Guid.NewGuid(), TenantId = Tenant, FirstName = "A", CampaignId = id, Status = "Converted" },
            new ERP.Domain.CRM.Lead { Id = Guid.NewGuid(), TenantId = Tenant, FirstName = "B", CampaignId = id, Status = "New" },
            new ERP.Domain.CRM.Lead { Id = Guid.NewGuid(), TenantId = Tenant, FirstName = "C", Status = "New" });
        db.Opportunities.AddRange(
            new ERP.Domain.CRM.Opportunity { Id = Guid.NewGuid(), TenantId = Tenant, CampaignId = id, Status = "Won", Amount = 120_000 },
            new ERP.Domain.CRM.Opportunity { Id = Guid.NewGuid(), TenantId = Tenant, CampaignId = id, Status = "Open", Amount = 30_000 },
            new ERP.Domain.CRM.Opportunity { Id = Guid.NewGuid(), TenantId = Tenant, CampaignId = id, Status = "Lost", Amount = 99_000 });
        await db.SaveChangesAsync();

        var c = (await svc.GetAllAsync(Tenant)).Single();
        Assert.Equal(2, c.LeadCount);
        Assert.Equal(2, c.ActualResponse);
        Assert.Equal(25_000, c.CostPerResponse);
        Assert.Equal(1, c.ConvertedLeadCount);
        Assert.Equal(3, c.OpportunityCount);
        Assert.Equal(1, c.WonCount);
        Assert.Equal(120_000, c.WonRevenue);
        Assert.Equal(30_000, c.PipelineValue);
        Assert.Equal(140.0m, c.RoiPercent); // (120k − 50k) ÷ 50k
    }
}
