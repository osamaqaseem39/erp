using ERP.Application.Common;
using ERP.Application.Core.Settings;
using ERP.Application.Interfaces.Finance;
using ERP.Domain.Procurement;
using ERP.Infrastructure.Database;
using ERP.Infrastructure.Numbering;
using ERP.Shared.DTOs.Finance;
using ERP.Shared.DTOs.Procurement;
using ERP.Shared.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace ERP.Application.Procurement;

/// <summary>
/// Blocks paying a bill that came from a supplier invoice outside an authorized payment voucher when
/// procurement.matchBeforePayment is on (control principle: no payment before 3-way match).
/// Scoped: the voucher service marks the one bill it is paying for the current request.
/// </summary>
public interface IPayableGate
{
    void AllowVoucherPayment(Guid billId);
    Task EnsureBillMayBePaidAsync(Guid billId, Guid? sourcePurchaseInvoiceId, string? billNumber);
}

public sealed class PayableGate : IPayableGate
{
    private readonly ICoreSettingsService _settings;
    private Guid? _allowedBill;

    public PayableGate(ICoreSettingsService settings) => _settings = settings;

    public void AllowVoucherPayment(Guid billId) => _allowedBill = billId;

    public async Task EnsureBillMayBePaidAsync(Guid billId, Guid? sourcePurchaseInvoiceId, string? billNumber)
    {
        if (sourcePurchaseInvoiceId is null || sourcePurchaseInvoiceId == Guid.Empty) return;
        if (_allowedBill == billId) return;
        var raw = await _settings.GetValueAsync(SettingsCatalog.MatchBeforePaymentKey);
        if (bool.TryParse(raw, out var on) && on)
            throw new ConflictException($"Bill {billNumber} comes from a supplier invoice: pay it through an authorized payment voucher after the 3-way match is approved.");
    }
}

/// <summary>
/// Payables (client audit forms): supplier invoice register status, 3-way match with finance approval,
/// and the payment voucher (prepared -> checked -> authorized -> paid through the payments engine).
/// </summary>
public interface IPayablesService
{
    Task<IReadOnlyList<ThreeWayMatchDto>> GetMatchesAsync(Guid tenantId, Guid? purchaseInvoiceId);
    Task<ThreeWayMatchDto> GetMatchAsync(Guid id, Guid tenantId);
    Task<ThreeWayMatchDto> RunMatchAsync(RunThreeWayMatchDto dto, Guid tenantId, Guid userId);
    Task<ThreeWayMatchDto> DecideMatchAsync(Guid id, MatchDecisionDto dto, Guid tenantId, Guid userId);

    Task<IReadOnlyList<PaymentVoucherDto>> GetVouchersAsync(Guid tenantId);
    Task<PaymentVoucherDto> GetVoucherAsync(Guid id, Guid tenantId);
    Task<PaymentVoucherDto> CreateVoucherAsync(SavePaymentVoucherDto dto, Guid tenantId, Guid userId);
    Task<PaymentVoucherDto> UpdateVoucherAsync(Guid id, SavePaymentVoucherDto dto, Guid tenantId, Guid userId);
    Task DeleteVoucherAsync(Guid id, Guid tenantId);
    Task<PaymentVoucherDto> CheckVoucherAsync(Guid id, Guid tenantId, Guid userId);
    Task<PaymentVoucherDto> AuthorizeVoucherAsync(Guid id, Guid tenantId, Guid userId);
    Task<PaymentVoucherDto> HoldVoucherAsync(Guid id, VoucherReasonDto dto, Guid tenantId, Guid userId);
    Task<PaymentVoucherDto> ReleaseVoucherAsync(Guid id, Guid tenantId, Guid userId);
    Task<PaymentVoucherDto> RejectVoucherAsync(Guid id, VoucherReasonDto dto, Guid tenantId, Guid userId);
    Task<PaymentVoucherDto> PayVoucherAsync(Guid id, PayVoucherDto dto, Guid tenantId, Guid userId);
}

public sealed class PayablesService : IPayablesService
{
    public static readonly string[] YesNoNa = ["Yes", "No", "Not Applicable"];
    public static readonly string[] PaymentMethods = ["Bank Transfer", "Cheque", "Online Banking", "Cash (within policy)", "Other"];
    private static readonly string[] MatchDecisions = ["Approved", "Rejected", "Returned for Clarification"];
    private static readonly string[] OpenVoucher = ["Pending Match", "Pending Approval"];

    private readonly ERPDbContext _db;
    private readonly ICoreSettingsService _settings;
    private readonly IPaymentService _payments;
    private readonly IPayableGate _gate;

    private readonly ERP.Application.Finance.IDocumentPostingService? _posting;

    public PayablesService(ERPDbContext db, ICoreSettingsService settings, IPaymentService payments, IPayableGate gate,
        ERP.Application.Finance.IDocumentPostingService? posting = null)
    {
        _posting = posting;
        _db = db;
        _settings = settings;
        _payments = payments;
        _gate = gate;
    }

