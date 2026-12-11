using ERP.Application.Interfaces.Finance;
using ERP.Domain.Finance;
using ERP.Infrastructure.Database;
using ERP.Shared.DTOs.Finance;
using Microsoft.EntityFrameworkCore;

namespace ERP.Application.Finance;

/// <summary>General ledger journal list and control-account reconciliation.</summary>
public interface ILedgerReportService
{
    Task<LedgerJournalListDto> GetJournalsAsync(LedgerJournalQuery query, Guid tenantId);
    Task<IReadOnlyList<ControlAccountCardDto>> GetControlAccountsAsync(Guid tenantId, DateTime? asOf = null);
    Task<FinancialStatementsDto> GetStatementsAsync(Guid tenantId, DateTime from, DateTime to);
}

public class LedgerReportService : ILedgerReportService
{
    private static readonly (string Type, string Label, string? Route)[] Controls =
    [
        ("Bank", "Bank", "/m/finance/bank-accounts"),
        ("Cash", "Cash", null),
        ("Receivables", "Customers (receivables)", "/m/finance/invoices"),
        ("Payables", "Suppliers (payables)", "/m/finance/bills"),
        ("Employees", "Employees", "/m/payroll"),
        ("FixedAssets", "Fixed assets", "/m/finance/fixed-assets"),
        ("Inventory", "Inventory", "/m/inventory"),
        ("Tax", "Tax", "/m/finance/tax-codes"),
    ];

    private readonly ERPDbContext _db;
    private readonly IAccountingService _accounting;

    public LedgerReportService(ERPDbContext db, IAccountingService? accounting = null)
    {
        _db = db;
        _accounting = accounting ?? new AccountingService(new ApplicationJournalRepositoryAdapter(db), new ApplicationChartOfAccountRepositoryAdapter(db), db);
    }

    public async Task<FinancialStatementsDto> GetStatementsAsync(Guid tenantId, DateTime from, DateTime to)
    {
        var f = from.Date;
        var t = to.Date < f ? f : to.Date;
        var r = new FinancialStatementsDto { From = f, To = t };
        if (tenantId == Guid.Empty) return r;

        // Same roll-up as the chart tree: cumulative to To, before From, and the period itself.
        var asAt = (await _accounting.GetGlSummaryAsync(tenantId, null, t)).ToList();
        var before = (await _accounting.GetGlSummaryAsync(tenantId, null, f.AddDays(-1))).ToList();
        var period = (await _accounting.GetGlSummaryAsync(tenantId, f, t)).ToList();

        static bool Is(GlSummaryNodeDto n, params string[] types) => types.Any(x => string.Equals(n.AccountType, x, StringComparison.OrdinalIgnoreCase));
        static decimal Net(IEnumerable<GlSummaryNodeDto> roots, params string[] types) =>
            roots.Where(n => Is(n, types)).Sum(n => n.Debit - n.Credit);
        // Profit = income (credit) − expenses (debit) = −(net debit of income and expense accounts).
        decimal Profit(List<GlSummaryNodeDto> roots) => -Net(roots, "Revenue", "Income", "Expense");

        r.Assets = asAt.Where(n => Is(n, "Asset")).ToList();
        r.Liabilities = asAt.Where(n => Is(n, "Liability")).ToList();
        r.Equity = asAt.Where(n => Is(n, "Equity")).ToList();
        r.RetainedEarnings = Profit(before);
        r.ProfitForPeriod = Profit(period);
        // Statement totals use each section's natural sign so contra accounts reduce their section.
        r.TotalAssets = Net(asAt, "Asset");
        r.TotalLiabilities = -Net(asAt, "Liability");
        r.TotalEquity = -Net(asAt, "Equity") + r.RetainedEarnings + r.ProfitForPeriod;
        r.BalanceCheck = Math.Round(r.TotalAssets - r.TotalLiabilities - r.TotalEquity, 2);

        r.Income = period.Where(n => Is(n, "Revenue", "Income")).ToList();
        r.Expenses = period.Where(n => Is(n, "Expense")).ToList();
        r.TotalIncome = -Net(period, "Revenue", "Income");
        r.TotalExpenses = Net(period, "Expense");

        void Leaves(IEnumerable<GlSummaryNodeDto> ns)
        {
            foreach (var n in ns)
            {
                if (n.Children.Count > 0) { Leaves(n.Children); continue; }
                var net = n.Debit - n.Credit;
                if (net == 0) continue;
                r.TrialBalance.Add(new TrialBalanceRowDto
                {
                    AccountId = n.AccountId, AccountCode = n.AccountCode, AccountName = n.AccountName, AccountType = n.AccountType,
                    Debit = net > 0 ? net : 0, Credit = net < 0 ? -net : 0,
                });
            }
        }
        Leaves(asAt);
        r.TrialBalanceDebit = r.TrialBalance.Sum(x => x.Debit);
        r.TrialBalanceCredit = r.TrialBalance.Sum(x => x.Credit);
        return r;
    }

