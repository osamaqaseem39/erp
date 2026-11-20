using System.Text.RegularExpressions;
using ERP.Application.Inventory;
using ERP.Infrastructure.Database;
using ERP.Infrastructure.Repositories.SCM;
using ERP.Shared.DTOs.Inventory;
using Microsoft.EntityFrameworkCore;

namespace ERP.Tests.Inventory;

/// <summary>
/// WP 1.4: quantity mutations only via IStockService movement APIs (not free-set Create/Update).
/// </summary>
public class SingleStockWriterTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Item = Guid.NewGuid();
    private static readonly Guid Warehouse = Guid.NewGuid();

    private static ERPDbContext Db() => new(
        new DbContextOptionsBuilder<ERPDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);

    private static StockService Svc(ERPDbContext db) =>
        new(new StockBalanceRepository(db), new StockLedgerRepository(db), db);

    [Fact]
    public async Task Create_ForcesZeroQuantity_IgnoresDtoOnHand()
    {
        await using var db = Db();
        var svc = Svc(db);

        var id = await svc.CreateAsync(new StockBalanceDto
        {
            ItemId = Item,
            WarehouseId = Warehouse,
            QuantityOnHand = 99m,
            QuantityReserved = 5m
        }, Tenant);

        var row = await svc.GetByIdAsync(id, Tenant);
        Assert.NotNull(row);
        Assert.Equal(0m, row!.QuantityOnHand);
        Assert.Equal(0m, row.QuantityReserved);
    }

    [Fact]
    public async Task Update_IgnoresQuantityFreeSet()
    {
        await using var db = Db();
        var svc = Svc(db);

        var id = await svc.CreateAsync(new StockBalanceDto
        {
            ItemId = Item,
            WarehouseId = Warehouse
        }, Tenant);
        Assert.True(await svc.ReceiveStockAsync(Tenant, Warehouse, [(Item, 10m)]));

        Assert.True(await svc.UpdateAsync(new StockBalanceDto
        {
            Id = id,
            ItemId = Item,
            WarehouseId = Warehouse,
            QuantityOnHand = 999m,
            QuantityReserved = 50m
        }, Tenant));

        Assert.Equal(10m, await svc.GetStockLevelAsync(Item, Warehouse, Tenant));
        var row = await svc.GetByIdAsync(id, Tenant);
        Assert.Equal(10m, row!.QuantityOnHand);
        Assert.Equal(0m, row.QuantityReserved);
    }

    [Fact]
    public async Task Delete_WithOnHand_Rejected()
    {
        await using var db = Db();
        var svc = Svc(db);

        var id = await svc.CreateAsync(new StockBalanceDto
        {
            ItemId = Item,
            WarehouseId = Warehouse
        }, Tenant);
        Assert.True(await svc.ReceiveStockAsync(Tenant, Warehouse, [(Item, 3m)]));
        Assert.False(await svc.DeleteAsync(id, Tenant));
        Assert.NotNull(await svc.GetByIdAsync(id, Tenant));
    }

    [Fact]
    public async Task Receive_Then_Issue_MovesQuantityViaStockService()
    {
        await using var db = Db();
        var svc = Svc(db);

        Assert.True(await svc.ReceiveStockAsync(Tenant, Warehouse, [(Item, 5m)], "u1"));
        Assert.Equal(5m, await svc.GetStockLevelAsync(Item, Warehouse, Tenant));
        Assert.True(await svc.IssueStockAsync(Tenant, Warehouse, [(Item, 2m)], "u1"));
        Assert.Equal(3m, await svc.GetStockLevelAsync(Item, Warehouse, Tenant));
        Assert.True(await db.StockLedgers.CountAsync(l => l.TenantId == Tenant && l.ItemId == Item) >= 2);
    }

    [Fact]
    public void Application_Modules_DoNotWriteStockTables_Directly()
    {
        // Source probe: only StockService.cs may construct StockBalance / add StockLedgers in Application.
        var appRoot = FindApplicationRoot();
        Assert.True(Directory.Exists(appRoot), $"Application root not found near {AppContext.BaseDirectory}");

        var offenders = new List<string>();
        var createBalance = new Regex(@"new\s+StockBalance\b", RegexOptions.Compiled);
        var addLedger = new Regex(@"StockLedgers\.Add\b", RegexOptions.Compiled);
        var addBalance = new Regex(@"StockBalances\.Add\b", RegexOptions.Compiled);

        foreach (var file in Directory.EnumerateFiles(appRoot, "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                || file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
                continue;

            var rel = Path.GetRelativePath(appRoot, file).Replace('\\', '/');
            if (rel.Equals("Inventory/StockService.cs", StringComparison.OrdinalIgnoreCase))
                continue;
            // Report DTO projections only — allow "new StockBalanceReport…"
            var text = File.ReadAllText(file);
            if (createBalance.IsMatch(text) && !text.Contains("StockBalanceReport", StringComparison.Ordinal))
            {
                // Allow report line DTOs named StockBalanceReportLineDto construction patterns already filtered
                if (Regex.IsMatch(text, @"new\s+StockBalance\s*\{"))
                    offenders.Add($"{rel}: new StockBalance");
            }
            if (addLedger.IsMatch(text))
                offenders.Add($"{rel}: StockLedgers.Add");
            if (addBalance.IsMatch(text))
                offenders.Add($"{rel}: StockBalances.Add");
        }

        Assert.True(offenders.Count == 0,
            "Non-StockService Application code must not write stock tables:\n" + string.Join("\n", offenders));
    }

    private static string FindApplicationRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            var candidate = Path.Combine(dir.FullName, "ERP.Application");
            if (Directory.Exists(candidate) && File.Exists(Path.Combine(candidate, "Inventory", "StockService.cs")))
                return candidate;
            dir = dir.Parent;
        }
        return Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "ERP.Application"));
    }
}
