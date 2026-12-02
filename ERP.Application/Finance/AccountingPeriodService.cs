using ERP.Domain.Finance;
using ERP.Infrastructure.Database;
using ERP.Shared.DTOs.Finance;
using ERP.Shared.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace ERP.Application.Finance;

public interface IAccountingPeriodService
{
    Task<IReadOnlyList<AccountingPeriodDto>> ListAsync(Guid tenantId, Guid? fiscalYearId = null);
    Task<AccountingPeriodDto?> GetAsync(Guid id, Guid tenantId);
    Task<AccountingPeriodDto> CreateAsync(CreateAccountingPeriodDto dto, Guid tenantId, Guid userId);
    Task<AccountingPeriodDto> CloseAsync(Guid id, Guid tenantId, Guid userId);
    Task<AccountingPeriodDto> OpenAsync(Guid id, Guid tenantId, Guid userId);
    /// <summary>Twelve calendar months of a year with their lock status.</summary>
    Task<IReadOnlyList<PeriodMonthDto>> GetYearAsync(int year, Guid tenantId);
    /// <summary>Close one calendar month, creating its period if needed. A reason is required.</summary>
    Task<PeriodMonthDto> LockMonthAsync(PeriodLockDto dto, Guid tenantId, Guid userId);
    /// <summary>Reopen one calendar month. A reason is required.</summary>
    Task<PeriodMonthDto> UnlockMonthAsync(PeriodLockDto dto, Guid tenantId, Guid userId);
}

public class AccountingPeriodService : IAccountingPeriodService
{
    private readonly ERPDbContext _db;

    public AccountingPeriodService(ERPDbContext db) => _db = db;

    public async Task<IReadOnlyList<AccountingPeriodDto>> ListAsync(Guid tenantId, Guid? fiscalYearId = null)
    {
        if (tenantId == Guid.Empty) return Array.Empty<AccountingPeriodDto>();
        var q = _db.AccountingPeriods.AsNoTracking().Where(p => p.TenantId == tenantId && p.IsActive);
        if (fiscalYearId.HasValue && fiscalYearId != Guid.Empty)
            q = q.Where(p => p.FiscalYearId == fiscalYearId);
        return (await q.OrderBy(p => p.StartDate).ToListAsync()).Select(Map).ToList();
    }