    public async Task<LedgerJournalListDto> GetJournalsAsync(LedgerJournalQuery query, Guid tenantId)
    {
        var result = new LedgerJournalListDto();
        if (tenantId == Guid.Empty) return result;

        var q = _db.Journals.AsNoTracking().Where(j => j.TenantId == tenantId);
        if (query.From.HasValue) { var f = query.From.Value.Date; q = q.Where(j => j.JournalDate >= f); }
        if (query.To.HasValue) { var t = query.To.Value.Date.AddDays(1); q = q.Where(j => j.JournalDate < t); }
        if (!string.IsNullOrWhiteSpace(query.Status)) q = q.Where(j => j.Status == query.Status);

        // Sources present in the period, before the source/search filters narrow it.
        result.Sources = (await q.Select(j => new { j.EntityReferenceTable, IsRev = j.ReversedFromJournalId != null }).Distinct().ToListAsync())
            .Select(x => x.IsRev ? "Reversal" : x.EntityReferenceTable ?? "Manual").Distinct().OrderBy(x => x).ToList();

        var source = query.Source?.Trim();
        if (!string.IsNullOrEmpty(source))
        {
            if (source.Equals("Manual", StringComparison.OrdinalIgnoreCase))
                q = q.Where(j => j.EntityReferenceTable == null && j.ReversedFromJournalId == null);
            else if (source.Equals("Reversal", StringComparison.OrdinalIgnoreCase))
                q = q.Where(j => j.ReversedFromJournalId != null);
            else
                q = q.Where(j => j.EntityReferenceTable == source && j.ReversedFromJournalId == null);
        }
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var s = query.Search.Trim();
            q = q.Where(j => j.JournalNumber.Contains(s) || (j.Description != null && j.Description.Contains(s)) || (j.ReferenceNo != null && j.ReferenceNo.Contains(s)));
        }

        result.TotalCount = await q.CountAsync();
        var take = Math.Clamp(query.Take, 1, 2000);
        var page = await q.OrderByDescending(j => j.JournalDate).ThenByDescending(j => j.CreatedAt).Take(take)
            .Select(j => new
            {
                j.JournalId, j.JournalNumber, j.JournalDate, j.Description, j.ReferenceNo, j.JournalType,
                j.EntityReferenceTable, j.EntityReferenceId, j.ReversedFromJournalId, j.Status,
            })
            .ToListAsync();
        var ids = page.Select(p => p.JournalId).ToList();
        var totals = await _db.JournalEntries.AsNoTracking().Where(e => ids.Contains(e.JournalId))
            .GroupBy(e => e.JournalId).Select(g => new { g.Key, Dr = g.Sum(x => x.Debit), Cr = g.Sum(x => x.Credit) })
            .ToDictionaryAsync(x => x.Key, x => (x.Dr, x.Cr));

