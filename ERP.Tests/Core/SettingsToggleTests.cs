using ERP.Application.Core.Settings;
using ERP.Application.Finance;
using ERP.Application.Inventory;
using ERP.Application.Procurement;
using ERP.Domain.Finance;
using ERP.Domain.Procurement;
using ERP.Infrastructure.Database;
using ERP.Infrastructure.Repositories.Procurement;
using ERP.Infrastructure.Repositories.SCM;
using ERP.Shared.DTOs.Finance;
using ERP.Shared.DTOs.Procurement;
using ERP.Shared.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace ERP.Tests.Core;

/// <summary>WP 1.5: CUSTOMER_DEPTH admin toggles — on enforces, off is SMB-safe documented behaviour.</summary>
public class SettingsToggleTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Creator = Guid.NewGuid();
    private static readonly Guid Approver = Guid.NewGuid();
    private static readonly Guid Item = Guid.NewGuid();
    private static readonly Guid Warehouse = Guid.NewGuid();

    private static ERPDbContext Db() => TestFiscalYears.Open(new(
        new DbContextOptionsBuilder<ERPDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options), Tenant);

    [Fact]
    public void Catalog_Defaults_AreSmbSafe()
    {
        Assert.Equal("false", SettingsCatalog.Find(SettingsCatalog.RequireBinKey)!.Default);
        Assert.Equal("false", SettingsCatalog.Find(SettingsCatalog.ThreeWayMatchKey)!.Default);
        Assert.Equal("false", SettingsCatalog.Find(SettingsCatalog.AllowUnpostKey)!.Default);
        Assert.Equal("false", SettingsCatalog.Find(SettingsCatalog.EnforceBudgetKey)!.Default);
        Assert.Equal("true", SettingsCatalog.Find(SettingsCatalog.RequireOpenPeriodKey)!.Default);
    }

    [Fact]
    public async Task RequireBin_WhenOn_BlocksReceiveWithoutLocation()
    {
        await using var db = Db();
        var settings = new TestCoreSettings();
        await settings.SetValueAsync(SettingsCatalog.RequireBinKey, "true");
        var stock = new StockService(new StockBalanceRepository(db), new StockLedgerRepository(db), db, settings: settings);

        Assert.False(await stock.ReceiveStockAsync(Tenant, Warehouse, [(Item, 5m)], "u1"));
        Assert.True(await stock.ReceiveStockAsync(
            Tenant, Warehouse, [(Item, 5m, (Guid?)Guid.NewGuid())], "u1"));
    }

    [Fact]
    public async Task RequireBin_WhenOff_AllowsReceiveWithoutLocation()
    {
        await using var db = Db();
        var settings = new TestCoreSettings();
        await settings.SetValueAsync(SettingsCatalog.RequireBinKey, "false");
        var stock = new StockService(new StockBalanceRepository(db), new StockLedgerRepository(db), db, settings: settings);

        Assert.True(await stock.ReceiveStockAsync(Tenant, Warehouse, [(Item, 5m)], "u1"));
        Assert.Equal(5m, await stock.GetStockLevelAsync(Item, Warehouse, Tenant));
    }

    [Fact]
    public async Task ThreeWayMatch_WhenOn_BlocksApproveWithoutPo()
    {
        await using var db = Db();
        var settings = new TestCoreSettings();
        await settings.SetValueAsync(SettingsCatalog.ThreeWayMatchKey, "true");
        var bills = new StubBills();
        var svc = new PurchaseInvoiceService(
            new PurchaseInvoiceRepository(db),
            new PurchaseInvoiceDetailRepository(db),
            bills,
            new PurchaseOrderDetailRepository(db),
            new GoodsReceiptNoteRepository(db),
            settings);

        var id = await svc.CreateAsync(new CreatePurchaseInvoiceDto
        {
            VendorId = Guid.NewGuid(),
            Details = [new CreatePurchaseInvoiceDetailDto { ItemId = Item, Quantity = 1, UnitPrice = 10 }]
        }, Tenant, Creator);

        await Assert.ThrowsAsync<ConflictException>(() => svc.ApproveAsync(id, Tenant, Approver));
        Assert.Equal("Pending", (await svc.GetByIdAsync(id, Tenant))!.Status);
    }

    [Fact]
    public async Task ThreeWayMatch_WhenOff_AllowsApproveWithoutPo()
    {
        await using var db = Db();
        var settings = new TestCoreSettings();
        await settings.SetValueAsync(SettingsCatalog.ThreeWayMatchKey, "false");
        var bills = new StubBills();
        var svc = new PurchaseInvoiceService(
            new PurchaseInvoiceRepository(db),
            new PurchaseInvoiceDetailRepository(db),
            bills,
            new PurchaseOrderDetailRepository(db),
            new GoodsReceiptNoteRepository(db),
            settings);

        var id = await svc.CreateAsync(new CreatePurchaseInvoiceDto
        {
            VendorId = Guid.NewGuid(),
            Details = [new CreatePurchaseInvoiceDetailDto { ItemId = Item, Quantity = 1, UnitPrice = 10 }]
        }, Tenant, Creator);

        Assert.True(await svc.ApproveAsync(id, Tenant, Approver));
        Assert.Equal("Approved", (await svc.GetByIdAsync(id, Tenant))!.Status);
        Assert.True(bills.Created);
    }

    [Fact]
    public async Task RequireOpenPeriod_WhenOn_BlocksPostOutsideOpenPeriod()
    {
        await using var db = Db();
        var expenseId = Guid.NewGuid();
        var cashId = Guid.NewGuid();
        db.ChartOfAccounts.AddRange(
            new ChartOfAccount
            {
                Id = expenseId, AccountId = expenseId, TenantId = Tenant,
                AccountCode = "5000", AccountName = "Expense", AccountType = "Expense", IsPostingAllowed = true
            },
            new ChartOfAccount
            {
                Id = cashId, AccountId = cashId, TenantId = Tenant,
                AccountCode = "1000", AccountName = "Cash", AccountType = "Asset", IsPostingAllowed = true
            });
        db.AccountingPeriods.Add(new AccountingPeriod
        {
            Id = Guid.NewGuid(),
            TenantId = Tenant,
            Name = "Jan",
            StartDate = new DateTime(2026, 1, 1),
            EndDate = new DateTime(2026, 1, 31),
            Status = "Closed",
            IsActive = true
        });
        await db.SaveChangesAsync();

        var settings = new TestCoreSettings();
        await settings.SetValueAsync(SettingsCatalog.RequireOpenPeriodKey, "true");
        var accounting = new AccountingService(
            new ApplicationJournalRepositoryAdapter(db, settings: settings),
            new ApplicationChartOfAccountRepositoryAdapter(db),
            db);

        var journalId = await accounting.AddJournalAsync(new JournalCreateDto
        {
            JournalType = "General",
            JournalDate = new DateTime(2026, 1, 15),
            Description = "closed period"
        }, Tenant, Approver);
        await accounting.AddJournalEntryAsync(new CreateJournalEntryDto
        {
            AccountId = expenseId, Debit = 10, Credit = 0
        }, journalId, Tenant, Approver);
        await accounting.AddJournalEntryAsync(new CreateJournalEntryDto
        {
            AccountId = cashId, Debit = 0, Credit = 10
        }, journalId, Tenant, Approver);

        // A closed month always refuses postings, with a clear reason.
        await Assert.ThrowsAsync<ERP.Shared.Exceptions.PeriodClosedException>(() =>
            accounting.PostJournalAsync(journalId, Tenant, Approver, allowPostWithoutApprove: true));
    }

    /// <summary>With the setting off, a date outside every defined period still posts; only closed months block.</summary>
    [Fact]
    public async Task RequireOpenPeriod_WhenOff_AllowsPostOutsideDefinedPeriods()
    {
        await using var db = Db();
        var expenseId = Guid.NewGuid();
        var cashId = Guid.NewGuid();
        db.ChartOfAccounts.AddRange(
            new ChartOfAccount
            {
                Id = expenseId, AccountId = expenseId, TenantId = Tenant,
                AccountCode = "5000", AccountName = "Expense", AccountType = "Expense", IsPostingAllowed = true
            },
            new ChartOfAccount
            {
                Id = cashId, AccountId = cashId, TenantId = Tenant,
                AccountCode = "1000", AccountName = "Cash", AccountType = "Asset", IsPostingAllowed = true
            });
        db.AccountingPeriods.Add(new AccountingPeriod
        {
            Id = Guid.NewGuid(),
            TenantId = Tenant,
            Name = "Feb",
            StartDate = new DateTime(2026, 2, 1),
            EndDate = new DateTime(2026, 2, 28),
            Status = "Closed",
            IsActive = true
        });
        await db.SaveChangesAsync();

        var settings = new TestCoreSettings();
        await settings.SetValueAsync(SettingsCatalog.RequireOpenPeriodKey, "false");
        var accounting = new AccountingService(
            new ApplicationJournalRepositoryAdapter(db, settings: settings),
            new ApplicationChartOfAccountRepositoryAdapter(db),
            db);

        var journalId = await accounting.AddJournalAsync(new JournalCreateDto
        {
            JournalType = "General",
            JournalDate = new DateTime(2026, 1, 15),
            Description = "period gate off"
        }, Tenant, Approver);
        await accounting.AddJournalEntryAsync(new CreateJournalEntryDto
        {
            AccountId = expenseId, Debit = 10, Credit = 0
        }, journalId, Tenant, Approver);
        await accounting.AddJournalEntryAsync(new CreateJournalEntryDto
        {
            AccountId = cashId, Debit = 0, Credit = 10
        }, journalId, Tenant, Approver);

        Assert.NotEqual(Guid.Empty, await accounting.PostJournalAsync(journalId, Tenant, Approver, allowPostWithoutApprove: true));
    }

    private sealed class StubBills : ERP.Application.Interfaces.Finance.IBillService
    {
        public bool Created { get; private set; }

        public Task<BillDto> CreateAsync(CreateBillDto dto, Guid tenantId, Guid userId)
        {
            Created = true;
            return Task.FromResult(new BillDto { Id = Guid.NewGuid(), BillNumber = dto.BillNumber });
        }

        public Task<BillDto?> GetByIdAsync(Guid id, Guid tenantId) => Task.FromResult<BillDto?>(null);
        public Task<IEnumerable<BillDto>> GetAllAsync(Guid tenantId, Guid? vendorId = null, string? status = null, DateTime? fromDate = null, DateTime? toDate = null) =>
            Task.FromResult(Enumerable.Empty<BillDto>());
        public Task<BillDto> UpdateAsync(UpdateBillDto dto, Guid tenantId, Guid userId) =>
            Task.FromResult(new BillDto { Id = dto.Id });
        public Task<bool> DeleteAsync(Guid id, Guid tenantId) => Task.FromResult(false);
        public Task<IEnumerable<BillDto>> GetByVendorAsync(Guid vendorId, Guid tenantId) =>
            Task.FromResult(Enumerable.Empty<BillDto>());
        public Task<IEnumerable<BillDto>> GetByStatusAsync(string status, Guid tenantId) =>
            Task.FromResult(Enumerable.Empty<BillDto>());
        public Task<IEnumerable<BillDto>> GetByDateRangeAsync(DateTime startDate, DateTime endDate, Guid tenantId) =>
            Task.FromResult(Enumerable.Empty<BillDto>());
        public Task<BillDto> ApproveAsync(Guid id, Guid tenantId, Guid userId) =>
            Task.FromResult(new BillDto { Id = id });
        public Task<BillDto> MarkAsPaidAsync(Guid id, PaymentDto paymentDto, Guid tenantId, Guid userId) =>
            Task.FromResult(new BillDto { Id = id });
        public Task<BillDto> VoidBillAsync(Guid id, VoidBillDto dto, Guid tenantId, Guid userId) =>
            Task.FromResult(new BillDto { Id = id });
        public Task<bool> ApplyCreditToBillAsync(Guid billId, decimal amount, Guid tenantId) => Task.FromResult(false);
        public Task<bool> UnapplyCreditFromBillAsync(Guid billId, decimal amount, Guid tenantId) => Task.FromResult(false);
    }
}
