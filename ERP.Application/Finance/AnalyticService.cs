using ERP.Domain.Finance;
using ERP.Infrastructure.Database;
using ERP.Shared.DTOs.Finance;
using Microsoft.EntityFrameworkCore;

namespace ERP.Application.Finance;

/// <summary>
/// Analytic distribution: journal lines split across cost centers and projects, and the report by target.
/// Posted and reversed journals both count (a reversal posts the opposite lines with the same splits), so a
/// reversed journal nets to zero. A line without splits for a dimension counts 100% to its own
/// CostCenterId / ProjectId, if set.
/// </summary>
public class AnalyticService
{
    private static readonly string[] CountedStatuses = ["Posted", "Reversed"];
    private static readonly string[] IncomeTypes = ["revenue", "income", "otherincome"];
    private static readonly string[] ExpenseTypes = ["expense", "expenses", "costofsales", "costofgoodssold", "cogs", "otherexpense"];

    private readonly ERPDbContext _db;

    public AnalyticService(ERPDbContext db) => _db = db;

    /// <summary>Null when the splits are valid; otherwise the reason.</summary>
    public static async Task<string?> ValidateAsync(ERPDbContext db, Guid tenantId, IReadOnlyCollection<AnalyticSplitDto>? splits)
    {
        if (splits == null || splits.Count == 0) return null;
        foreach (var s in splits)
        {
            var dim = AnalyticDimensions.Normalize(s.Dimension);
            if (dim == null) return $"Unknown analytic dimension '{s.Dimension}'. Use CostCenter or Project.";
            if (s.TargetId == Guid.Empty) return "Each analytic split needs a cost center or project.";
            if (s.Percentage <= 0 || s.Percentage > 100) return "Each analytic percentage must be above 0 and at most 100.";
        }
        foreach (var g in splits.GroupBy(s => AnalyticDimensions.Normalize(s.Dimension)!))
        {
            if (g.Sum(s => s.Percentage) > 100) return $"{g.Key} percentages add up to more than 100.";
            if (g.Select(s => s.TargetId).Distinct().Count() != g.Count()) return $"The same {g.Key} appears twice on one line.";
            var ids = g.Select(s => s.TargetId).ToList();
            var found = g.Key == AnalyticDimensions.CostCenter
                ? await db.CostCenters.CountAsync(c => c.TenantId == tenantId && ids.Contains(c.CostCenterId))
                : await db.Projects.CountAsync(p => p.TenantId == tenantId && ids.Contains(p.Id));
            if (found != ids.Count) return $"A {g.Key} on this line does not exist.";
        }
        return null;
    }

    /// <summary>Replaces a line's splits. Call <see cref="ValidateAsync"/> first. Does not save.</summary>
    public static async Task ReplaceAsync(ERPDbContext db, Guid tenantId, Guid journalId, Guid entryId,
        IReadOnlyCollection<AnalyticSplitDto> splits)
    {
        var old = await db.JournalEntryAnalytics.Where(a => a.TenantId == tenantId && a.EntryId == entryId).ToListAsync();
        db.JournalEntryAnalytics.RemoveRange(old);
        foreach (var s in splits)
            db.JournalEntryAnalytics.Add(new JournalEntryAnalytic
            {
                TenantId = tenantId,
                JournalId = journalId,
                EntryId = entryId,
                Dimension = AnalyticDimensions.Normalize(s.Dimension)!,
                TargetId = s.TargetId,
                Percentage = Math.Round(s.Percentage, 4)
            });
    }

    public async Task<Dictionary<Guid, List<AnalyticSplitDto>>> GetDistributionsAsync(Guid tenantId, Guid journalId)
    {
        var rows = await _db.JournalEntryAnalytics.AsNoTracking()
            .Where(a => a.TenantId == tenantId && a.JournalId == journalId).ToListAsync();
        var names = await NamesAsync(tenantId, rows.Select(r => (r.Dimension, r.TargetId)));
        return rows.GroupBy(r => r.EntryId).ToDictionary(g => g.Key, g => g
            .OrderBy(r => r.Dimension).ThenByDescending(r => r.Percentage)
            .Select(r => new AnalyticSplitDto
            {
                Dimension = r.Dimension, TargetId = r.TargetId, Percentage = r.Percentage,
                TargetName = names.GetValueOrDefault((r.Dimension, r.TargetId))
            }).ToList());
    }

    /// <summary>Income, expense and net per cost center or project. Unallocated amounts are left out.</summary>
    public async Task<IReadOnlyList<AnalyticReportRowDto>> GetReportAsync(
        Guid tenantId, string dimension, DateTime? fromDate, DateTime? toDate)
    {
        var dim = AnalyticDimensions.Normalize(dimension);
        if (tenantId == Guid.Empty || dim == null) return [];
        var shares = await SharesAsync(tenantId, dim, null, fromDate, toDate);
        var names = await NamesAsync(tenantId, shares.Select(s => (dim, s.TargetId)), codes: true);

        return shares.GroupBy(s => s.TargetId).Select(g =>
        {
            decimal income = 0, expense = 0, other = 0;
            foreach (var s in g)
            {
                var type = Key(s.AccountType);
                if (IncomeTypes.Contains(type)) income -= s.Amount;       // credits are income
                else if (ExpenseTypes.Contains(type)) expense += s.Amount;
                else other += s.Amount;
            }
            var label = names.GetValueOrDefault((dim, g.Key)) ?? "(deleted)";
            var parts = label.Split('\u001f');
            return new AnalyticReportRowDto
            {
                TargetId = g.Key,
                Code = parts.Length > 1 ? parts[0] : string.Empty,
                Name = parts[^1],
                Income = Math.Round(income, 2),
                Expense = Math.Round(expense, 2),
                Net = Math.Round(income - expense, 2),
                Other = Math.Round(other, 2),
                LineCount = g.Count()
            };
        }).OrderBy(r => r.Code).ThenBy(r => r.Name).ToList();
    }

