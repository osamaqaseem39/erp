using ERP.Application.Interfaces.Finance;
using ERP.Domain.Finance;
using ERP.Infrastructure.Database;
using ERP.Shared.Abstractions;
using ERP.Shared.DTOs.Finance;
using ERP.Shared.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace ERP.Application.Finance;

/// <summary>
/// Posts invoices, bills and payments to the ledger through the account mappings.
/// One live journal per document: posting again returns the same journal, and voiding reverses it.
/// </summary>
public interface IDocumentPostingService
{
    Task<Guid> PostInvoiceAsync(Guid invoiceId, Guid tenantId, Guid userId);
    Task<Guid> PostBillAsync(Guid billId, Guid tenantId, Guid userId);
    Task<Guid> PostPaymentAsync(Guid paymentId, Guid tenantId, Guid userId);
    /// <summary>Withholding tax deducted on a supplier payment: Dr Accounts payable / Cr Withholding tax payable.</summary>
    Task<Guid> PostWithholdingAsync(Guid voucherId, string voucherNumber, Guid? supplierId, decimal amount, DateTime date, string? currency, Guid tenantId, Guid userId);
    /// <summary>Dr Cost of goods sold / Cr Inventory for stock issued to a customer. A zero cost writes nothing.</summary>
    Task<Guid> PostStockIssueAsync(string sourceTable, Guid sourceId, string number, DateTime date, decimal cost, Guid tenantId, Guid userId);
    /// <summary>
    /// Stock written on (value &gt; 0: Dr Inventory / Cr Stock adjustments) or off (value &lt; 0: the reverse) by an
    /// adjustment. The offset uses the StockAdjustment mapping, else Cost of goods sold. A zero value writes nothing.
    /// </summary>
    Task<Guid> PostStockAdjustmentAsync(Guid adjustmentId, string number, DateTime date, decimal value, Guid tenantId, Guid userId);
    /// <summary>Reverses the document's live journal, if it has one. Returns the number reversed.</summary>
    Task<int> ReverseAsync(string sourceTable, Guid sourceId, Guid tenantId, Guid userId, string? reason = null);
    Task<PostingBackfillResultDto> BackfillAsync(Guid tenantId, Guid userId, bool dryRun);
}

public class DocumentPostingService : IDocumentPostingService
{
    public const string Invoices = "Invoices";
    public const string Bills = "Bills";
    public const string Payments = "Payments";
    public const string DispatchAdvices = "DispatchAdvices";
    public const string StockAdjustments = "StockAdjustments";
    public const string PaymentVouchers = "PaymentVouchers";

    private static readonly string[] PostedInvoiceStatuses = ["Posted", "Issued", "Sent", "Paid", "PartiallyPaid", "Overdue"];
    private static readonly string[] PostedPaymentStatuses = ["Completed", "Reconciled"];

    private readonly ERPDbContext _db;
    private readonly IAccountingService _accounting;
    private readonly IAuditContext? _caller;

    public DocumentPostingService(ERPDbContext db, IAccountingService? accounting = null, IAuditContext? caller = null)
    {
        _db = db;
        _accounting = accounting ?? new AccountingService(new ApplicationJournalRepositoryAdapter(db), new ApplicationChartOfAccountRepositoryAdapter(db), db);
        _caller = caller;
    }

    private record Line(Guid AccountId, decimal Debit, decimal Credit, string Narration, string? Table = null, Guid? RefId = null);

