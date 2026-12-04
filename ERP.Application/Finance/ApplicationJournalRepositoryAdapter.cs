using ERP.Application.Core.Settings;
using ERP.Application.Interfaces.Finance;
using ERP.Domain.Finance;
using ERP.Infrastructure.Database;
using ERP.Shared.Abstractions;
using ERP.Shared.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace ERP.Application.Finance;

public class ApplicationJournalRepositoryAdapter : IJournalRepository
{
    private readonly ERPDbContext _db;
    private readonly ICoreSettingsService? _settings;
    private readonly IBudgetEnforcementService? _budgetEnforcement;
    private readonly IAuditContext? _caller;

    public ApplicationJournalRepositoryAdapter(
        ERPDbContext db,
        ICoreSettingsService? settings = null,
        IBudgetEnforcementService? budgetEnforcement = null,
        IAuditContext? caller = null)
    {
        _db = db;
        _caller = caller;
        _settings = settings;
        _budgetEnforcement = budgetEnforcement;
    }

    public async Task<Journal?> GetByIdAsync(Guid journalId, Guid tenantId)
    {
        var q = _db.Journals.Include(j => j.JournalEntries)
            .Where(j => j.JournalId == journalId || j.Id == journalId);
        if (tenantId != Guid.Empty) q = q.Where(j => j.TenantId == tenantId);
        return await q.FirstOrDefaultAsync();
    }

    public async Task<IEnumerable<Journal>> GetAllAsync(
        Guid tenantId,
        string? journalType = null,
        string? status = null,
        DateTime? fromDate = null,
        DateTime? toDate = null,
        int pageNumber = 1,
        int pageSize = 50)
    {
        var q = _db.Journals.Include(j => j.JournalEntries).AsQueryable();
        if (tenantId != Guid.Empty) q = q.Where(j => j.TenantId == tenantId);
        if (!string.IsNullOrWhiteSpace(journalType)) q = q.Where(j => j.JournalType == journalType);
        if (string.Equals(status, JournalStatuses.Ledger, StringComparison.OrdinalIgnoreCase))
            q = q.Where(j => JournalStatuses.InLedger.Contains(j.Status));
        else if (!string.IsNullOrWhiteSpace(status)) q = q.Where(j => j.Status == status);
        if (fromDate.HasValue) q = q.Where(j => j.JournalDate >= fromDate);
        if (toDate.HasValue) q = q.Where(j => j.JournalDate <= toDate);
        return await q.OrderByDescending(j => j.JournalDate)
            .Skip(Math.Max(0, (pageNumber - 1) * pageSize))
            .Take(pageSize)
            .ToListAsync();
    }

    public async Task<int> GetCountAsync(
        Guid tenantId,
        string? journalType = null,
        string? status = null,
        DateTime? fromDate = null,
        DateTime? toDate = null)
    {
        var q = _db.Journals.AsQueryable();
        if (tenantId != Guid.Empty) q = q.Where(j => j.TenantId == tenantId);
        if (!string.IsNullOrWhiteSpace(journalType)) q = q.Where(j => j.JournalType == journalType);
        if (string.Equals(status, JournalStatuses.Ledger, StringComparison.OrdinalIgnoreCase))
            q = q.Where(j => JournalStatuses.InLedger.Contains(j.Status));
        else if (!string.IsNullOrWhiteSpace(status)) q = q.Where(j => j.Status == status);
        if (fromDate.HasValue) q = q.Where(j => j.JournalDate >= fromDate);
        if (toDate.HasValue) q = q.Where(j => j.JournalDate <= toDate);
        return await q.CountAsync();
    }

    public async Task<Journal> AddAsync(Journal journal)
    {
        if (journal.Id == Guid.Empty) journal.Id = Guid.NewGuid();
        if (journal.JournalId == Guid.Empty) journal.JournalId = journal.Id;
        if (string.IsNullOrWhiteSpace(journal.JournalNumber))
        {
            var prefix = journal.JournalType switch
            {
                "CashPayment" => "CPV",
                "CashReceipt" => "CRV",
                "BankPayment" => "BPV",
                "BankReceipt" => "BRV",
                _ => "JV"
            };
            journal.JournalNumber = $"{prefix}-{DateTime.UtcNow:yyMM}-{journal.Id.ToString("N")[..6]}".ToUpperInvariant();
        }
        journal.CreatedAt = DateTime.UtcNow;
        _db.Journals.Add(journal);
        await _db.SaveChangesAsync();
        return journal;
    }

    public async Task<Journal> UpdateAsync(Journal journal)
    {
        journal.UpdatedAt = DateTime.UtcNow;
        _db.Journals.Update(journal);
        await _db.SaveChangesAsync();
        return journal;
    }