    /// <summary>Every line charged to one cost center or project, with its share.</summary>
    public async Task<IReadOnlyList<AnalyticLineDto>> GetLinesAsync(
        Guid tenantId, string dimension, Guid targetId, DateTime? fromDate, DateTime? toDate)
    {
        var dim = AnalyticDimensions.Normalize(dimension);
        if (tenantId == Guid.Empty || dim == null) return [];
        var shares = await SharesAsync(tenantId, dim, targetId, fromDate, toDate);
        return shares.OrderBy(s => s.Date).ThenBy(s => s.JournalNumber).Select(s => new AnalyticLineDto
        {
            JournalId = s.JournalId,
            JournalNumber = s.JournalNumber,
            Date = s.Date,
            AccountId = s.AccountId,
            AccountCode = s.AccountCode,
            AccountName = s.AccountName,
            AccountType = s.AccountType,
            Narration = s.Narration,
            Percentage = s.Percentage,
            Amount = Math.Round(s.Amount, 2)
        }).ToList();
    }

    private sealed record Share(Guid TargetId, Guid JournalId, string JournalNumber, DateTime Date, Guid AccountId,
        string AccountCode, string AccountName, string AccountType, string? Narration, decimal Percentage, decimal Amount);

    private async Task<List<Share>> SharesAsync(Guid tenantId, string dim, Guid? targetId, DateTime? fromDate, DateTime? toDate)
    {
        var start = fromDate?.Date;
        var endExclusive = toDate?.Date.AddDays(1);
        var lines = await (
                from e in _db.JournalEntries.AsNoTracking()
                join j in _db.Journals.AsNoTracking() on e.JournalId equals j.JournalId
                join a in _db.ChartOfAccounts.AsNoTracking() on e.AccountId equals a.AccountId
                where e.TenantId == tenantId && j.TenantId == tenantId && CountedStatuses.Contains(j.Status)
                      && (start == null || j.JournalDate >= start) && (endExclusive == null || j.JournalDate < endExclusive)
                select new
                {
                    e.EntryId, e.JournalId, j.JournalNumber, j.JournalDate, e.AccountId, a.AccountCode, a.AccountName,
                    a.AccountType, e.Narration, e.Debit, e.Credit, e.CostCenterId, e.ProjectId
                })
            .ToListAsync();
        if (lines.Count == 0) return [];

        var entryIds = lines.Select(l => l.EntryId).ToList();
        var splits = (await _db.JournalEntryAnalytics.AsNoTracking()
                .Where(s => s.TenantId == tenantId && s.Dimension == dim)
                .ToListAsync())
            .Where(s => entryIds.Contains(s.EntryId))
            .ToLookup(s => s.EntryId);

        var result = new List<Share>();
        foreach (var l in lines)
        {
            var net = l.Debit - l.Credit;
            IEnumerable<(Guid Target, decimal Pct)> targets = splits[l.EntryId].Any()
                ? splits[l.EntryId].Select(s => (s.TargetId, s.Percentage))
                : (dim == AnalyticDimensions.CostCenter ? l.CostCenterId : l.ProjectId) is Guid own && own != Guid.Empty
                    ? [(own, 100m)]
                    : [];
            foreach (var (target, pct) in targets)
            {
                if (targetId.HasValue && target != targetId) continue;
                result.Add(new Share(target, l.JournalId, l.JournalNumber ?? string.Empty, l.JournalDate, l.AccountId,
                    l.AccountCode, l.AccountName, l.AccountType, l.Narration, pct, net * pct / 100m));
            }
        }
        return result;
    }

    /// <summary>Display names (or "code␟name" when <paramref name="codes"/>) by (dimension, id).</summary>
    private async Task<Dictionary<(string, Guid), string>> NamesAsync(
        Guid tenantId, IEnumerable<(string Dimension, Guid Id)> keys, bool codes = false)
    {
        var list = keys.Distinct().ToList();
        var result = new Dictionary<(string, Guid), string>();
        var ccIds = list.Where(k => k.Dimension == AnalyticDimensions.CostCenter).Select(k => k.Id).ToList();
        var prIds = list.Where(k => k.Dimension == AnalyticDimensions.Project).Select(k => k.Id).ToList();
        if (ccIds.Count > 0)
            foreach (var c in await _db.CostCenters.AsNoTracking()
                         .Where(c => c.TenantId == tenantId && ccIds.Contains(c.CostCenterId)).ToListAsync())
                result[(AnalyticDimensions.CostCenter, c.CostCenterId)] = codes ? $"{c.CostCenterCode}\u001f{c.CostCenterName}" : c.CostCenterName;
        if (prIds.Count > 0)
            foreach (var p in await _db.Projects.AsNoTracking()
                         .Where(p => p.TenantId == tenantId && prIds.Contains(p.Id)).ToListAsync())
                result[(AnalyticDimensions.Project, p.Id)] = codes ? $"{p.ProjectCode}\u001f{p.ProjectName}" : p.ProjectName;
        return result;
    }

    private static string Key(string? type) => (type ?? string.Empty).Replace(" ", "").ToLowerInvariant();
}