        result.Items = page.Select(p =>
        {
            totals.TryGetValue(p.JournalId, out var t);
            return new LedgerJournalRowDto
            {
                JournalId = p.JournalId,
                JournalNumber = p.JournalNumber,
                Date = p.JournalDate,
                Narration = p.Description,
                ReferenceNo = p.ReferenceNo,
                JournalType = p.JournalType,
                Source = p.ReversedFromJournalId != null ? "Reversal" : p.EntityReferenceTable ?? "Manual",
                SourceTable = p.EntityReferenceTable,
                SourceId = p.EntityReferenceId,
                Status = p.Status,
                Debit = t.Dr,
                Credit = t.Cr,
            };
        }).ToList();
        result.TotalDebit = result.Items.Sum(i => i.Debit);
        result.TotalCredit = result.Items.Sum(i => i.Credit);
        return result;
    }

    public async Task<IReadOnlyList<ControlAccountCardDto>> GetControlAccountsAsync(Guid tenantId, DateTime? asOf = null)
    {
        if (tenantId == Guid.Empty) return Array.Empty<ControlAccountCardDto>();
        var end = (asOf ?? DateTime.UtcNow).Date.AddDays(1);
        var accounts = await _db.ChartOfAccounts.AsNoTracking().Where(a => a.TenantId == tenantId).ToListAsync();
        var sums = await _db.JournalEntries.AsNoTracking()
            .Where(e => e.TenantId == tenantId && JournalStatuses.InLedger.Contains(e.Journal.Status) && e.Journal.JournalDate < end)
            .GroupBy(e => e.AccountId)
            .Select(g => new { g.Key, Dr = g.Sum(x => x.Debit), Cr = g.Sum(x => x.Credit) })
            .ToDictionaryAsync(x => x.Key, x => x.Dr - x.Cr);
        var byParent = accounts.ToLookup(a => a.ParentAccountId);

        // Debit-minus-credit of an account and everything under it.
        decimal Net(ChartOfAccount a) => (sums.TryGetValue(a.AccountId, out var v) ? v : 0) + byParent[a.AccountId].Sum(Net);
        decimal Signed(ChartOfAccount a) => (a.NormalBalance ?? AccountingService.DefaultNormalBalance(a.AccountType)) == "Credit" ? -Net(a) : Net(a);

        var cards = new List<ControlAccountCardDto>();
        foreach (var (type, label, route) in Controls)
        {
            var mine = accounts.Where(a => string.Equals(a.ControlType, type, StringComparison.OrdinalIgnoreCase)).OrderBy(a => a.AccountCode).ToList();
            var card = new ControlAccountCardDto
            {
                ControlType = type,
                Label = label,
                ModuleRoute = route,
                Accounts = mine.Select(a => new ControlAccountRefDto { AccountId = a.AccountId, AccountCode = a.AccountCode, AccountName = a.AccountName, Balance = Signed(a) }).ToList(),
            };
            card.Balance = card.Accounts.Sum(a => a.Balance);
            var mineIds = mine.Select(a => a.AccountId).ToHashSet();
            List<SubledgerRecordDto>? records = type switch
            {
                "Bank" => await _db.BankAccounts.AsNoTracking()
                    .Where(b => b.TenantId == tenantId && b.IsActive)
                    .Select(b => new { b.Id, b.AccountName, b.AccountNumber, b.GLAccountId, b.Balance }).ToListAsync()
                    .ContinueWith(t => t.Result
                        .Where(b => mineIds.Count == 0 || mineIds.Contains(b.GLAccountId) || IsUnder(b.GLAccountId, mineIds, accounts))
                        .Select(b => new SubledgerRecordDto { Id = b.Id, Name = b.AccountName, Code = b.AccountNumber, Balance = b.Balance }).ToList()),
                "Receivables" => await (from i in _db.Invoices.AsNoTracking()
                                        where i.TenantId == tenantId && i.Balance != 0 && i.Status != "Draft" && i.Status != "Cancelled"
                                        group i by i.CustomerId into g
                                        select new { g.Key, Total = g.Sum(x => x.Balance) }).ToListAsync()
                    .ContinueWith(t => t.Result.Select(x => new SubledgerRecordDto { Id = x.Key, Balance = x.Total }).ToList()),
                "Payables" => await (from b in _db.Bills.AsNoTracking()
                                     where b.TenantId == tenantId && b.Balance != 0 && b.Status != "Draft" && b.Status != "Cancelled"
                                     group b by b.VendorId into g
                                     select new { g.Key, Total = g.Sum(x => x.Balance) }).ToListAsync()
                    .ContinueWith(t => t.Result.Select(x => new SubledgerRecordDto { Id = x.Key, Balance = x.Total }).ToList()),
                "FixedAssets" => await _db.FixedAssets.AsNoTracking()
                    .Where(f => f.TenantId == tenantId && f.Status != "Disposed")
                    .Select(f => new SubledgerRecordDto { Id = f.AssetId, Name = f.AssetName, Code = f.AssetCode, Balance = f.PurchaseCost })
                    .ToListAsync(),
                _ => null,
            };
            if (records != null)
            {
                if (type == "Receivables") await NameAsync(records, _db.Customers.AsNoTracking().Where(c => c.TenantId == tenantId).Select(c => new { c.Id, Name = c.CustomerName }).ToDictionaryAsync(c => c.Id, c => c.Name));
                if (type == "Payables") await NameAsync(records, _db.Vendors.AsNoTracking().Where(v => v.TenantId == tenantId).Select(v => new { v.Id, Name = v.VendorName }).ToDictionaryAsync(v => v.Id, v => v.Name));
                card.HasSubledger = true;
                card.Records = records.OrderByDescending(r => Math.Abs(r.Balance)).ToList();
                card.SubledgerTotal = Math.Round(records.Sum(r => r.Balance), 2);
                card.Unassigned = Math.Round(card.Balance - card.SubledgerTotal, 2);
                card.Reconciled = card.Unassigned == 0;
            }
            cards.Add(card);
        }
        return cards;
    }

    private static bool IsUnder(Guid accountId, HashSet<Guid> roots, List<ChartOfAccount> all)
    {
        var a = all.FirstOrDefault(x => x.AccountId == accountId);
        for (var guard = 0; a?.ParentAccountId != null && guard < 64; guard++)
        {
            if (roots.Contains(a.ParentAccountId.Value)) return true;
            a = all.FirstOrDefault(x => x.AccountId == a.ParentAccountId);
        }
        return false;
    }

    private static async Task NameAsync(List<SubledgerRecordDto> records, Task<Dictionary<Guid, string>> names)
    {
        var map = await names;
        foreach (var r in records) r.Name = map.TryGetValue(r.Id, out var n) ? n : "Unknown";
    }
}