    public async Task<bool> DeleteAsync(Guid journalId, Guid tenantId)
    {
        var journal = await GetByIdAsync(journalId, tenantId);
        if (journal == null) return false;
        if (string.Equals(journal.Status, "Posted", StringComparison.OrdinalIgnoreCase)
            || journal.IsLocked)
            return false;

        var entries = await GetEntriesByJournalIdAsync(journal.JournalId, tenantId);
        _db.JournalEntries.RemoveRange(entries);
        _db.Journals.Remove(journal);
        await _db.SaveChangesAsync();
        return true;
    }

    public async Task<bool> IsLockedAsync(Guid journalId, Guid tenantId)
    {
        var journal = await GetByIdAsync(journalId, tenantId);
        return journal?.IsLocked == true
            || string.Equals(journal?.Status, "Posted", StringComparison.OrdinalIgnoreCase);
    }

    public async Task<bool> PostJournalAsync(Guid journalId, Guid tenantId, Guid postedBy, bool allowPostWithoutApprove = true)
    {
        var journal = await GetByIdAsync(journalId, tenantId);
        if (journal == null) return false;

        var isDraft = string.Equals(journal.Status, "Draft", StringComparison.OrdinalIgnoreCase);
        var isApproved = string.Equals(journal.Status, "Approved", StringComparison.OrdinalIgnoreCase);
        if (isApproved) { /* ok */ }
        else if (isDraft && allowPostWithoutApprove) { /* ok */ }
        else return false;

        if (!await IsJournalBalancedAsync(journal.JournalId, tenantId)) return false;

        await PeriodGuard.EnsureOpenAsync(_db, tenantId, journal.JournalDate, CanBackdate);
        await EnsurePostableAccountsAsync(journal.JournalId, tenantId);

        if (_settings != null)
        {
            var requirePeriodRaw = await _settings.GetValueAsync(SettingsCatalog.RequireOpenPeriodKey);
            if (bool.TryParse(requirePeriodRaw, out var requirePeriod) && requirePeriod)
            {
                var d = journal.JournalDate.Date;
                var hasPeriods = await _db.AccountingPeriods.AnyAsync(p => p.TenantId == tenantId && p.IsActive);
                if (hasPeriods)
                {
                    var inOpen = await _db.AccountingPeriods.AnyAsync(p =>
                        p.TenantId == tenantId
                        && p.IsActive
                        && p.Status == "Open"
                        && p.StartDate <= d
                        && p.EndDate >= d);
                    if (!inOpen) return false;
                }
            }
        }

        if (_budgetEnforcement != null
            && await _budgetEnforcement.WouldExceedBudgetAsync(tenantId, journal.JournalId))
            throw new ERP.Shared.Exceptions.ValidationException(
                "Journal exceeds active budget for one or more accounts (finance.enforceBudget).");

        // Every posting must fall inside an open fiscal year (FIN-007).
        journal.FinancialYearId = await RequireFiscalYearAsync(tenantId, journal.JournalDate);

        journal.Status = "Posted";
        journal.PostedAt = DateTime.UtcNow;
        journal.PostedBy = postedBy;
        journal.IsLocked = true;
        journal.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return true;
    }

    public async Task<bool> UnpostJournalAsync(Guid journalId, Guid tenantId, Guid unpostedBy)
    {
        var journal = await GetByIdAsync(journalId, tenantId);
        if (journal == null) return false;
        if (!string.Equals(journal.Status, "Posted", StringComparison.OrdinalIgnoreCase)) return false;
        await PeriodGuard.EnsureOpenAsync(_db, tenantId, journal.JournalDate, CanBackdate);

        journal.Status = "Draft";
        journal.PostedAt = null;
        journal.PostedBy = null;
        journal.ApprovedAt = null;
        journal.ApprovedBy = null;
        journal.FinancialYearId = null;
        journal.IsLocked = false;
        journal.UpdatedBy = unpostedBy.ToString();
        journal.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return true;
    }

    /// <summary>The open fiscal year covering the date; posting outside one is refused.</summary>
    private async Task<Guid> RequireFiscalYearAsync(Guid tenantId, DateTime date)
    {
        var d = date.Date;
        var fy = await _db.FiscalYears
            .Where(f => f.TenantId == tenantId && f.StartDate <= d && f.EndDate >= d)
            .OrderByDescending(f => f.StartDate)
            .Select(f => new { f.FiscalYearId, f.Name, f.Status })
            .FirstOrDefaultAsync();
        if (fy == null)
            throw ValidationException.ForField("date", $"No fiscal year covers {d:dd MMM yyyy}. Add one under Setup → Fiscal years, then post.");
        if (!string.Equals(fy.Status, "Active", StringComparison.OrdinalIgnoreCase))
            throw ValidationException.ForField("date", $"Fiscal year {fy.Name} is {fy.Status.ToLowerInvariant()}; nothing can be posted into it.");
        return fy.FiscalYearId;
    }