    // ================= 3-way match =================

    public async Task<IReadOnlyList<ThreeWayMatchDto>> GetMatchesAsync(Guid tenantId, Guid? purchaseInvoiceId)
    {
        var q = _db.Set<ThreeWayMatch>().AsNoTracking().Include(m => m.Lines).Where(m => m.TenantId == tenantId);
        if (purchaseInvoiceId is Guid pi) q = q.Where(m => m.PurchaseInvoiceId == pi);
        return await ToMatchDtosAsync(await q.OrderByDescending(m => m.CheckDate).ToListAsync(), tenantId);
    }

    public async Task<ThreeWayMatchDto> GetMatchAsync(Guid id, Guid tenantId)
    {
        var m = await _db.Set<ThreeWayMatch>().AsNoTracking().Include(x => x.Lines)
            .FirstOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId) ?? throw new NotFoundException("3-way match not found.");
        return (await ToMatchDtosAsync([m], tenantId))[0];
    }

    public async Task<ThreeWayMatchDto> RunMatchAsync(RunThreeWayMatchDto dto, Guid tenantId, Guid userId)
    {
        var docs = Pick(dto.DocumentsComplete, YesNoNa, "documentsComplete")
                   ?? throw ValidationException.ForField("documentsComplete", "Say whether the documents are complete (Yes, No or Not Applicable).");
        var pi = await _db.PurchaseInvoices.FirstOrDefaultAsync(p => p.Id == dto.PurchaseInvoiceId && p.TenantId == tenantId)
                 ?? throw ValidationException.ForField("purchaseInvoiceId", "Choose the supplier invoice.");
        if (pi.Status == "Cancelled") throw new ConflictException("The supplier invoice is cancelled.");
        if (pi.POId is not Guid poId || poId == Guid.Empty)
            throw ValidationException.ForField("purchaseInvoiceId", "The supplier invoice has no purchase order, so it can't be 3-way matched. Link the PO first.");

        var previous = await _db.Set<ThreeWayMatch>()
            .Where(m => m.TenantId == tenantId && m.PurchaseInvoiceId == pi.Id && m.FinanceApproval != "Superseded").ToListAsync();
        if (previous.Any(m => m.FinanceApproval == "Approved"))
            throw new ConflictException("This supplier invoice already has an approved 3-way match.");
        foreach (var old in previous) old.FinanceApproval = "Superseded";

        var tolRaw = await _settings.GetValueAsync(SettingsCatalog.ThreeWayMatchToleranceKey);
        var tol = decimal.TryParse(tolRaw, out var t) ? t : 2m;

        var invLines = await _db.PurchaseInvoiceDetails.AsNoTracking().Where(d => d.InvoiceId == pi.Id && d.TenantId == tenantId).ToListAsync();
        if (invLines.Count == 0) throw new ConflictException("The supplier invoice has no lines to match.");
        var poLines = await _db.PurchaseOrderDetails.AsNoTracking().Where(d => d.POId == poId && d.TenantId == tenantId).ToListAsync();
        var grnQuery = _db.GoodsReceiptNotes.AsNoTracking().Where(g => g.TenantId == tenantId && g.POId == poId && g.Status == "Posted");
        if (pi.GrnId is Guid grnId && grnId != Guid.Empty) grnQuery = grnQuery.Where(g => g.Id == grnId);
        var grns = await grnQuery.Select(g => new { g.Id, g.GRNNumber }).ToListAsync();
        var grnIds = grns.Select(g => g.Id).ToList();
        var grnQty = (await _db.GoodsReceiptNoteDetails.AsNoTracking().Where(d => grnIds.Contains(d.GRNId)).ToListAsync())
            .GroupBy(d => d.ItemId).ToDictionary(g => g.Key, g => g.Sum(d => d.QuantityReceived));

        var match = new ThreeWayMatch
        {
            TenantId = tenantId,
            MatchNumber = await DocumentNumberService.NextForTenantAsync(_db, tenantId, "procurement.threeWayMatch", DateTime.UtcNow),
            PurchaseInvoiceId = pi.Id,
            PurchaseOrderId = poId,
            VendorId = pi.VendorId,
            GrnNumbers = grns.Count == 0 ? null : string.Join(", ", grns.Select(g => g.GRNNumber)),
            TolerancePercent = tol,
            DocumentsComplete = docs,
            CheckedByUserId = userId.ToString(),
            CheckedBy = await UserNameAsync(userId),
            CheckDate = DateTime.UtcNow,
            CreatedBy = userId.ToString(),
        };

        decimal poAmt = 0, grnAmt = 0, invAmt = 0, expectedTax = 0;
        var problems = new List<string>();
        foreach (var g in invLines.GroupBy(l => l.ItemId))
        {
            var invQty = g.Sum(l => l.Quantity);
            var invValue = g.Sum(l => l.Quantity * l.UnitPrice);
            var invPrice = invQty == 0 ? 0 : invValue / invQty;
            var po = poLines.Where(p => p.ItemId == g.Key).ToList();
            var poQty = po.Sum(p => p.QuantityOrdered);
            var poPrice = poQty == 0 ? 0 : po.Sum(p => p.QuantityOrdered * p.UnitPrice) / poQty;
            var poTaxPerUnit = poQty == 0 ? 0 : po.Sum(p => p.TaxAmount) / poQty;
            var received = grnQty.TryGetValue(g.Key, out var rq) ? rq : 0;

            var line = new ThreeWayMatchLine
            {
                TenantId = tenantId, MatchId = match.Id, ItemId = g.Key, PoQty = poQty, GrnQty = received, InvoiceQty = invQty,
                PoPrice = Math.Round(poPrice, 4), InvoicePrice = Math.Round(invPrice, 4),
            };
            if (po.Count == 0) line.Note = "Not on the purchase order";
            else
            {
                line.QtyOk = NotOver(invQty, received, tol) && NotOver(invQty, poQty, tol);
                line.PriceOk = Within(invPrice, poPrice, tol);
                if (!NotOver(invQty, received, tol)) line.Note = $"Invoiced {invQty:0.####} but received {received:0.####}";
                else if (!NotOver(invQty, poQty, tol)) line.Note = $"Invoiced {invQty:0.####} but ordered {poQty:0.####}";
                else if (!line.PriceOk) line.Note = $"Price {invPrice:N2} vs PO {poPrice:N2}";
            }
            if (line.Note != null) problems.Add(line.Note);
            match.Lines.Add(line);

            poAmt += poPrice * invQty;
            grnAmt += poPrice * received;
            invAmt += invValue;
            expectedTax += poTaxPerUnit * invQty;
        }

        match.PoAmount = Math.Round(poAmt, 2);
        match.GrnAcceptedValue = Math.Round(grnAmt, 2);
        match.InvoiceAmount = Math.Round(invAmt, 2);
        match.PoVariance = Math.Round(invAmt - poAmt, 2);
        match.GrnVariance = Math.Round(invAmt - grnAmt, 2);
        match.QtyMatch = match.Lines.All(l => l.QtyOk) ? "Yes" : "No";
        match.PriceMatch = match.Lines.All(l => l.PriceOk) ? "Yes" : "No";
        match.TaxMatch = expectedTax == 0 && pi.TaxAmount == 0 ? "Not Applicable"
            : Within(pi.TaxAmount, expectedTax, tol) ? "Yes" : "No";
        if (match.TaxMatch == "No") problems.Add($"Tax {pi.TaxAmount:N2} vs PO {expectedTax:N2}");
        if (docs == "No") problems.Add("Documents incomplete");
        if (grns.Count == 0) problems.Add("No posted GRN for this PO");
        match.Result = match.QtyMatch == "Yes" && match.PriceMatch == "Yes" && match.TaxMatch != "No" && docs != "No" ? "MATCHED" : "HOLD";
        match.Exception = string.Join("; ", new[] { string.Join("; ", problems), dto.Exception?.Trim() }.Where(s => !string.IsNullOrWhiteSpace(s)));
        if (match.Exception.Length == 0) match.Exception = null;

        pi.MatchStatus = match.Result == "MATCHED" ? "Under Verification" : "On Hold";
        _db.Set<ThreeWayMatch>().Add(match);
        _db.Set<ThreeWayMatchLine>().AddRange(match.Lines);
        await _db.SaveChangesAsync();
        return await GetMatchAsync(match.Id, tenantId);
    }

    public async Task<ThreeWayMatchDto> DecideMatchAsync(Guid id, MatchDecisionDto dto, Guid tenantId, Guid userId)
    {
        var decision = Pick(dto.Decision, MatchDecisions, "decision")
                       ?? throw ValidationException.ForField("decision", "Decision must be Approved, Rejected or Returned for Clarification.");
        var m = await _db.Set<ThreeWayMatch>().FirstOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId)
                ?? throw new NotFoundException("3-way match not found.");
        if (m.FinanceApproval != "Pending") throw new ConflictException($"This match is already {m.FinanceApproval}.");
        DocumentWorkflow.EnsureNotSameActor(m.CheckedByUserId, userId, "3-way match");
        if (decision == "Approved" && m.Result == "HOLD" && string.IsNullOrWhiteSpace(dto.Resolution))
            throw ValidationException.ForField("resolution", "A HOLD can only be approved with the resolution of the exception.");
        if (decision != "Approved" && string.IsNullOrWhiteSpace(dto.Comments) && string.IsNullOrWhiteSpace(dto.Resolution))
            throw ValidationException.ForField("comments", "Give the reason.");

        var pi = await _db.PurchaseInvoices.FirstAsync(p => p.Id == m.PurchaseInvoiceId && p.TenantId == tenantId);
        m.FinanceApproval = decision;
        m.ApprovedBy = await UserNameAsync(userId);
        m.ApprovalDate = DateTime.UtcNow;
        m.ApprovalComments = dto.Comments?.Trim();
        if (!string.IsNullOrWhiteSpace(dto.Resolution)) m.Resolution = dto.Resolution.Trim();
        m.UpdatedBy = userId.ToString();
        m.UpdatedAt = DateTime.UtcNow;
        pi.MatchStatus = decision switch { "Approved" => "Matched", "Rejected" => "Mismatch", _ => "Under Verification" };

        if (decision == "Approved")
        {
            // Vouchers waiting for this match move on to approval.
            var waiting = await _db.Set<PaymentVoucher>()
                .Where(v => v.TenantId == tenantId && v.PurchaseInvoiceId == pi.Id && v.Status == "Pending Match").ToListAsync();
            foreach (var v in waiting) { v.MatchId = m.Id; v.Status = "Pending Approval"; }
        }
        await _db.SaveChangesAsync();
        return await GetMatchAsync(m.Id, tenantId);
    }

    /// <summary>Client register status for a supplier invoice.</summary>
    public static string RegisterStatusOf(string status, string? matchStatus) => status switch
    {
        "Cancelled" => "Cancelled",
        "Paid" => "Paid",
        "PartiallyPaid" => "Partially Paid",
        "Approved" when matchStatus is null or "Matched" => "Approved for Payment",
        _ => matchStatus ?? "Received",
    };

    // ================= payment voucher =================

    public async Task<IReadOnlyList<PaymentVoucherDto>> GetVouchersAsync(Guid tenantId) =>
        await ToVoucherDtosAsync(await _db.Set<PaymentVoucher>().AsNoTracking()
            .Where(v => v.TenantId == tenantId).OrderByDescending(v => v.CreatedAt).ToListAsync(), tenantId);

    public async Task<PaymentVoucherDto> GetVoucherAsync(Guid id, Guid tenantId) =>
        (await ToVoucherDtosAsync([await LoadVoucherAsync(id, tenantId, false)], tenantId))[0];

    public async Task<PaymentVoucherDto> CreateVoucherAsync(SavePaymentVoucherDto dto, Guid tenantId, Guid userId)
    {
        var pi = await _db.PurchaseInvoices.AsNoTracking().FirstOrDefaultAsync(p => p.Id == dto.PurchaseInvoiceId && p.TenantId == tenantId)
                 ?? throw ValidationException.ForField("purchaseInvoiceId", "Choose the supplier invoice.");
        if (pi.Status is not ("Approved" or "PartiallyPaid"))
            throw new ConflictException($"Supplier invoice {pi.InvoiceNumber} must be approved (it creates the payable) before a payment voucher; it is {pi.Status}.");
        var bill = await OpenBillAsync(pi.Id, tenantId)
                   ?? throw new ConflictException($"No open payable was found for supplier invoice {pi.InvoiceNumber}.");
        if (await _db.Set<PaymentVoucher>().AnyAsync(v => v.TenantId == tenantId && v.PurchaseInvoiceId == pi.Id
                && (v.Status == "Pending Match" || v.Status == "Pending Approval" || v.Status == "Approved for Payment" || v.Status == "On Hold")))
            throw new ConflictException($"Supplier invoice {pi.InvoiceNumber} already has an open payment voucher.");

        var v = new PaymentVoucher
        {
            TenantId = tenantId,
            VoucherNumber = await DocumentNumberService.NextForTenantAsync(_db, tenantId, "finance.paymentVoucher", DateTime.UtcNow),
            VendorId = pi.VendorId,
            PurchaseInvoiceId = pi.Id,
            BillId = bill.Id,
            PurchaseOrderId = pi.POId,
            Currency = string.IsNullOrWhiteSpace(pi.Currency) ? "PKR" : pi.Currency,
            InvoiceTotal = pi.TotalAmount,
            PaymentDueDate = pi.DueDate,
            PreparedByUserId = userId.ToString(),
            PreparedBy = await UserNameAsync(userId),
            CreatedBy = userId.ToString(),
        };
        ApplyVoucher(v, dto, bill.Balance, pi.WithholdingTax);
        await RefreshMatchAsync(v, tenantId);
        _db.Set<PaymentVoucher>().Add(v);
        await _db.SaveChangesAsync();
        return await GetVoucherAsync(v.Id, tenantId);
    }

    public async Task<PaymentVoucherDto> UpdateVoucherAsync(Guid id, SavePaymentVoucherDto dto, Guid tenantId, Guid userId)
    {
        var v = await LoadVoucherAsync(id, tenantId, true);
        if (!OpenVoucher.Contains(v.Status) || v.CheckedBy != null)
            throw new ConflictException("Only an unchecked, pending voucher can be changed.");
        var bill = v.BillId is Guid b ? await _db.Bills.AsNoTracking().FirstOrDefaultAsync(x => x.Id == b) : null;
        var pi = await _db.PurchaseInvoices.AsNoTracking().FirstAsync(p => p.Id == v.PurchaseInvoiceId);
        ApplyVoucher(v, dto, bill?.Balance ?? v.ApprovedPayable, pi.WithholdingTax);
        v.UpdatedBy = userId.ToString();
        v.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return await GetVoucherAsync(v.Id, tenantId);
    }

    public async Task DeleteVoucherAsync(Guid id, Guid tenantId)
    {
        var v = await LoadVoucherAsync(id, tenantId, true);
        if (!OpenVoucher.Contains(v.Status) || v.CheckedBy != null)
            throw new ConflictException("Only an unchecked, pending voucher can be deleted; reject it instead.");
        _db.Set<PaymentVoucher>().Remove(v);
        await _db.SaveChangesAsync();
    }

    public async Task<PaymentVoucherDto> CheckVoucherAsync(Guid id, Guid tenantId, Guid userId)
    {
        var v = await LoadVoucherAsync(id, tenantId, true);
        await RefreshMatchAsync(v, tenantId);
        if (v.Status == "Pending Match")
            throw new ConflictException("The 3-way match for this invoice isn't approved yet.");
        if (v.Status != "Pending Approval" || v.CheckedBy != null)
            throw new ConflictException("This voucher isn't waiting to be checked.");
        DocumentWorkflow.EnsureNotSameActor(v.PreparedByUserId, userId, "payment voucher");
        v.CheckedByUserId = userId.ToString();
        v.CheckedBy = await UserNameAsync(userId);
        v.UpdatedBy = userId.ToString();
        v.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return await GetVoucherAsync(v.Id, tenantId);
    }

    public async Task<PaymentVoucherDto> AuthorizeVoucherAsync(Guid id, Guid tenantId, Guid userId)
    {
        var v = await LoadVoucherAsync(id, tenantId, true);
        await RefreshMatchAsync(v, tenantId);
        if (v.Status != "Pending Approval" || v.CheckedBy == null)
            throw new ConflictException("Check the voucher before authorizing it.");
        DocumentWorkflow.EnsureNotSameActor(v.PreparedByUserId, userId, "payment voucher");
        if (v.CheckedByUserId == userId.ToString())
            throw new ConflictException("The person who checked the voucher can't also authorize it.");
        v.AuthorizedByUserId = userId.ToString();
        v.AuthorizedBy = await UserNameAsync(userId);
        v.Status = "Approved for Payment";
        v.UpdatedBy = userId.ToString();
        v.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return await GetVoucherAsync(v.Id, tenantId);
    }

    public async Task<PaymentVoucherDto> HoldVoucherAsync(Guid id, VoucherReasonDto dto, Guid tenantId, Guid userId)
    {
        if (string.IsNullOrWhiteSpace(dto.Reason)) throw ValidationException.ForField("reason", "Give the reason for the hold.");
        var v = await LoadVoucherAsync(id, tenantId, true);
        if (v.Status is "Paid" or "Partially Paid" or "Rejected" or "On Hold")
            throw new ConflictException($"A voucher that is {v.Status} can't be put on hold.");
        v.HeldFromStatus = v.Status;
        v.Status = "On Hold";
        v.Remarks = AppendNote(v.Remarks, "Hold: " + dto.Reason.Trim());
        v.UpdatedBy = userId.ToString();
        v.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return await GetVoucherAsync(v.Id, tenantId);
    }

    public async Task<PaymentVoucherDto> ReleaseVoucherAsync(Guid id, Guid tenantId, Guid userId)
    {
        var v = await LoadVoucherAsync(id, tenantId, true);
        if (v.Status != "On Hold") throw new ConflictException("The voucher isn't on hold.");
        v.Status = v.HeldFromStatus ?? "Pending Approval";
        v.HeldFromStatus = null;
        await RefreshMatchAsync(v, tenantId);
        v.UpdatedBy = userId.ToString();
        v.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return await GetVoucherAsync(v.Id, tenantId);
    }

    public async Task<PaymentVoucherDto> RejectVoucherAsync(Guid id, VoucherReasonDto dto, Guid tenantId, Guid userId)
    {
        if (string.IsNullOrWhiteSpace(dto.Reason)) throw ValidationException.ForField("reason", "Give the reason for rejecting.");
        var v = await LoadVoucherAsync(id, tenantId, true);
        if (v.Status is "Paid" or "Partially Paid" or "Rejected")
            throw new ConflictException($"A voucher that is {v.Status} can't be rejected.");
        v.Status = "Rejected";
        v.Remarks = AppendNote(v.Remarks, "Rejected: " + dto.Reason.Trim());
        v.UpdatedBy = userId.ToString();
        v.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return await GetVoucherAsync(v.Id, tenantId);
    }

    public Task<PaymentVoucherDto> PayVoucherAsync(Guid id, PayVoucherDto dto, Guid tenantId, Guid userId) =>
        LedgerTransaction.RunAsync(_db, () => PayCoreAsync(id, dto, tenantId, userId));

    private async Task<PaymentVoucherDto> PayCoreAsync(Guid id, PayVoucherDto dto, Guid tenantId, Guid userId)
    {
        var v = await LoadVoucherAsync(id, tenantId, true);
        if (v.Status != "Approved for Payment")
            throw new ConflictException("Only an authorized voucher (Approved for Payment) can be paid.");
        if (v.BillId is not Guid billId) throw new ConflictException("The voucher has no payable to settle.");
        await RefreshMatchAsync(v, tenantId);
        if (v.Status == "Pending Match")
            throw new ConflictException("The 3-way match for this invoice isn't approved.");

        _gate.AllowVoucherPayment(billId);
        var pi = await _db.PurchaseInvoices.FirstAsync(p => p.Id == v.PurchaseInvoiceId);
        var paymentId = await _payments.AddPaymentAsync(new CreatePaymentDto
        {
            CompanyId = pi.CompanyId == Guid.Empty ? null : pi.CompanyId,
            PaymentDate = dto.PaymentDate ?? DateTime.UtcNow,
            PaymentType = "Supplier",
            PaymentMethod = v.PaymentMethod,
            Amount = v.NetPayment,
            Currency = v.Currency,
            CurrencyCode = v.Currency,
            BankAccountId = v.BankAccountId,
            RelatedBillId = billId,
            Status = "Completed",
            Reference = v.VoucherNumber,
            ReferenceNumber = dto.TransactionRef,
            Notes = $"Payment voucher {v.VoucherNumber}",
        }, tenantId, userId);
        if (paymentId == Guid.Empty) throw new ConflictException("The payment couldn't be recorded.");

        // Withholding tax: the supplier is owed less, the tax authority is owed the rest.
        // Dr AP / Cr Withholding tax payable, and the bill is settled by the same amount.
        var bill = await _db.Bills.FirstAsync(b => b.Id == billId);
        var withheld = Math.Min(Math.Round(v.Withholding, 2), Math.Max(0, bill.Balance));
        if (withheld > 0)
        {
            if (_posting != null)
                await _posting.PostWithholdingAsync(v.Id, v.VoucherNumber, bill.SupplierId != Guid.Empty ? bill.SupplierId : bill.VendorId != Guid.Empty ? bill.VendorId : null,
                    withheld, (dto.PaymentDate ?? DateTime.UtcNow), v.Currency, tenantId, userId);
            bill.Balance = Math.Round(bill.Balance - withheld, 2);
            bill.Status = bill.Balance <= 0 ? "Paid" : "PartiallyPaid";
            if (bill.Balance <= 0) bill.PaidDate = DateTime.UtcNow;
            bill.UpdatedAt = DateTime.UtcNow;
        }
        var balance = bill.Balance;
        v.PaymentId = paymentId;
        v.PaymentDate = dto.PaymentDate ?? DateTime.UtcNow;
        v.TransactionRef = dto.TransactionRef?.Trim();
        v.RemittanceRef = dto.RemittanceRef?.Trim();
        v.Status = balance <= 0 ? "Paid" : "Partially Paid";
        v.UpdatedBy = userId.ToString();
        v.UpdatedAt = DateTime.UtcNow;
        pi.Status = balance <= 0 ? "Paid" : "PartiallyPaid";
        pi.UpdatedBy = userId.ToString();
        pi.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return await GetVoucherAsync(v.Id, tenantId);
    }

    private static void ApplyVoucher(PaymentVoucher v, SavePaymentVoucherDto dto, decimal openBalance, decimal invoiceWithholding)
    {
        v.PaymentMethod = Pick(dto.PaymentMethod, PaymentMethods, "paymentMethod") ?? "Bank Transfer";
        v.BankAccountId = dto.BankAccountId == Guid.Empty ? null : dto.BankAccountId;
        v.PaymentDueDate = dto.PaymentDueDate ?? v.PaymentDueDate;
        v.ApprovedPayable = Math.Round(dto.ApprovedPayable ?? openBalance, 2);
        v.AdvancePaid = Math.Round(dto.AdvancePaid ?? 0, 2);
        v.Withholding = Math.Round(dto.Withholding ?? invoiceWithholding, 2);
        v.Remarks = string.IsNullOrWhiteSpace(dto.Remarks) ? v.Remarks : dto.Remarks.Trim();
        if (v.ApprovedPayable <= 0) throw ValidationException.ForField("approvedPayable", "Approved payable must be more than zero.");
        if (v.ApprovedPayable > openBalance)
            throw ValidationException.ForField("approvedPayable", $"Approved payable can't exceed the open balance {openBalance:N2}.");
        if (v.AdvancePaid < 0 || v.Withholding < 0) throw ValidationException.ForField("withholding", "Deductions can't be negative.");
        v.NetPayment = Math.Round(v.ApprovedPayable - v.AdvancePaid - v.Withholding, 2);
        if (v.NetPayment <= 0) throw ValidationException.ForField("withholding", "Advance and withholding leave nothing to pay.");
    }

    /// <summary>Links the approved match; with the gate on, a voucher without one waits in Pending Match.</summary>
    private async Task RefreshMatchAsync(PaymentVoucher v, Guid tenantId)
    {
        var approved = await _db.Set<ThreeWayMatch>().AsNoTracking()
            .Where(m => m.TenantId == tenantId && m.PurchaseInvoiceId == v.PurchaseInvoiceId && m.FinanceApproval == "Approved")
            .Select(m => (Guid?)m.Id).FirstOrDefaultAsync();
        v.MatchId = approved;
        if (!OpenVoucher.Contains(v.Status) && v.Status != "Approved for Payment") return;
        var raw = await _settings.GetValueAsync(SettingsCatalog.MatchBeforePaymentKey);
        var gateOn = bool.TryParse(raw, out var on) && on;
        if (gateOn && approved == null) v.Status = "Pending Match";
        else if (v.Status == "Pending Match") v.Status = "Pending Approval";
    }

    // ================= helpers =================

    private async Task<ERP.Domain.Finance.Bill?> OpenBillAsync(Guid purchaseInvoiceId, Guid tenantId) =>
        await _db.Bills.AsNoTracking()
            .Where(b => b.TenantId == tenantId && b.SourcePurchaseInvoiceId == purchaseInvoiceId
                        && b.Status != "Cancelled" && b.Status != "Voided" && b.Balance > 0)
            .OrderByDescending(b => b.CreatedAt).FirstOrDefaultAsync();

    private async Task<PaymentVoucher> LoadVoucherAsync(Guid id, Guid tenantId, bool tracked)
    {
        var q = _db.Set<PaymentVoucher>().Where(v => v.Id == id && v.TenantId == tenantId);
        if (!tracked) q = q.AsNoTracking();
        return await q.FirstOrDefaultAsync() ?? throw new NotFoundException("Payment voucher not found.");
    }

    private static bool Within(decimal actual, decimal expected, decimal tolPct)
    {
        if (expected == 0) return actual == 0;
        return Math.Abs(actual - expected) / Math.Abs(expected) * 100m <= tolPct;
    }

    /// <summary>actual may be below expected (partial invoice) but not above it beyond the tolerance.</summary>
    private static bool NotOver(decimal actual, decimal expected, decimal tolPct) =>
        actual <= expected * (1 + tolPct / 100m);

    private static string? Pick(string? value, IReadOnlyCollection<string> allowed, string field)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        return allowed.FirstOrDefault(a => a.Equals(value.Trim(), StringComparison.OrdinalIgnoreCase))
               ?? throw ValidationException.ForField(field, $"Must be one of: {string.Join(", ", allowed)}.");
    }

    private static string AppendNote(string? existing, string note) =>
        string.IsNullOrWhiteSpace(existing) ? note : existing + "\n" + note;

    private async Task<string> UserNameAsync(Guid userId)
    {
        var u = await _db.Users.AsNoTracking().Where(x => x.Id == userId)
            .Select(x => new { x.FirstName, x.LastName, x.Username }).FirstOrDefaultAsync();
        if (u == null) return userId.ToString();
        var full = $"{u.FirstName} {u.LastName}".Trim();
        return full.Length > 0 ? full : u.Username;
    }

    private async Task<List<ThreeWayMatchDto>> ToMatchDtosAsync(List<ThreeWayMatch> rows, Guid tenantId)
    {
        var piIds = rows.Select(r => r.PurchaseInvoiceId).Distinct().ToList();
        var poIds = rows.Select(r => r.PurchaseOrderId).Distinct().ToList();
        var vIds = rows.Select(r => r.VendorId).Distinct().ToList();
        var itemIds = rows.SelectMany(r => r.Lines).Select(l => l.ItemId).Distinct().ToList();
        var pis = await _db.PurchaseInvoices.AsNoTracking().Where(p => piIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.InvoiceNumber);
        var pos = await _db.PurchaseOrders.AsNoTracking().Where(p => poIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.PurchaseOrderNumber);
        var vendors = await _db.Vendors.AsNoTracking().Where(v => vIds.Contains(v.Id)).ToDictionaryAsync(v => v.Id, v => v.VendorName);
        var items = await _db.Items.AsNoTracking().Where(i => itemIds.Contains(i.Id) && i.TenantId == tenantId)
            .ToDictionaryAsync(i => i.Id, i => new { i.ItemCode, i.ItemName });
        return rows.Select(m => new ThreeWayMatchDto
        {
            Id = m.Id, MatchNumber = m.MatchNumber, PurchaseInvoiceId = m.PurchaseInvoiceId,
            VendorInvoiceNumber = pis.GetValueOrDefault(m.PurchaseInvoiceId), PurchaseOrderId = m.PurchaseOrderId,
            PurchaseOrderNumber = pos.GetValueOrDefault(m.PurchaseOrderId), VendorId = m.VendorId, VendorName = vendors.GetValueOrDefault(m.VendorId),
            GrnNumbers = m.GrnNumbers, PoAmount = m.PoAmount, GrnAcceptedValue = m.GrnAcceptedValue, InvoiceAmount = m.InvoiceAmount,
            PoVariance = m.PoVariance, GrnVariance = m.GrnVariance, QtyMatch = m.QtyMatch, PriceMatch = m.PriceMatch, TaxMatch = m.TaxMatch,
            DocumentsComplete = m.DocumentsComplete, TolerancePercent = m.TolerancePercent, Result = m.Result, Exception = m.Exception,
            Resolution = m.Resolution, CheckedBy = m.CheckedBy, CheckDate = m.CheckDate, FinanceApproval = m.FinanceApproval,
            ApprovedBy = m.ApprovedBy, ApprovalDate = m.ApprovalDate, ApprovalComments = m.ApprovalComments,
            Lines = m.Lines.Select(l => new ThreeWayMatchLineDto
            {
                ItemId = l.ItemId, ItemCode = items.GetValueOrDefault(l.ItemId)?.ItemCode, ItemName = items.GetValueOrDefault(l.ItemId)?.ItemName,
                PoQty = l.PoQty, GrnQty = l.GrnQty, InvoiceQty = l.InvoiceQty, PoPrice = l.PoPrice, InvoicePrice = l.InvoicePrice,
                QtyOk = l.QtyOk, PriceOk = l.PriceOk, Note = l.Note,
            }).ToList(),
        }).ToList();
    }

    private async Task<List<PaymentVoucherDto>> ToVoucherDtosAsync(List<PaymentVoucher> rows, Guid tenantId)
    {
        var piIds = rows.Select(r => r.PurchaseInvoiceId).Distinct().ToList();
        var poIds = rows.Where(r => r.PurchaseOrderId != null).Select(r => r.PurchaseOrderId!.Value).Distinct().ToList();
        var vIds = rows.Select(r => r.VendorId).Distinct().ToList();
        var mIds = rows.Where(r => r.MatchId != null).Select(r => r.MatchId!.Value).Distinct().ToList();
        var pis = await _db.PurchaseInvoices.AsNoTracking().Where(p => piIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.InvoiceNumber);
        var pos = await _db.PurchaseOrders.AsNoTracking().Where(p => poIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.PurchaseOrderNumber);
        var vendors = await _db.Vendors.AsNoTracking().Where(v => vIds.Contains(v.Id)).ToDictionaryAsync(v => v.Id, v => v.VendorName);
        var matches = await _db.Set<ThreeWayMatch>().AsNoTracking().Where(m => mIds.Contains(m.Id))
            .ToDictionaryAsync(m => m.Id, m => new { m.MatchNumber, m.GrnNumbers });
        return rows.Select(v => new PaymentVoucherDto
        {
            Id = v.Id, VoucherNumber = v.VoucherNumber, VendorId = v.VendorId, VendorName = vendors.GetValueOrDefault(v.VendorId),
            PurchaseInvoiceId = v.PurchaseInvoiceId, VendorInvoiceNumber = pis.GetValueOrDefault(v.PurchaseInvoiceId), BillId = v.BillId,
            PurchaseOrderId = v.PurchaseOrderId, PurchaseOrderNumber = v.PurchaseOrderId is Guid p ? pos.GetValueOrDefault(p) : null,
            MatchId = v.MatchId, MatchNumber = v.MatchId is Guid m ? matches.GetValueOrDefault(m)?.MatchNumber : null,
            GrnNumbers = v.MatchId is Guid m2 ? matches.GetValueOrDefault(m2)?.GrnNumbers : null,
            Currency = v.Currency, InvoiceTotal = v.InvoiceTotal, ApprovedPayable = v.ApprovedPayable, AdvancePaid = v.AdvancePaid,
            Withholding = v.Withholding, NetPayment = v.NetPayment, PaymentDueDate = v.PaymentDueDate, PaymentDate = v.PaymentDate,
            PaymentMethod = v.PaymentMethod, BankAccountId = v.BankAccountId, TransactionRef = v.TransactionRef,
            PreparedBy = v.PreparedBy, CheckedBy = v.CheckedBy, AuthorizedBy = v.AuthorizedBy, Status = v.Status,
            PaymentId = v.PaymentId, RemittanceRef = v.RemittanceRef, Remarks = v.Remarks,
        }).ToList();
    }
}
