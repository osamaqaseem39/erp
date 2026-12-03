using ERP.Domain.Finance;
using ERP.Infrastructure.Database;
using ERP.Shared.DTOs.Finance;
using Microsoft.EntityFrameworkCore;

namespace ERP.Application.Finance;

/// <summary>General ledger journal list, control-account reconciliation and division (cost centre) profit.</summary>
public interface ILedgerReportService
{
    Task<LedgerJournalListDto> GetJournalsAsync(LedgerJournalQuery query, Guid tenantId);
    Task<IReadOnlyList<ControlAccountCardDto>> GetControlAccountsAsync(Guid tenantId, DateTime? asOf = null);
    Task<DivisionsReportDto> GetDivisionsAsync(Guid tenantId, DateTime? from, DateTime? to);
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

    public LedgerReportService(ERPDbContext db) => _db = db;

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
            .Where(e => e.TenantId == tenantId && e.Journal.Status == "Posted" && e.Journal.JournalDate < end)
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

    public async Task<DivisionsReportDto> GetDivisionsAsync(Guid tenantId, DateTime? from, DateTime? to)
    {
        var report = new DivisionsReportDto { From = from?.Date, To = to?.Date };
        if (tenantId == Guid.Empty) return report;
        var q = _db.JournalEntries.AsNoTracking().Where(e => e.TenantId == tenantId && e.Journal.Status == "Posted");
        if (from.HasValue) { var f = from.Value.Date; q = q.Where(e => e.Journal.JournalDate >= f); }
        if (to.HasValue) { var t = to.Value.Date.AddDays(1); q = q.Where(e => e.Journal.JournalDate < t); }

        var rows = await (from e in q
                          join a in _db.ChartOfAccounts.AsNoTracking().Where(a => a.TenantId == tenantId) on e.AccountId equals a.AccountId
                          where a.AccountType == "Revenue" || a.AccountType == "Income" || a.AccountType == "Expense"
                          group new { e.Debit, e.Credit } by new { e.CostCenterId, IsRevenue = a.AccountType != "Expense" } into g
                          select new { g.Key.CostCenterId, g.Key.IsRevenue, Dr = g.Sum(x => x.Debit), Cr = g.Sum(x => x.Credit) })
                         .ToListAsync();
        var centres = await _db.CostCenters.AsNoTracking().Where(c => c.TenantId == tenantId)
            .Select(c => new { c.CostCenterId, c.CostCenterName, c.CostCenterCode }).ToListAsync();

        report.Items = rows.GroupBy(r => r.CostCenterId).Select(g =>
        {
            var c = centres.FirstOrDefault(x => x.CostCenterId == g.Key);
            var revenue = g.Where(x => x.IsRevenue).Sum(x => x.Cr - x.Dr);
            var expenses = g.Where(x => !x.IsRevenue).Sum(x => x.Dr - x.Cr);
            return Row(g.Key, g.Key == null ? "No cost centre" : c?.CostCenterName ?? "Unknown cost centre", c?.CostCenterCode, revenue, expenses);
        })
        .OrderBy(r => r.CostCenterId == null).ThenBy(r => r.Code).ThenBy(r => r.Name).ToList();
        report.Total = Row(null, "Total", null, report.Items.Sum(i => i.Revenue), report.Items.Sum(i => i.Expenses));
        return report;
    }

    private static DivisionRowDto Row(Guid? id, string name, string? code, decimal revenue, decimal expenses)
    {
        var profit = revenue - expenses;
        return new DivisionRowDto
        {
            CostCenterId = id, Name = name, Code = code, Revenue = revenue, Expenses = expenses, Profit = profit,
            MarginPercent = revenue == 0 ? null : Math.Round(profit / revenue * 100, 1),
        };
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