    public async Task<Guid> PostInvoiceAsync(Guid invoiceId, Guid tenantId, Guid userId)
    {
        var inv = await _db.Invoices.AsNoTracking().FirstOrDefaultAsync(i => i.TenantId == tenantId && (i.Id == invoiceId || i.InvoiceId == invoiceId))
            ?? throw new NotFoundException("Invoice not found.");
        var id = Key(inv.Id, inv.InvoiceId);
        var live = await LiveJournalAsync(Invoices, id, tenantId);
        if (live != null) return live.Value;

        var date = inv.InvoiceDate == default ? DateTime.UtcNow.Date : inv.InvoiceDate.Date;
        var ar = await RequireAsync(AccountPurposes.AccountsReceivable, tenantId, date);
        var tax = Math.Round(Math.Max(0, inv.TaxTotal), 2);
        var total = Math.Round(inv.TotalAmount, 2);
        if (total <= 0) throw new ValidationException("An invoice with no total can't be posted to the ledger.");

        var lines = new List<Line> { new(ar, total, 0, $"Invoice {inv.InvoiceNumber}", "Customers", inv.CustomerId == Guid.Empty ? null : inv.CustomerId) };
        if (tax > 0) lines.Add(new(await RequireAsync(AccountPurposes.OutputTax, tenantId, date), 0, tax, $"Output tax — {inv.InvoiceNumber}"));
        var docLines = await _db.InvoiceLines.AsNoTracking().Where(l => l.InvoiceId == id)
            .Select(l => new { l.GLAccountId, l.LineTotal }).ToListAsync();
        lines.AddRange(await SplitAsync(docLines.Select(l => (l.GLAccountId, l.LineTotal)), total - tax, false,
            AccountPurposes.SalesRevenue, tenantId, date, $"Sales — {inv.InvoiceNumber}"));

        return await CreateAsync(tenantId, userId, Invoices, id, "Sales", date, $"Invoice {inv.InvoiceNumber}", inv.InvoiceNumber, inv.CurrencyCode, lines);
    }

    public async Task<Guid> PostBillAsync(Guid billId, Guid tenantId, Guid userId)
    {
        var bill = await _db.Bills.AsNoTracking().FirstOrDefaultAsync(b => b.TenantId == tenantId && (b.Id == billId || b.BillId == billId))
            ?? throw new NotFoundException("Bill not found.");
        var id = Key(bill.Id, bill.BillId);
        var live = await LiveJournalAsync(Bills, id, tenantId);
        if (live != null) return live.Value;

        var date = bill.BillDate == default ? DateTime.UtcNow.Date : bill.BillDate.Date;
        var ap = await RequireAsync(AccountPurposes.AccountsPayable, tenantId, date);
        var tax = Math.Round(Math.Max(0, bill.TaxTotal != 0 ? bill.TaxTotal : bill.TaxAmount), 2);
        var total = Math.Round(bill.TotalAmount, 2);
        if (total <= 0) throw new ValidationException("A bill with no total can't be posted to the ledger.");
        var supplier = bill.SupplierId != Guid.Empty ? bill.SupplierId : bill.VendorId;

        var lines = new List<Line> { new(ap, 0, total, $"Bill {bill.BillNumber}", "Suppliers", supplier == Guid.Empty ? null : supplier) };
        if (tax > 0) lines.Add(new(await RequireAsync(AccountPurposes.InputTax, tenantId, date), tax, 0, $"Input tax — {bill.BillNumber}"));
        var docLines = await _db.BillLines.AsNoTracking().Where(l => l.BillId == id)
            .Select(l => new { l.GLAccountId, l.LineTotal }).ToListAsync();
        // Bills without a line account fall back to the Inventory mapping (purchases).
        lines.AddRange(await SplitAsync(docLines.Select(l => (l.GLAccountId, l.LineTotal)), total - tax, true,
            AccountPurposes.Inventory, tenantId, date, $"Purchases — {bill.BillNumber}"));

        return await CreateAsync(tenantId, userId, Bills, id, "Purchase", date, $"Bill {bill.BillNumber}", bill.BillNumber, bill.CurrencyCode, lines);
    }

    public async Task<Guid> PostWithholdingAsync(Guid voucherId, string voucherNumber, Guid? supplierId, decimal amount, DateTime date, string? currency, Guid tenantId, Guid userId)
    {
        var live = await LiveJournalAsync(PaymentVouchers, voucherId, tenantId);
        if (live != null) return live.Value;
        amount = Math.Round(amount, 2);
        if (amount <= 0) throw new ValidationException("There is no withholding tax to post.");
        date = (date == default ? DateTime.UtcNow : date).Date;
        var ap = await RequireAsync(AccountPurposes.AccountsPayable, tenantId, date);
        var wht = await RequireAsync(AccountPurposes.WithholdingTaxPayable, tenantId, date);
        var who = supplierId ?? Guid.Empty;
        var lines = new List<Line>
        {
            new(ap, amount, 0, $"Withholding tax — {voucherNumber}", who == Guid.Empty ? null : "Suppliers", who == Guid.Empty ? null : who),
            new(wht, 0, amount, $"Withholding tax — {voucherNumber}"),
        };
        return await CreateAsync(tenantId, userId, PaymentVouchers, voucherId, "Payment", date, $"Withholding tax {voucherNumber}", voucherNumber, currency, lines);
    }