    public async Task<bool> ReverseJournalAsync(Guid journalId, Guid tenantId, Guid reversedBy, string? reversalReason = null, DateTime? reversalDate = null)
    {
        var original = await GetByIdAsync(journalId, tenantId);
        if (original == null) return false;
        if (!string.Equals(original.Status, "Posted", StringComparison.OrdinalIgnoreCase)) return false;
        var revDate = (reversalDate ?? DateTime.UtcNow).Date;
        if (revDate < original.JournalDate.Date)
            throw new ValidationException("A reversal cannot be dated before the journal it reverses.");
        await PeriodGuard.EnsureOpenAsync(_db, tenantId, revDate, CanBackdate);
        var revYear = await RequireFiscalYearAsync(tenantId, revDate);

        var entries = (await GetEntriesByJournalIdAsync(original.JournalId, tenantId)).ToList();
        if (entries.Count == 0) return false;

        var revId = Guid.NewGuid();
        var reversal = new Journal
        {
            Id = revId,
            JournalId = revId,
            TenantId = tenantId,
            JournalType = original.JournalType,
            ReferenceNo = $"REV-{original.JournalNumber}",
            JournalDate = revDate,
            FinancialYearId = revYear,
            Description = string.IsNullOrWhiteSpace(reversalReason)
                ? $"Reversal of {original.JournalNumber}"
                : $"Reversal of {original.JournalNumber}: {reversalReason}",
            CurrencyCode = original.CurrencyCode,
            ExchangeRate = original.ExchangeRate,
            TotalDebit = original.TotalCredit,
            TotalCredit = original.TotalDebit,
            Status = "Posted",
            JournalNumber = $"JV-REV-{DateTime.UtcNow:yyyyMMdd}-{revId:N}"[..24].ToUpperInvariant(),
            ReversedFromJournalId = original.JournalId != Guid.Empty ? original.JournalId : original.Id,
            PostedAt = DateTime.UtcNow,
            PostedBy = reversedBy,
            IsLocked = true,
            CreatedBy = reversedBy.ToString(),
            CreatedAt = DateTime.UtcNow
        };
        _db.Journals.Add(reversal);

        var splits = await _db.JournalEntryAnalytics.AsNoTracking()
            .Where(a => a.TenantId == tenantId && a.JournalId == original.JournalId).ToListAsync();
        foreach (var e in entries)
        {
            var revLineId = Guid.NewGuid();
            foreach (var split in splits.Where(a => a.EntryId == e.EntryId))
                _db.JournalEntryAnalytics.Add(new JournalEntryAnalytic
                {
                    TenantId = tenantId, JournalId = revId, EntryId = revLineId,
                    Dimension = split.Dimension, TargetId = split.TargetId, Percentage = split.Percentage
                });
            _db.JournalEntries.Add(new JournalEntry
            {
                Id = revLineId,
                EntryId = revLineId,
                JournalId = revId,
                TenantId = tenantId,
                AccountId = e.AccountId,
                CostCenterId = e.CostCenterId,
                ProjectId = e.ProjectId,
                Debit = e.Credit,
                Credit = e.Debit,
                Narration = $"Reversal: {e.Narration}",
                EntityReferenceTable = "Journal",
                EntityReferenceId = original.JournalId,
                EntryDate = revDate,
                Reference = original.JournalNumber,
                CreatedAt = DateTime.UtcNow,
                CreatedBy = reversedBy
            });
        }

        original.Status = "Reversed";
        original.UpdatedAt = DateTime.UtcNow;
        original.UpdatedBy = reversedBy.ToString();
        await _db.SaveChangesAsync();
        return true;
    }

    private bool CanBackdate => _caller?.CanBackdate == true;

    /// <summary>Every line must hit an active posting account (not a group, not deactivated).</summary>
    private async Task EnsurePostableAccountsAsync(Guid journalId, Guid tenantId)
    {
        var accountIds = await _db.JournalEntries.AsNoTracking()
            .Where(e => e.JournalId == journalId).Select(e => e.AccountId).Distinct().ToListAsync();
        if (accountIds.Count == 0) return;
        var bad = await _db.ChartOfAccounts.AsNoTracking()
            .Where(a => a.TenantId == tenantId && accountIds.Contains(a.AccountId)
                && (!a.IsActive || !a.IsPostingAllowed
                    || _db.ChartOfAccounts.Any(c => c.TenantId == tenantId && c.ParentAccountId == a.AccountId && c.IsActive)))
            .Select(a => a.AccountCode + " " + a.AccountName)
            .ToListAsync();
        if (bad.Count > 0)
            throw new ValidationException(
                "These accounts are groups or inactive and cannot receive postings: " + string.Join(", ", bad));
    }

