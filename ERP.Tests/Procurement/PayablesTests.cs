using ERP.Application.Core.Settings;
using ERP.Application.Interfaces.Finance;
using ERP.Application.Procurement;
using ERP.Domain.Finance;
using ERP.Domain.Procurement;
using ERP.Domain.SCM;
using ERP.Infrastructure.Database;
using ERP.Shared.DTOs.Finance;
using ERP.Shared.DTOs.Procurement;
using ERP.Shared.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace ERP.Tests.Procurement;

/// <summary>Client audit: supplier invoice register status, 3-way match with finance approval, payment voucher.</summary>
public class PayablesTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Clerk = Guid.NewGuid();
    private static readonly Guid Checker = Guid.NewGuid();
    private static readonly Guid FinanceMgr = Guid.NewGuid();
    private static readonly Guid Ceo = Guid.NewGuid();

    /// <summary>Stands in for the payments engine: applies the amount to the bill and records the call.</summary>
    private sealed class FakePayments : IPaymentService
    {
        private readonly ERPDbContext _db;
        public List<CreatePaymentDto> Created { get; } = new();
        public FakePayments(ERPDbContext db) => _db = db;

        public async Task<Guid> AddPaymentAsync(CreatePaymentDto dto, Guid tenantId, Guid userId)
        {
            Created.Add(dto);
            var bill = await _db.Bills.FirstAsync(b => b.Id == dto.RelatedBillId);
            bill.Balance -= dto.Amount ?? 0;
            await _db.SaveChangesAsync();
            return Guid.NewGuid();
        }

        public Task<PaymentDto?> GetByIdAsync(Guid id) => throw new NotImplementedException();
        public Task<PaymentDto?> GetByIdAsync(Guid id, Guid tenantId) => throw new NotImplementedException();
        public Task<IEnumerable<PaymentDto>> GetAllAsync() => throw new NotImplementedException();
        public Task<IEnumerable<PaymentDto>> GetAllAsync(Guid tenantId) => throw new NotImplementedException();
        public Task<Guid> CreateAsync(CreatePaymentDto dto) => throw new NotImplementedException();
        public Task<bool> UpdateAsync(UpdatePaymentDto dto) => throw new NotImplementedException();
        public Task<bool> UpdateAsync(UpdatePaymentDto dto, Guid tenantId, Guid userId) => throw new NotImplementedException();
        public Task<bool> DeleteAsync(Guid id) => throw new NotImplementedException();
        public Task<bool> DeleteAsync(Guid id, Guid tenantId) => throw new NotImplementedException();
        public Task<IEnumerable<PaymentDto>> GetByInvoiceAsync(Guid invoiceId) => throw new NotImplementedException();
        public Task<IEnumerable<PaymentDto>> GetByInvoiceAsync(Guid invoiceId, Guid tenantId) => throw new NotImplementedException();
        public Task<IEnumerable<PaymentDto>> GetByBillAsync(Guid billId) => throw new NotImplementedException();
        public Task<IEnumerable<PaymentDto>> GetByBillAsync(Guid billId, Guid tenantId) => throw new NotImplementedException();
        public Task<IEnumerable<PaymentDto>> GetByDateRangeAsync(DateTime startDate, DateTime endDate) => throw new NotImplementedException();
        public Task<IEnumerable<PaymentDto>> GetByDateRangeAsync(DateTime startDate, DateTime endDate, Guid tenantId) => throw new NotImplementedException();
        public Task<bool> ProcessPaymentAsync(Guid id) => throw new NotImplementedException();
        public Task<Guid> UpdatePaymentAsync(UpdatePaymentDto dto, Guid tenantId, Guid userId) => throw new NotImplementedException();
        public Task<bool> ProcessPaymentAsync(Guid paymentId, Guid tenantId, Guid userId) => throw new NotImplementedException();
        public Task<bool> ReconcilePaymentAsync(Guid paymentId, Guid tenantId, Guid userId) => throw new NotImplementedException();
        public Task<bool> ApplyPaymentToInvoiceAsync(PaymentApplicationDto dto, Guid tenantId, Guid userId) => throw new NotImplementedException();
        public Task<bool> ApplyPaymentToBillAsync(PaymentApplicationDto dto, Guid tenantId, Guid userId) => throw new NotImplementedException();
        public Task<bool> VoidAsync(Guid paymentId, VoidPaymentDto dto, Guid tenantId, Guid userId) => throw new NotImplementedException();
        public Task<bool> RefundAsync(Guid paymentId, RefundDto dto, Guid tenantId, Guid userId) => throw new NotImplementedException();
    }

    private sealed record World(ERPDbContext Db, PayablesService Svc, TestCoreSettings Settings, FakePayments Payments,
        PurchaseInvoice Invoice, Bill Bill);

    /// <summary>PO 100 @ 10 (tax 50), GRN posted for <paramref name="received"/>, invoice <paramref name="invQty"/> @ <paramref name="invPrice"/>.</summary>
    private static async Task<World> SetupAsync(decimal received = 100, decimal invQty = 100, decimal invPrice = 10, decimal invTax = 50, decimal withholding = 0)
    {
        var db = TestFiscalYears.Open(new(new DbContextOptionsBuilder<ERPDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options), Tenant);
        var vendor = new Vendor { TenantId = Tenant, VendorCode = "VA", VendorName = "Alpha Chem" };
        var item = new Item { TenantId = Tenant, ItemCode = "RM-001", ItemName = "SLES 70%" };
        var po = new PurchaseOrder { TenantId = Tenant, VendorId = vendor.Id, PurchaseOrderNumber = "PO-1", Status = "Issued", TotalAmount = 1050 };
        var grn = new GoodsReceiptNote { TenantId = Tenant, POId = po.Id, VendorId = vendor.Id, GRNNumber = "GRN-1", Status = "Posted" };
        var pi = new PurchaseInvoice
        {
            TenantId = Tenant, VendorId = vendor.Id, POId = po.Id, InvoiceNumber = "INV-77", Status = "Approved",
            TotalAmount = invQty * invPrice + invTax, TaxAmount = invTax, WithholdingTax = withholding, Currency = "PKR", CreatedBy = Clerk.ToString(),
        };
        var bill = new Bill { TenantId = Tenant, VendorId = vendor.Id, BillNumber = "AP-INV-77", Status = "Issued",
            TotalAmount = pi.TotalAmount, Balance = pi.TotalAmount, SourcePurchaseInvoiceId = pi.Id };
        db.AddRange(vendor, item, po, grn, pi, bill,
            new PurchaseOrderDetail { TenantId = Tenant, POId = po.Id, ItemId = item.Id, QuantityOrdered = 100, UnitPrice = 10, TaxAmount = 50, NetAmount = 1050 },
            new GoodsReceiptNoteDetail { TenantId = Tenant, GRNId = grn.Id, ItemId = item.Id, QuantityReceived = received, UnitPrice = 10 },
            new PurchaseInvoiceDetail { TenantId = Tenant, InvoiceId = pi.Id, ItemId = item.Id, Quantity = invQty, UnitPrice = invPrice, TaxAmount = invTax });
        await db.SaveChangesAsync();
        var settings = new TestCoreSettings();
        var payments = new FakePayments(db);
        return new World(db, new PayablesService(db, settings, payments, new PayableGate(settings)), settings, payments, pi, bill);
    }

    private static Task<ThreeWayMatchDto> RunAsync(World w, string docs = "Yes") =>
        w.Svc.RunMatchAsync(new RunThreeWayMatchDto { PurchaseInvoiceId = w.Invoice.Id, DocumentsComplete = docs }, Tenant, Checker);

    [Fact]
    public async Task Match_AllAgree_IsMatched_ThenFinanceApprovalByAnotherPerson()
    {
        var w = await SetupAsync();
        var m = await RunAsync(w);
        Assert.Equal("MATCHED", m.Result);
        Assert.Equal(("Yes", "Yes", "Yes"), (m.QtyMatch, m.PriceMatch, m.TaxMatch));
        Assert.Equal(1000m, m.PoAmount);
        Assert.Equal(1000m, m.GrnAcceptedValue);
        Assert.Equal(0m, m.PoVariance);
        Assert.Equal("GRN-1", m.GrnNumbers);
        Assert.Equal("Under Verification", PayablesService.RegisterStatusOf("Approved", (await w.Db.PurchaseInvoices.AsNoTracking().FirstAsync()).MatchStatus));

        await Assert.ThrowsAnyAsync<Exception>(() => w.Svc.DecideMatchAsync(m.Id, new MatchDecisionDto { Decision = "Approved" }, Tenant, Checker));
        var ok = await w.Svc.DecideMatchAsync(m.Id, new MatchDecisionDto { Decision = "Approved" }, Tenant, FinanceMgr);
        Assert.Equal("Approved", ok.FinanceApproval);
        var pi = await w.Db.PurchaseInvoices.AsNoTracking().FirstAsync();
        Assert.Equal("Matched", pi.MatchStatus);
        Assert.Equal("Approved for Payment", PayablesService.RegisterStatusOf(pi.Status, pi.MatchStatus));
        await Assert.ThrowsAsync<ConflictException>(() => RunAsync(w)); // already approved
    }

    [Fact]
    public async Task Match_InvoicedMoreThanReceived_OrPriceOff_GoesOnHold_AndNeedsResolution()
    {
        var w = await SetupAsync(received: 80, invQty: 100, invPrice: 10.5m);
        var m = await RunAsync(w, docs: "No");
        Assert.Equal("HOLD", m.Result);
        Assert.Equal("No", m.QtyMatch);
        Assert.Equal("No", m.PriceMatch);
        Assert.Equal(250m, m.GrnVariance);  // invoice 1050 vs received 80 x 10
        Assert.Contains("received 80", m.Exception);
        Assert.Contains("Documents incomplete", m.Exception);
        Assert.Equal("On Hold", (await w.Db.PurchaseInvoices.AsNoTracking().FirstAsync()).MatchStatus);

        await Assert.ThrowsAsync<ValidationException>(() => w.Svc.DecideMatchAsync(m.Id, new MatchDecisionDto { Decision = "Approved" }, Tenant, FinanceMgr));
        var rejected = await w.Svc.DecideMatchAsync(m.Id, new MatchDecisionDto { Decision = "Rejected", Comments = "Ask vendor for credit note" }, Tenant, FinanceMgr);
        Assert.Equal("Rejected", rejected.FinanceApproval);
        Assert.Equal("Mismatch", (await w.Db.PurchaseInvoices.AsNoTracking().FirstAsync()).MatchStatus);

        // A re-run supersedes the earlier attempt.
        await RunAsync(w);
        Assert.Contains((await w.Svc.GetMatchesAsync(Tenant, w.Invoice.Id)), x => x.FinanceApproval == "Superseded");
    }

    [Fact]
    public async Task PartialInvoice_WithinReceivedQty_Matches()
    {
        var w = await SetupAsync(received: 60, invQty: 60, invTax: 30);
        var m = await RunAsync(w);
        Assert.Equal("MATCHED", m.Result);
        Assert.Equal(600m, m.PoAmount);
    }

    [Fact]
    public async Task Voucher_WaitsForMatch_ThenPreparedCheckedAuthorizedByThreePeople_ThenPays()
    {
        var w = await SetupAsync(withholding: 50);
        await w.Settings.SetValueAsync(SettingsCatalog.MatchBeforePaymentKey, "true");
        var v = await w.Svc.CreateVoucherAsync(new SavePaymentVoucherDto { PurchaseInvoiceId = w.Invoice.Id, PaymentMethod = "Cheque" }, Tenant, Clerk);
        Assert.Equal("Pending Match", v.Status);
        Assert.Equal(1050m, v.ApprovedPayable);
        Assert.Equal(50m, v.Withholding);
        Assert.Equal(1000m, v.NetPayment);
        await Assert.ThrowsAsync<ConflictException>(() => w.Svc.CheckVoucherAsync(v.Id, Tenant, Checker));
        await Assert.ThrowsAsync<ConflictException>(() => w.Svc.CreateVoucherAsync(new SavePaymentVoucherDto { PurchaseInvoiceId = w.Invoice.Id }, Tenant, Clerk));

        var m = await RunAsync(w);
        await w.Svc.DecideMatchAsync(m.Id, new MatchDecisionDto { Decision = "Approved" }, Tenant, FinanceMgr);
        Assert.Equal("Pending Approval", (await w.Svc.GetVoucherAsync(v.Id, Tenant)).Status);

        await Assert.ThrowsAnyAsync<Exception>(() => w.Svc.CheckVoucherAsync(v.Id, Tenant, Clerk));     // preparer can't check
        await w.Svc.CheckVoucherAsync(v.Id, Tenant, Checker);
        await Assert.ThrowsAsync<ConflictException>(() => w.Svc.AuthorizeVoucherAsync(v.Id, Tenant, Checker)); // checker can't authorize
        var auth = await w.Svc.AuthorizeVoucherAsync(v.Id, Tenant, Ceo);
        Assert.Equal("Approved for Payment", auth.Status);

        var paid = await w.Svc.PayVoucherAsync(v.Id, new PayVoucherDto { TransactionRef = "CHQ-001" }, Tenant, Ceo);
        Assert.Equal(1000m, w.Payments.Created.Single().Amount);
        Assert.Equal(w.Bill.Id, w.Payments.Created.Single().RelatedBillId);
        Assert.Equal("Paid", paid.Status); // withholding settles the rest of the bill (Dr AP / Cr WHT payable)
        Assert.Equal("Paid", (await w.Db.PurchaseInvoices.AsNoTracking().FirstAsync()).Status);
        var bill = await w.Db.Bills.AsNoTracking().FirstAsync(b => b.Id == w.Bill.Id);
        Assert.Equal(0m, bill.Balance);
    }

    [Fact]
    public async Task Voucher_HoldReleaseReject_AndFullPaymentClosesInvoice()
    {
        var w = await SetupAsync();
        var v = await w.Svc.CreateVoucherAsync(new SavePaymentVoucherDto { PurchaseInvoiceId = w.Invoice.Id }, Tenant, Clerk);
        Assert.Equal("Pending Approval", v.Status); // gate off: no match needed
        await Assert.ThrowsAsync<ValidationException>(() => w.Svc.HoldVoucherAsync(v.Id, new VoucherReasonDto(), Tenant, Checker));
        Assert.Equal("On Hold", (await w.Svc.HoldVoucherAsync(v.Id, new VoucherReasonDto { Reason = "Vendor dispute" }, Tenant, Checker)).Status);
        await Assert.ThrowsAsync<ConflictException>(() => w.Svc.PayVoucherAsync(v.Id, new PayVoucherDto(), Tenant, Ceo));
        Assert.Equal("Pending Approval", (await w.Svc.ReleaseVoucherAsync(v.Id, Tenant, Checker)).Status);

        await w.Svc.CheckVoucherAsync(v.Id, Tenant, Checker);
        await w.Svc.AuthorizeVoucherAsync(v.Id, Tenant, Ceo);
        var paid = await w.Svc.PayVoucherAsync(v.Id, new PayVoucherDto(), Tenant, Ceo);
        Assert.Equal("Paid", paid.Status);
        Assert.Equal("Paid", (await w.Db.PurchaseInvoices.AsNoTracking().FirstAsync()).Status);
        await Assert.ThrowsAsync<ConflictException>(() => w.Svc.RejectVoucherAsync(v.Id, new VoucherReasonDto { Reason = "x" }, Tenant, Ceo));
    }

    [Fact]
    public async Task Gate_BlocksDirectPaymentOfSupplierInvoiceBills_ButNotOtherBills()
    {
        var settings = new TestCoreSettings();
        var gate = new PayableGate(settings);
        var bill = Guid.NewGuid();
        await gate.EnsureBillMayBePaidAsync(bill, Guid.NewGuid(), "AP-1"); // gate off
        await settings.SetValueAsync(SettingsCatalog.MatchBeforePaymentKey, "true");
        await Assert.ThrowsAsync<ConflictException>(() => gate.EnsureBillMayBePaidAsync(bill, Guid.NewGuid(), "AP-1"));
        await gate.EnsureBillMayBePaidAsync(bill, null, "AP-2"); // bill not from a supplier invoice
        gate.AllowVoucherPayment(bill);
        await gate.EnsureBillMayBePaidAsync(bill, Guid.NewGuid(), "AP-1");  // paid through the voucher
    }

    [Fact]
    public void RegisterStatus_FollowsTheClientList()
    {
        Assert.Equal("Received", PayablesService.RegisterStatusOf("Pending", null));
        Assert.Equal("On Hold", PayablesService.RegisterStatusOf("Pending", "On Hold"));
        Assert.Equal("Approved for Payment", PayablesService.RegisterStatusOf("Approved", "Matched"));
        Assert.Equal("Partially Paid", PayablesService.RegisterStatusOf("PartiallyPaid", "Matched"));
        Assert.Equal("Cancelled", PayablesService.RegisterStatusOf("Cancelled", "Matched"));
    }
}