    public async Task<Guid> PostPaymentAsync(Guid paymentId, Guid tenantId, Guid userId)
    {
        var p = await _db.Payments.AsNoTracking().FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == paymentId)
            ?? throw new NotFoundException("Payment not found.");
        var live = await LiveJournalAsync(Payments, p.Id, tenantId);
        if (live != null) return live.Value;

        var amount = Math.Round(p.Amount, 2);
        if (amount <= 0) throw new ValidationException("A payment with no amount can't be posted to the ledger.");
        var date = (p.PaymentDate == default ? DateTime.UtcNow : p.PaymentDate).Date;

        // Money side: the bank account's ledger account, else Cash for cash payments, else bank clearing.
        Guid money = Guid.Empty;
        if (p.BankAccountId is { } bankId && bankId != Guid.Empty)
            money = await _db.BankAccounts.AsNoTracking().Where(b => b.Id == bankId && b.TenantId == tenantId).Select(b => b.GLAccountId).FirstOrDefaultAsync();
        if (money == Guid.Empty)
            money = await RequireAsync(IsCash(p) ? AccountPurposes.Cash : AccountPurposes.BankClearing, tenantId, date);

        var received = (p.RelatedInvoiceId ?? Guid.Empty) != Guid.Empty || ((p.CustomerId ?? Guid.Empty) != Guid.Empty && (p.RelatedBillId ?? Guid.Empty) == Guid.Empty);
        var paid = !received && ((p.RelatedBillId ?? Guid.Empty) != Guid.Empty || (p.SupplierId ?? Guid.Empty) != Guid.Empty);
        if (!received && !paid)
            throw new ValidationException("The payment isn't linked to a customer, supplier, invoice or bill, so it can't be posted.");