    public async Task<AccountingPeriodDto?> GetAsync(Guid id, Guid tenantId)
    {
        if (tenantId == Guid.Empty) return null;
        var e = await _db.AccountingPeriods.AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == id && p.TenantId == tenantId);
        return e == null ? null : Map(e);
    }

    public async Task<AccountingPeriodDto> CreateAsync(CreateAccountingPeriodDto dto, Guid tenantId, Guid userId)
    {
        if (tenantId == Guid.Empty) throw new ValidationException("Tenant is required.");
        if (dto.FiscalYearId == Guid.Empty) throw new ValidationException("Fiscal year is required.");
        if (string.IsNullOrWhiteSpace(dto.Name)) throw new ValidationException("Name is required.");
        if (dto.EndDate < dto.StartDate) throw new ValidationException("End date must be on or after start date.");

        var entity = new AccountingPeriod
        {
            TenantId = tenantId,
            FiscalYearId = dto.FiscalYearId,
            Name = dto.Name.Trim(),
            StartDate = dto.StartDate.Date,
            EndDate = dto.EndDate.Date,
            Status = "Open",
            CreatedBy = userId.ToString()
        };
        _db.AccountingPeriods.Add(entity);
        await _db.SaveChangesAsync();
        return Map(entity);
    }

    public async Task<AccountingPeriodDto> CloseAsync(Guid id, Guid tenantId, Guid userId)
    {
        var entity = await GetTrackedAsync(id, tenantId);
        entity.Status = "Closed";
        entity.IsLocked = true;
        entity.ClosedAt = DateTime.UtcNow;
        entity.ClosedBy = userId == Guid.Empty ? null : userId;
        entity.UpdatedBy = userId.ToString();
        entity.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return Map(entity);
    }

    public async Task<AccountingPeriodDto> OpenAsync(Guid id, Guid tenantId, Guid userId)
    {
        var entity = await GetTrackedAsync(id, tenantId);
        entity.Status = "Open";
        entity.IsLocked = false;
        entity.ClosedAt = null;
        entity.ClosedBy = null;
        entity.UpdatedBy = userId.ToString();
        entity.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return Map(entity);
    }

    public async Task<IReadOnlyList<PeriodMonthDto>> GetYearAsync(int year, Guid tenantId)
    {
        if (tenantId == Guid.Empty || year < 1900 || year > 9999) return Array.Empty<PeriodMonthDto>();
        var start = new DateTime(year, 1, 1);
        var end = new DateTime(year, 12, 31);
        var periods = await _db.AccountingPeriods.AsNoTracking()
            .Where(p => p.TenantId == tenantId && p.IsActive && p.StartDate <= end && p.EndDate >= start)
            .ToListAsync();
        var counts = await _db.Journals.AsNoTracking()
            .Where(j => j.TenantId == tenantId && j.JournalDate >= start && j.JournalDate < end.AddDays(1))
            .GroupBy(j => j.JournalDate.Month)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count);
        return Enumerable.Range(1, 12).Select(m =>
        {
            var first = new DateTime(year, m, 1);
            var last = first.AddMonths(1).AddDays(-1);
            // A closed period covering any part of the month marks the month closed.
            var covering = periods.Where(p => p.StartDate.Date <= last && p.EndDate.Date >= first).ToList();
            var closed = covering.FirstOrDefault(IsClosed);
            var row = closed ?? covering.FirstOrDefault();
            return new PeriodMonthDto
            {
                Year = year,
                Month = m,
                PeriodId = row?.Id,
                Name = row?.Name ?? first.ToString("MMM yyyy"),
                Status = closed != null ? "Closed" : "Open",
                ClosedAt = closed?.ClosedAt,
                ClosedBy = closed?.ClosedBy,
                CloseReason = closed?.CloseReason,
                JournalCount = counts.TryGetValue(m, out var c) ? c : 0,
            };
        }).ToList();
    }

    public async Task<PeriodMonthDto> LockMonthAsync(PeriodLockDto dto, Guid tenantId, Guid userId)
    {
        var (first, last) = MonthRange(dto);
        var reason = RequireReason(dto.Reason);
        var period = await FindOrCreateMonthAsync(tenantId, first, last, userId);
        period.Status = "Closed";
        period.IsLocked = true;
        period.ClosedAt = DateTime.UtcNow;
        period.ClosedBy = userId == Guid.Empty ? null : userId;
        period.CloseReason = reason;
        period.UpdatedBy = userId.ToString();
        period.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return (await GetYearAsync(dto.Year, tenantId))[dto.Month - 1];
    }

    public async Task<PeriodMonthDto> UnlockMonthAsync(PeriodLockDto dto, Guid tenantId, Guid userId)
    {
        var (first, last) = MonthRange(dto);
        var reason = RequireReason(dto.Reason);
        var closed = await _db.AccountingPeriods
            .Where(p => p.TenantId == tenantId && p.IsActive && p.StartDate <= last && p.EndDate >= first
                && (p.Status == "Closed" || p.IsLocked))
            .ToListAsync();
        foreach (var p in closed)
        {
            p.Status = "Open";
            p.IsLocked = false;
            p.ClosedAt = null;
            p.ClosedBy = null;
            p.CloseReason = "Reopened: " + reason;
            p.UpdatedBy = userId.ToString();
            p.UpdatedAt = DateTime.UtcNow;
        }
        await _db.SaveChangesAsync();
        return (await GetYearAsync(dto.Year, tenantId))[dto.Month - 1];
    }

    private static bool IsClosed(AccountingPeriod p) => p.IsLocked || string.Equals(p.Status, "Closed", StringComparison.OrdinalIgnoreCase);

    private static (DateTime First, DateTime Last) MonthRange(PeriodLockDto dto)
    {
        if (dto.Month < 1 || dto.Month > 12 || dto.Year < 1900 || dto.Year > 9999)
            throw new ValidationException("Pick a valid year and month.");
        var first = new DateTime(dto.Year, dto.Month, 1);
        return (first, first.AddMonths(1).AddDays(-1));
    }

    private static string RequireReason(string? reason)
    {
        if (string.IsNullOrWhiteSpace(reason)) throw ValidationException.ForField("reason", "Give a reason.");
        var r = reason.Trim();
        return r.Length > 480 ? r[..480] : r;
    }

    private async Task<AccountingPeriod> FindOrCreateMonthAsync(Guid tenantId, DateTime first, DateTime last, Guid userId)
    {
        var existing = await _db.AccountingPeriods.FirstOrDefaultAsync(p =>
            p.TenantId == tenantId && p.IsActive && p.StartDate == first && p.EndDate == last);
        if (existing != null) return existing;
        var fy = await _db.FiscalYears.AsNoTracking()
            .Where(f => f.TenantId == tenantId && f.StartDate <= first && f.EndDate >= last)
            .Select(f => (Guid?)f.FiscalYearId).FirstOrDefaultAsync();
        var created = new AccountingPeriod
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            FiscalYearId = fy ?? Guid.Empty,
            Name = first.ToString("MMM yyyy"),
            StartDate = first,
            EndDate = last,
            CreatedBy = userId.ToString(),
            CreatedAt = DateTime.UtcNow,
        };
        _db.AccountingPeriods.Add(created);
        return created;
    }

    private async Task<AccountingPeriod> GetTrackedAsync(Guid id, Guid tenantId)
    {
        if (tenantId == Guid.Empty) throw new ValidationException("Tenant is required.");
        return await _db.AccountingPeriods.FirstOrDefaultAsync(p => p.Id == id && p.TenantId == tenantId)
            ?? throw new NotFoundException("Accounting period not found.");
    }

    private static AccountingPeriodDto Map(AccountingPeriod e) => new()
    {
        Id = e.Id,
        TenantId = e.TenantId,
        FiscalYearId = e.FiscalYearId,
        Name = e.Name,
        StartDate = e.StartDate,
        EndDate = e.EndDate,
        Status = e.Status,
        IsLocked = e.IsLocked,
        ClosedAt = e.ClosedAt,
        ClosedBy = e.ClosedBy,
        CloseReason = e.CloseReason
    };
}
