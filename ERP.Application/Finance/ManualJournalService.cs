using ERP.Application.Interfaces.Finance;
using ERP.Domain.Finance;
using ERP.Infrastructure.Database;
using ERP.Shared.Abstractions;
using ERP.Shared.DTOs.Finance;
using ERP.Shared.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace ERP.Application.Finance;

/// <summary>
/// Manual journal vouchers: create, edit in place (same number), delete, and narration edits.
/// Only manual journals can be edited or deleted, and only while their period is open; documents
/// correct their journals by reversal instead.
/// </summary>
public interface IManualJournalService
{
    Task<JournalVoucherDto> CreateAsync(SaveJournalVoucherDto dto, Guid tenantId, Guid userId);
    Task<JournalVoucherDto> UpdateAsync(Guid journalId, SaveJournalVoucherDto dto, Guid tenantId, Guid userId);
    Task DeleteAsync(Guid journalId, Guid tenantId);
    Task<JournalVoucherDto> SetNarrationAsync(Guid journalId, string? narration, Guid tenantId, Guid userId);
    Task<JournalVoucherDto?> GetAsync(Guid journalId, Guid tenantId);
}

public class ManualJournalService : IManualJournalService
{
    /// <summary>Journal types a person keys in; everything else comes from a document or the system.</summary>
    public static readonly string[] ManualTypes = ["Journal", "General", "Adjustment", "CashPayment", "CashReceipt", "BankPayment", "BankReceipt"];

    private readonly ERPDbContext _db;
    private readonly IAccountingService _accounting;
    private readonly IAuditContext? _caller;

    public ManualJournalService(ERPDbContext db, IAccountingService accounting, IAuditContext? caller = null)
    {
        _db = db;
        _accounting = accounting;
        _caller = caller;
    }

    public static bool IsManual(Journal j) =>
        j.EntityReferenceTable == null && j.ReversedFromJournalId == null
        && ManualTypes.Contains(j.JournalType, StringComparer.OrdinalIgnoreCase);

    public async Task<JournalVoucherDto> CreateAsync(SaveJournalVoucherDto dto, Guid tenantId, Guid userId)
    {
        RequireTenant(tenantId);
        var key = string.IsNullOrWhiteSpace(dto.IdempotencyKey) ? null : dto.IdempotencyKey.Trim();
        if (key != null)
        {
            var prior = await _db.Journals.AsNoTracking().Where(j => j.TenantId == tenantId && j.IdempotencyKey == key)
                .Select(j => (Guid?)j.JournalId).FirstOrDefaultAsync();
            if (prior.HasValue) return (await GetAsync(prior.Value, tenantId))!;
        }
        var lines = await ValidateAsync(dto, tenantId);
        await PeriodGuard.EnsureOpenAsync(_db, tenantId, dto.Date, _caller?.CanBackdate == true);
        // Check posting rules up front, so "Post" either posts or saves nothing (FIN-011).
        if (dto.Post) await PeriodGuard.RequireFiscalYearAsync(_db, tenantId, dto.Date);
        var currency = await _db.Companies.AsNoTracking().Where(c => c.TenantId == tenantId)
            .Select(c => c.Currency).FirstOrDefaultAsync();

        var id = Guid.NewGuid();
        var journal = new Journal
        {
            Id = id,
            JournalId = id,
            TenantId = tenantId,
            JournalType = "Journal",
            JournalDate = dto.Date.Date,
            Description = dto.Narration!.Trim(),
            ReferenceNo = string.IsNullOrWhiteSpace(dto.ReferenceNo) ? null : dto.ReferenceNo.Trim(),
            CurrencyCode = string.IsNullOrWhiteSpace(currency) ? "USD" : currency,
            ExchangeRate = 1m,
            Status = "Draft",
            // Temporary until posting, when the journal takes the next running number (FIN-009).
            JournalNumber = $"DRAFT-{id.ToString("N")[..6]}".ToUpperInvariant(),
            IdempotencyKey = key,
            CreatedBy = userId.ToString(),
            CreatedAt = DateTime.UtcNow,
        };
        _db.Journals.Add(journal);
        AddLines(journal, lines, userId);
        await _db.SaveChangesAsync();

        if (dto.Post) await PostAsync(journal.JournalId, tenantId, userId);
        return (await GetAsync(journal.JournalId, tenantId))!;
    }