    public async Task<IEnumerable<JournalEntry>> GetEntriesByJournalIdAsync(Guid journalId, Guid tenantId)
    {
        // Do not Include required Account/CostCenter navigations here: missing masters
        // become INNER JOINs and drop lines (totals/balance falsely read as zero).
        var q = _db.JournalEntries.AsNoTracking().Where(e => e.JournalId == journalId);
        if (tenantId != Guid.Empty) q = q.Where(e => e.TenantId == tenantId);
        return await q.ToListAsync();
    }

    public async Task<JournalEntry?> GetEntryByIdAsync(Guid entryId, Guid tenantId)
    {
        var q = _db.JournalEntries.Where(e => e.Id == entryId || e.EntryId == entryId);
        if (tenantId != Guid.Empty) q = q.Where(e => e.TenantId == tenantId);
        return await q.FirstOrDefaultAsync();
    }

    public async Task<JournalEntry> AddEntryAsync(JournalEntry entry)
    {
        if (entry.Id == Guid.Empty) entry.Id = Guid.NewGuid();
        if (entry.EntryId == Guid.Empty) entry.EntryId = entry.Id;
        entry.CreatedAt = DateTime.UtcNow;
        _db.JournalEntries.Add(entry);
        await _db.SaveChangesAsync();

        await RecalcTotalsAsync(entry.JournalId, entry.TenantId);
        return entry;
    }

    public async Task<JournalEntry> UpdateEntryAsync(JournalEntry entry)
    {
        _db.JournalEntries.Update(entry);
        await _db.SaveChangesAsync();
        await RecalcTotalsAsync(entry.JournalId, entry.TenantId);
        return entry;
    }

    public async Task<bool> DeleteEntryAsync(Guid entryId, Guid tenantId)
    {
        var entry = await GetEntryByIdAsync(entryId, tenantId);
        if (entry == null) return false;
        var journalId = entry.JournalId;
        _db.JournalEntries.Remove(entry);
        await _db.SaveChangesAsync();
        await RecalcTotalsAsync(journalId, tenantId);
        return true;
    }

    public async Task<decimal> GetTotalDebitAsync(Guid journalId, Guid tenantId)
        => (await GetEntriesByJournalIdAsync(journalId, tenantId)).Sum(e => e.Debit);

    public async Task<decimal> GetTotalCreditAsync(Guid journalId, Guid tenantId)
        => (await GetEntriesByJournalIdAsync(journalId, tenantId)).Sum(e => e.Credit);

    public async Task<bool> IsJournalBalancedAsync(Guid journalId, Guid tenantId)
    {
        var debit = await GetTotalDebitAsync(journalId, tenantId);
        var credit = await GetTotalCreditAsync(journalId, tenantId);
        return debit > 0 && Math.Round(debit, 2) == Math.Round(credit, 2);
    }

    public async Task<IEnumerable<JournalEntry>> GetEntriesByAccountAsync(
        Guid accountId, Guid tenantId, DateTime? fromDate = null, DateTime? toDate = null)
    {
        var q = from e in _db.JournalEntries
                join j in _db.Journals on e.JournalId equals j.JournalId
                where e.AccountId == accountId
                      && JournalStatuses.InLedger.Contains(j.Status)
                select e;
        if (tenantId != Guid.Empty) q = q.Where(e => e.TenantId == tenantId);
        if (fromDate.HasValue) q = q.Where(e => e.EntryDate >= fromDate);
        if (toDate.HasValue) q = q.Where(e => e.EntryDate <= toDate);
        return await q.ToListAsync();
    }

    public async Task<decimal> GetAccountBalanceAsync(Guid accountId, Guid tenantId, DateTime? asOfDate = null)
    {
        var entries = await GetEntriesByAccountAsync(accountId, tenantId, null, asOfDate);
        return entries.Sum(e => e.Debit - e.Credit);
    }

    public async Task<IEnumerable<JournalEntry>> GetEntriesByEntityReferenceAsync(
        string entityReferenceTable, Guid entityReferenceId, Guid tenantId)
    {
        var q = _db.JournalEntries.Where(e =>
            e.EntityReferenceTable == entityReferenceTable && e.EntityReferenceId == entityReferenceId);
        if (tenantId != Guid.Empty) q = q.Where(e => e.TenantId == tenantId);
        return await q.ToListAsync();
    }

    private async Task RecalcTotalsAsync(Guid journalId, Guid tenantId)
    {
        var journal = await GetByIdAsync(journalId, tenantId);
        if (journal == null) return;
        journal.TotalDebit = await GetTotalDebitAsync(journalId, tenantId);
        journal.TotalCredit = await GetTotalCreditAsync(journalId, tenantId);
        await _db.SaveChangesAsync();
    }
}