        var label = string.IsNullOrWhiteSpace(p.PaymentNumber) ? "Payment" : p.PaymentNumber;
        List<Line> lines;
        if (received)
        {
            var ar = await RequireAsync(AccountPurposes.AccountsReceivable, tenantId, date);
            var who = p.CustomerId ?? Guid.Empty;
            lines = [new(money, amount, 0, $"Receipt {label}"), new(ar, 0, amount, $"Receipt {label}", who == Guid.Empty ? Invoices : "Customers", who == Guid.Empty ? p.RelatedInvoiceId : who)];
        }
        else
        {
            var ap = await RequireAsync(AccountPurposes.AccountsPayable, tenantId, date);
            var who = p.SupplierId ?? Guid.Empty;
            lines = [new(ap, amount, 0, $"Payment {label}", who == Guid.Empty ? Bills : "Suppliers", who == Guid.Empty ? p.RelatedBillId : who), new(money, 0, amount, $"Payment {label}")];
        }
        return await CreateAsync(tenantId, userId, Payments, p.Id, received ? "Receipt" : "Payment", date, $"{(received ? "Receipt" : "Payment")} {label}", p.ReferenceNumber ?? p.Reference, p.CurrencyCode, lines);
    }

    public async Task<Guid> PostStockIssueAsync(string sourceTable, Guid sourceId, string number, DateTime date, decimal cost, Guid tenantId, Guid userId)
    {
        var live = await LiveJournalAsync(sourceTable, sourceId, tenantId);
        if (live != null) return live.Value;
        cost = Math.Round(cost, 2);
        if (cost <= 0) return Guid.Empty;

        var cogs = await RequireAsync(AccountPurposes.CostOfGoodsSold, tenantId, date);
        var inventory = await RequireAsync(AccountPurposes.Inventory, tenantId, date);
        var currency = await _db.Companies.AsNoTracking().Where(c => c.TenantId == tenantId).Select(c => c.Currency).FirstOrDefaultAsync();
        var lines = new List<Line>
        {
            new(cogs, cost, 0, $"Cost of goods sold — {number}"),
            new(inventory, 0, cost, $"Stock issued — {number}"),
        };
        return await CreateAsync(tenantId, userId, sourceTable, sourceId, "Stock", date, $"Dispatch {number}", number, currency, lines);
    }

    public async Task<Guid> PostStockAdjustmentAsync(Guid adjustmentId, string number, DateTime date, decimal value, Guid tenantId, Guid userId)
    {
        var live = await LiveJournalAsync(StockAdjustments, adjustmentId, tenantId);
        if (live != null) return live.Value;
        value = Math.Round(value, 2);
        if (value == 0) return Guid.Empty;

        var inventory = await RequireAsync(AccountPurposes.Inventory, tenantId, date);
        var offset = await _db.AccountDefaults.ResolveAccountIdAsync(AccountPurposes.StockAdjustment, tenantId, date) is { } a && a != Guid.Empty
            ? a
            : await RequireAsync(AccountPurposes.CostOfGoodsSold, tenantId, date);
        var amount = Math.Abs(value);
        var lines = value > 0
            ? new List<Line> { new(inventory, amount, 0, $"Stock added — {number}"), new(offset, 0, amount, $"Stock adjustment — {number}") }
            : new List<Line> { new(offset, amount, 0, $"Stock adjustment — {number}"), new(inventory, 0, amount, $"Stock written off — {number}") };
        return await CreateAsync(tenantId, userId, StockAdjustments, adjustmentId, "Stock", date, $"Stock adjustment {number}", number, null, lines);
    }

    public async Task<int> ReverseAsync(string sourceTable, Guid sourceId, Guid tenantId, Guid userId, string? reason = null)
    {
        var ids = await _db.Journals.AsNoTracking()
            .Where(j => j.TenantId == tenantId && j.EntityReferenceTable == sourceTable && j.EntityReferenceId == sourceId
                && j.Status == "Posted" && j.ReversedFromJournalId == null)
            .Select(j => j.JournalId).ToListAsync();
        var n = 0;
        foreach (var id in ids)
        {
            await PeriodGuard.EnsureOpenAsync(_db, tenantId, DateTime.UtcNow.Date, _caller?.CanBackdate == true);
            if (await _accounting.ReverseJournalAsync(id, tenantId, userId, reason ?? "Document voided", DateTime.UtcNow.Date) != Guid.Empty) n++;
        }
        return n;
    }

    public async Task<PostingBackfillResultDto> BackfillAsync(Guid tenantId, Guid userId, bool dryRun)
    {
        var r = new PostingBackfillResultDto { DryRun = dryRun };
        var posted = await _db.Journals.AsNoTracking()
            .Where(j => j.TenantId == tenantId && j.EntityReferenceId != null
                && (j.EntityReferenceTable == Invoices || j.EntityReferenceTable == Bills || j.EntityReferenceTable == Payments))
            .Select(j => j.EntityReferenceId!.Value).ToListAsync();
        var done = posted.ToHashSet();

        var invoices = (await _db.Invoices.AsNoTracking().Where(i => i.TenantId == tenantId && PostedInvoiceStatuses.Contains(i.Status))
            .Select(i => new { i.Id, i.InvoiceId, i.InvoiceNumber }).ToListAsync())
            .Where(i => !done.Contains(Key(i.Id, i.InvoiceId))).ToList();
        var bills = (await _db.Bills.AsNoTracking().Where(b => b.TenantId == tenantId && PostedInvoiceStatuses.Contains(b.Status))
            .Select(b => new { b.Id, b.BillId, b.BillNumber }).ToListAsync())
            .Where(b => !done.Contains(Key(b.Id, b.BillId))).ToList();
        var payments = await _db.Payments.AsNoTracking().Where(p => p.TenantId == tenantId && PostedPaymentStatuses.Contains(p.Status) && !done.Contains(p.Id))
            .Select(p => new { p.Id, p.PaymentNumber }).ToListAsync();

        async Task Run(string table, Guid id, string number, Func<Task<Guid>> post)
        {
            r.Found++;
            if (dryRun) { r.Items.Add(new() { SourceTable = table, SourceId = id, Number = number, Result = "Would post" }); return; }
            try
            {
                var j = await post();
                r.Posted++;
                r.Items.Add(new() { SourceTable = table, SourceId = id, Number = number, JournalId = j, Result = "Posted" });
            }
            catch (ERPException ex)
            {
                _db.ChangeTracker.Clear();
                r.Skipped++;
                r.Items.Add(new() { SourceTable = table, SourceId = id, Number = number, Result = ex.Message });
            }
        }

        foreach (var i in invoices) await Run(Invoices, Key(i.Id, i.InvoiceId), i.InvoiceNumber, () => PostInvoiceAsync(Key(i.Id, i.InvoiceId), tenantId, userId));
        foreach (var b in bills) await Run(Bills, Key(b.Id, b.BillId), b.BillNumber, () => PostBillAsync(Key(b.Id, b.BillId), tenantId, userId));
        foreach (var p in payments) await Run(Payments, p.Id, p.PaymentNumber, () => PostPaymentAsync(p.Id, tenantId, userId));
        return r;
    }

    // ---------------------------------------------------------------------------------------------

    private static Guid Key(Guid id, Guid docId) => docId != Guid.Empty ? docId : id;

    private static bool IsCash(Payment p) =>
        string.Equals(p.PaymentMethod, "Cash", StringComparison.OrdinalIgnoreCase) || string.Equals(p.PaymentType, "Cash", StringComparison.OrdinalIgnoreCase);

    private async Task<Guid?> LiveJournalAsync(string table, Guid id, Guid tenantId) =>
        await _db.Journals.AsNoTracking()
            .Where(j => j.TenantId == tenantId && j.EntityReferenceTable == table && j.EntityReferenceId == id
                && j.Status == "Posted" && j.ReversedFromJournalId == null)
            .Select(j => (Guid?)j.JournalId).FirstOrDefaultAsync();

    private async Task<Guid> RequireAsync(string purpose, Guid tenantId, DateTime date)
    {
        var id = await _db.AccountDefaults.ResolveAccountIdAsync(purpose, tenantId, date);
        return id is { } g && g != Guid.Empty ? g : throw new MissingMappingException(purpose);
    }

    /// <summary>
    /// Splits the net amount over the documents' line accounts (lines without a valid posting account
    /// use the fallback mapping); the last line absorbs rounding so the journal always balances.
    /// </summary>
    private async Task<List<Line>> SplitAsync(IEnumerable<(Guid Account, decimal Amount)> docLines, decimal net, bool debit,
        string fallbackPurpose, Guid tenantId, DateTime date, string narration)
    {
        var raw = docLines.Where(l => l.Amount != 0).ToList();
        var ids = raw.Select(l => l.Account).Where(a => a != Guid.Empty).Distinct().ToList();
        var valid = (await _db.ChartOfAccounts.AsNoTracking()
            .Where(a => a.TenantId == tenantId && ids.Contains(a.AccountId) && a.IsActive)
            .Select(a => new { a.AccountId, IsGroup = _db.ChartOfAccounts.Any(c => c.ParentAccountId == a.AccountId) })
            .ToListAsync()).Where(a => !a.IsGroup).Select(a => a.AccountId).ToHashSet();

        Guid? fallback = null;
        async Task<Guid> Fallback() => fallback ??= await RequireAsync(fallbackPurpose, tenantId, date);

        var groups = new Dictionary<Guid, decimal>();
        foreach (var l in raw)
        {
            var acc = valid.Contains(l.Account) ? l.Account : await Fallback();
            groups[acc] = groups.GetValueOrDefault(acc) + l.Amount;
        }
        if (groups.Count == 0 || groups.Values.Sum() <= 0) groups = new() { [await Fallback()] = net };

        // Scale to the document's net (lines can be before discounts) and round; last absorbs the rest.
        var sum = groups.Values.Sum();
        var result = new List<Line>();
        decimal used = 0;
        var keys = groups.Keys.ToList();
        for (var i = 0; i < keys.Count; i++)
        {
            var amt = i == keys.Count - 1 ? net - used : Math.Round(net * groups[keys[i]] / sum, 2);
            used += amt;
            if (amt == 0) continue;
            result.Add(debit ? new(keys[i], amt, 0, narration) : new(keys[i], 0, amt, narration));
        }
        return result;
    }

    private async Task<Guid> CreateAsync(Guid tenantId, Guid userId, string table, Guid sourceId, string type, DateTime date,
        string description, string? reference, string? currency, List<Line> lines)
    {
        // Negative amounts flip sides; drop zeros.
        lines = lines.Select(l => l.Debit < 0 || l.Credit < 0 ? l with { Debit = Math.Max(0, -l.Credit) + Math.Max(0, l.Debit), Credit = Math.Max(0, -l.Debit) + Math.Max(0, l.Credit) } : l)
            .Where(l => l.Debit != 0 || l.Credit != 0).ToList();
        var dr = lines.Sum(l => l.Debit);
        var cr = lines.Sum(l => l.Credit);
        if (dr != cr) throw new ValidationException($"The {table.TrimEnd('s').ToLowerInvariant()} doesn't balance (debits {dr:0.00}, credits {cr:0.00}).");

        await PeriodGuard.EnsureOpenAsync(_db, tenantId, date, _caller?.CanBackdate == true);

        // Unique key per attempt: a retry after a reversal posts afresh; two concurrent posts collide on the index.
        var attempt = await _db.Journals.CountAsync(j => j.TenantId == tenantId && j.EntityReferenceTable == table && j.EntityReferenceId == sourceId && j.ReversedFromJournalId == null);
        // A document without a currency is in the company's currency (never a hard-coded one: FIN-014).
        if (string.IsNullOrWhiteSpace(currency))
            currency = await _db.Companies.AsNoTracking().Where(c => c.TenantId == tenantId && !string.IsNullOrEmpty(c.Currency))
                .Select(c => c.Currency).FirstOrDefaultAsync();
        var id = Guid.NewGuid();
        var journal = new Journal
        {
            Id = id,
            JournalId = id,
            TenantId = tenantId,
            JournalType = type,
            JournalDate = date,
            Description = description,
            ReferenceNo = string.IsNullOrWhiteSpace(reference) ? null : reference.Trim(),
            ReferenceDate = date,
            CurrencyCode = string.IsNullOrWhiteSpace(currency) ? "USD" : currency.Trim().ToUpperInvariant(),
            ExchangeRate = 1m,
            EntityReferenceTable = table,
            EntityReferenceId = sourceId,
            Status = "Draft",
            JournalNumber = $"{type[..Math.Min(3, type.Length)].ToUpperInvariant()}-{DateTime.UtcNow:yyMM}-{id.ToString("N")[..6].ToUpperInvariant()}",
            IdempotencyKey = $"{table}:{sourceId:N}:{attempt}",
            CreatedBy = userId.ToString(),
            CreatedAt = DateTime.UtcNow,
            TotalDebit = dr,
            TotalCredit = cr,
        };
        _db.Journals.Add(journal);
        var at = DateTime.UtcNow;
        for (var i = 0; i < lines.Count; i++)
        {
            var l = lines[i];
            _db.JournalEntries.Add(new JournalEntry
            {
                Id = Guid.NewGuid(),
                EntryId = Guid.NewGuid(),
                JournalId = id,
                TenantId = tenantId,
                AccountId = l.AccountId,
                Debit = l.Debit,
                Credit = l.Credit,
                Narration = l.Narration,
                EntityReferenceTable = l.Table ?? table,
                EntityReferenceId = l.RefId ?? sourceId,
                EntryDate = date,
                CreatedBy = userId,
                CreatedAt = at.AddTicks(i),
            });
        }
        try { await _db.SaveChangesAsync(); }
        catch (DbUpdateException)
        {
            _db.ChangeTracker.Clear();
            var winner = await LiveJournalAsync(table, sourceId, tenantId);
            if (winner != null) return winner.Value;
            throw;
        }

        if (await _accounting.PostJournalAsync(id, tenantId, userId, allowPostWithoutApprove: true) == Guid.Empty)
            throw new ValidationException("The journal was saved as a draft but couldn't be posted (no open fiscal year or period covers the date?).");
        return id;
    }
}