    public async Task<JournalVoucherDto> UpdateAsync(Guid journalId, SaveJournalVoucherDto dto, Guid tenantId, Guid userId)
    {
        RequireTenant(tenantId);
        var journal = await LoadEditableAsync(journalId, tenantId);
        var lines = await ValidateAsync(dto, tenantId);
        var canBackdate = _caller?.CanBackdate == true;
        await PeriodGuard.EnsureOpenAsync(_db, tenantId, journal.JournalDate, canBackdate);
        await PeriodGuard.EnsureOpenAsync(_db, tenantId, dto.Date, canBackdate);
        if (dto.Post) await PeriodGuard.RequireFiscalYearAsync(_db, tenantId, dto.Date);

        journal.JournalDate = dto.Date.Date;
        journal.Description = dto.Narration!.Trim();
        journal.ReferenceNo = string.IsNullOrWhiteSpace(dto.ReferenceNo) ? null : dto.ReferenceNo.Trim();
        journal.UpdatedBy = userId.ToString();
        journal.UpdatedAt = DateTime.UtcNow;
        _db.JournalEntries.RemoveRange(await _db.JournalEntries.Where(e => e.JournalId == journal.JournalId).ToListAsync());
        AddLines(journal, lines, userId);
        await _db.SaveChangesAsync();

        if (dto.Post)
            await PostAsync(journal.JournalId, tenantId, userId);
        return (await GetAsync(journal.JournalId, tenantId))!;
    }

    public async Task DeleteAsync(Guid journalId, Guid tenantId)
    {
        RequireTenant(tenantId);
        var journal = await LoadEditableAsync(journalId, tenantId);
        await PeriodGuard.EnsureOpenAsync(_db, tenantId, journal.JournalDate, _caller?.CanBackdate == true);
        _db.JournalEntries.RemoveRange(await _db.JournalEntries.Where(e => e.JournalId == journal.JournalId).ToListAsync());
        _db.Journals.Remove(journal);
        await _db.SaveChangesAsync();
    }

    public async Task<JournalVoucherDto> SetNarrationAsync(Guid journalId, string? narration, Guid tenantId, Guid userId)
    {
        RequireTenant(tenantId);
        if (string.IsNullOrWhiteSpace(narration)) throw ValidationException.ForField("narration", "Narration is required.");
        var journal = await _db.Journals.FirstOrDefaultAsync(j => j.TenantId == tenantId && (j.JournalId == journalId || j.Id == journalId))
            ?? throw new NotFoundException("Journal not found.");
        journal.Description = narration.Trim().Length > 500 ? narration.Trim()[..500] : narration.Trim();
        journal.UpdatedBy = userId.ToString();
        journal.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return (await GetAsync(journal.JournalId, tenantId))!;
    }

    public async Task<JournalVoucherDto?> GetAsync(Guid journalId, Guid tenantId)
    {
        var j = await _db.Journals.AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && (x.JournalId == journalId || x.Id == journalId));
        if (j == null) return null;
        var lines = await (from e in _db.JournalEntries.AsNoTracking()
                           where e.JournalId == j.JournalId
                           join a in _db.ChartOfAccounts.AsNoTracking().Where(a => a.TenantId == tenantId) on e.AccountId equals a.AccountId into acc
                           from a in acc.DefaultIfEmpty()
                           orderby e.CreatedAt
                           select new JournalVoucherLineDto
                           {
                               AccountId = e.AccountId,
                               AccountCode = a != null ? a.AccountCode : "",
                               AccountName = a != null ? a.AccountName : "",
                               Debit = e.Debit,
                               Credit = e.Credit,
                               Narrative = e.Narration,
                               CostCenterId = e.CostCenterId,
                           }).ToListAsync();
        var reversedBy = await _db.Journals.AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.ReversedFromJournalId == j.JournalId)
            .Select(x => new { x.JournalId, x.JournalNumber }).FirstOrDefaultAsync();
        var reverses = j.ReversedFromJournalId == null ? null : await _db.Journals.AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.JournalId == j.ReversedFromJournalId)
            .Select(x => x.JournalNumber).FirstOrDefaultAsync();
        var closed = await PeriodGuard.ClosedPeriodNameAsync(_db, tenantId, j.JournalDate);
        var manual = IsManual(j);
        var status = j.Status ?? "";
        return new JournalVoucherDto
        {
            JournalId = j.JournalId,
            JournalNumber = j.JournalNumber,
            JournalType = j.JournalType,
            Date = j.JournalDate,
            Narration = j.Description,
            ReferenceNo = j.ReferenceNo,
            Status = status,
            SourceTable = j.EntityReferenceTable,
            SourceId = j.EntityReferenceId,
            IsManual = manual,
            ClosedPeriod = closed,
            CanEdit = manual && closed == null && status.Equals("Draft", StringComparison.OrdinalIgnoreCase),
            // FIN-015: a document's journal is undone through the document (void / credit note), not reversed here.
            CanReverse = status.Equals("Posted", StringComparison.OrdinalIgnoreCase) && !DocumentJournals.IsDocumentJournal(j.EntityReferenceTable),
            ReversesJournalId = j.ReversedFromJournalId,
            ReversesJournalNumber = reverses,
            ReversedByJournalId = reversedBy?.JournalId,
            ReversedByJournalNumber = reversedBy?.JournalNumber,
            PostedAt = j.PostedAt,
            CreatedAt = j.CreatedAt,
            TotalDebit = lines.Sum(l => l.Debit),
            TotalCredit = lines.Sum(l => l.Credit),
            Lines = lines,
        };
    }

    private async Task PostAsync(Guid journalId, Guid tenantId, Guid userId)
    {
        var posted = await _accounting.PostJournalAsync(journalId, tenantId, userId, allowPostWithoutApprove: true);
        if (posted == Guid.Empty)
            throw new ValidationException("Saved as draft, but it could not be posted (no open fiscal year or period covers the date?).");
    }

    private async Task<Journal> LoadEditableAsync(Guid journalId, Guid tenantId)
    {
        var journal = await _db.Journals.FirstOrDefaultAsync(j => j.TenantId == tenantId && (j.JournalId == journalId || j.Id == journalId))
            ?? throw new NotFoundException("Journal not found.");
        if (!IsManual(journal))
            throw new ValidationException("Only manual journals can be edited or deleted. Reverse a document's journal instead.");
        if (string.Equals(journal.Status, "Reversed", StringComparison.OrdinalIgnoreCase))
            throw new ValidationException("A reversed journal can't be changed.");
        // Posted entries are final: correct them with a reversal (and a new journal), never in place.
        if (!string.Equals(journal.Status, "Draft", StringComparison.OrdinalIgnoreCase))
            throw new ValidationException($"A {journal.Status.ToLowerInvariant()} journal can't be changed or deleted. Reverse it instead.");
        return journal;
    }

    private async Task<List<JournalVoucherLineDto>> ValidateAsync(SaveJournalVoucherDto dto, Guid tenantId)
    {
        if (dto.Date == default) throw ValidationException.ForField("date", "Date is required.");
        if (string.IsNullOrWhiteSpace(dto.Narration)) throw ValidationException.ForField("narration", "Narration is required.");
        var lines = (dto.Lines ?? []).Where(l => l.AccountId != Guid.Empty || l.Debit != 0 || l.Credit != 0).ToList();
        if (lines.Count < 2) throw ValidationException.ForField("lines", "A journal needs at least two lines.");
        for (var i = 0; i < lines.Count; i++)
        {
            var l = lines[i];
            l.Debit = Math.Round(l.Debit, 2);
            l.Credit = Math.Round(l.Credit, 2);
            if (l.AccountId == Guid.Empty) throw ValidationException.ForField("lines", $"Line {i + 1}: pick an account.");
            if (l.Debit < 0 || l.Credit < 0) throw ValidationException.ForField("lines", $"Line {i + 1}: amounts can't be negative.");
            if ((l.Debit > 0) == (l.Credit > 0)) throw ValidationException.ForField("lines", $"Line {i + 1}: enter either a debit or a credit.");
        }
        var dr = lines.Sum(l => l.Debit);
        var cr = lines.Sum(l => l.Credit);
        if (dr != cr) throw ValidationException.ForField("lines", $"Journal unbalanced: debit {dr:N2} ≠ credit {cr:N2}.");

        var ids = lines.Select(l => l.AccountId).Distinct().ToList();
        var accounts = await _db.ChartOfAccounts.AsNoTracking().Where(a => a.TenantId == tenantId && ids.Contains(a.AccountId)).ToListAsync();
        var parents = await _db.ChartOfAccounts.AsNoTracking()
            .Where(c => c.TenantId == tenantId && c.IsActive && c.ParentAccountId != null && ids.Contains(c.ParentAccountId.Value))
            .Select(c => c.ParentAccountId!.Value).Distinct().ToListAsync();
        foreach (var id in ids)
        {
            var a = accounts.FirstOrDefault(x => x.AccountId == id) ?? throw ValidationException.ForField("lines", "An account on the journal no longer exists.");
            var name = $"{a.AccountCode} {a.AccountName}";
            if (!a.IsActive) throw ValidationException.ForField("lines", $"{name} is inactive.");
            if (!a.IsPostingAllowed || parents.Contains(id)) throw ValidationException.ForField("lines", $"{name} is a group; pick a posting account.");
            if (!string.IsNullOrEmpty(a.ControlType))
                throw ValidationException.ForField("lines", $"{name} is the {a.ControlType} control account; post through its module instead.");
        }
        return lines;
    }

    private void AddLines(Journal journal, List<JournalVoucherLineDto> lines, Guid userId)
    {
        var at = DateTime.UtcNow;
        for (var i = 0; i < lines.Count; i++)
        {
            var l = lines[i];
            _db.JournalEntries.Add(new JournalEntry
            {
                Id = Guid.NewGuid(),
                EntryId = Guid.NewGuid(),
                JournalId = journal.JournalId,
                TenantId = journal.TenantId,
                AccountId = l.AccountId,
                CostCenterId = l.CostCenterId,
                Debit = l.Debit,
                Credit = l.Credit,
                Narration = string.IsNullOrWhiteSpace(l.Narrative) ? null : l.Narrative.Trim(),
                EntryDate = journal.JournalDate,
                CreatedBy = userId,
                CreatedAt = at.AddTicks(i), // keeps line order stable
            });
        }
        journal.TotalDebit = lines.Sum(l => l.Debit);
        journal.TotalCredit = lines.Sum(l => l.Credit);
    }

    private static void RequireTenant(Guid tenantId)
    {
        if (tenantId == Guid.Empty) throw new ValidationException("Tenant is required.");
    }
}
