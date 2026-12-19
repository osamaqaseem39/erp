using ERP.Domain.HRM;
using ERP.Infrastructure.Database;
using ERP.Shared.DTOs.HRM;
using ERP.Shared.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace ERP.Application.HRM;

public interface IHolidayService
{
    Task<IReadOnlyList<HolidayCalendarDto>> ListCalendarsAsync(Guid tenantId);
    Task<HolidayCalendarDto?> GetCalendarAsync(Guid id, Guid tenantId);
    Task<HolidayCalendarDto> CreateCalendarAsync(SaveHolidayCalendarDto dto, Guid tenantId, Guid userId);
    Task<HolidayCalendarDto> UpdateCalendarAsync(Guid id, SaveHolidayCalendarDto dto, Guid tenantId, Guid userId);
    Task DeleteCalendarAsync(Guid id, Guid tenantId, Guid userId);
    Task<CopyHolidaysResultDto> CopyYearAsync(Guid calendarId, CopyHolidaysDto dto, Guid tenantId, Guid userId);

    Task<IReadOnlyList<HolidayDto>> ListHolidaysAsync(Guid tenantId, Guid? calendarId = null, int? year = null);
    Task<HolidayDto?> GetHolidayAsync(Guid id, Guid tenantId);
    Task<IReadOnlyList<HolidayDto>> CreateHolidayAsync(SaveHolidayDto dto, Guid tenantId, Guid userId);
    Task<HolidayDto> UpdateHolidayAsync(Guid id, SaveHolidayDto dto, Guid tenantId, Guid userId);
    Task DeleteHolidayAsync(Guid id, Guid tenantId, Guid userId);
}

/// <summary>Holiday calendars per location (branch) with a tenant default, and their holidays.</summary>
public class HolidayService : IHolidayService
{
    public static readonly string[] HolidayTypes = { "Public", "Company", "Optional" };
    private const int MaxSpanDays = 31;

    private readonly ERPDbContext _db;

    public HolidayService(ERPDbContext db) => _db = db;

    /* ---------------- Calendars ---------------- */

    public async Task<IReadOnlyList<HolidayCalendarDto>> ListCalendarsAsync(Guid tenantId)
    {
        if (tenantId == Guid.Empty) return Array.Empty<HolidayCalendarDto>();
        var rows = await _db.HolidayCalendars.AsNoTracking().Where(c => c.TenantId == tenantId && c.IsActive)
            .OrderByDescending(c => c.IsDefault).ThenBy(c => c.Name).ToListAsync();
        return await MapCalendarsAsync(rows, tenantId);
    }

    public async Task<HolidayCalendarDto?> GetCalendarAsync(Guid id, Guid tenantId)
    {
        if (tenantId == Guid.Empty) return null;
        var c = await _db.HolidayCalendars.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId && x.IsActive);
        return c == null ? null : (await MapCalendarsAsync(new List<HolidayCalendar> { c }, tenantId))[0];
    }

    public async Task<HolidayCalendarDto> CreateCalendarAsync(SaveHolidayCalendarDto dto, Guid tenantId, Guid userId)
    {
        RequireTenant(tenantId);
        var e = new HolidayCalendar { TenantId = tenantId, CreatedBy = userId.ToString() };
        await ApplyCalendarAsync(e, dto, tenantId);
        _db.HolidayCalendars.Add(e);
        await _db.SaveChangesAsync();
        return (await GetCalendarAsync(e.Id, tenantId))!;
    }

    public async Task<HolidayCalendarDto> UpdateCalendarAsync(Guid id, SaveHolidayCalendarDto dto, Guid tenantId, Guid userId)
    {
        var e = await LoadCalendarAsync(id, tenantId);
        await ApplyCalendarAsync(e, dto, tenantId);
        e.UpdatedAt = DateTime.UtcNow;
        e.UpdatedBy = userId.ToString();
        await _db.SaveChangesAsync();
        return (await GetCalendarAsync(id, tenantId))!;
    }

    public async Task DeleteCalendarAsync(Guid id, Guid tenantId, Guid userId)
    {
        var e = await LoadCalendarAsync(id, tenantId);
        var holidays = await _db.Holidays.Where(h => h.TenantId == tenantId && h.HolidayCalendarId == id && h.IsActive).ToListAsync();
        foreach (var h in holidays) h.IsActive = false;
        e.IsActive = false;
        e.IsDefault = false;
        e.UpdatedAt = DateTime.UtcNow;
        e.UpdatedBy = userId.ToString();
        await _db.SaveChangesAsync();
    }

    /// <summary>
    /// Copies a year's holidays to another year on the same month and day. Days that already have a holiday
    /// with the same name are skipped, as is 29 February in a non-leap year. Moving holidays (e.g. Eid) need editing after.
    /// </summary>
    public async Task<CopyHolidaysResultDto> CopyYearAsync(Guid calendarId, CopyHolidaysDto dto, Guid tenantId, Guid userId)
    {
        await LoadCalendarAsync(calendarId, tenantId);
        if (dto.FromYear < 2000 || dto.FromYear > 2100 || dto.ToYear < 2000 || dto.ToYear > 2100)
            throw new ValidationException("Years must be between 2000 and 2100.");
        if (dto.FromYear == dto.ToYear) throw new ValidationException("Choose a different target year.");

        var source = await _db.Holidays.AsNoTracking()
            .Where(h => h.TenantId == tenantId && h.HolidayCalendarId == calendarId && h.IsActive && h.Date.Year == dto.FromYear)
            .ToListAsync();
        if (source.Count == 0) throw new ValidationException($"There are no holidays in {dto.FromYear} to copy.");
        var existing = await _db.Holidays.AsNoTracking()
            .Where(h => h.TenantId == tenantId && h.HolidayCalendarId == calendarId && h.IsActive && h.Date.Year == dto.ToYear)
            .ToListAsync();

        var result = new CopyHolidaysResultDto();
        foreach (var h in source)
        {
            if (h.Date.Month == 2 && h.Date.Day == 29 && !DateTime.IsLeapYear(dto.ToYear)) { result.Skipped++; continue; }
            var date = new DateTime(dto.ToYear, h.Date.Month, h.Date.Day);
            if (existing.Any(x => x.Date.Date == date && string.Equals(x.Name, h.Name, StringComparison.OrdinalIgnoreCase))) { result.Skipped++; continue; }
            _db.Holidays.Add(new Holiday
            {
                TenantId = tenantId, HolidayCalendarId = calendarId, Date = date, Name = h.Name,
                HolidayType = h.HolidayType, IsHalfDay = h.IsHalfDay, Notes = h.Notes, CreatedBy = userId.ToString()
            });
            result.Copied++;
        }
        await _db.SaveChangesAsync();
        return result;
    }

    private async Task ApplyCalendarAsync(HolidayCalendar e, SaveHolidayCalendarDto dto, Guid tenantId)
    {
        if (string.IsNullOrWhiteSpace(dto.Name)) throw new ValidationException("Calendar name is required.");
        var code = string.IsNullOrWhiteSpace(dto.Code) ? null : dto.Code.Trim().ToUpperInvariant();
        if (code != null && await _db.HolidayCalendars.AnyAsync(c => c.TenantId == tenantId && c.IsActive && c.Id != e.Id && c.Code == code))
            throw new ValidationException($"Calendar code '{code}' is already used.");

        var branchId = dto.BranchId == Guid.Empty ? null : dto.BranchId;
        if (branchId.HasValue)
        {
            if (!await _db.Branches.AnyAsync(b => b.Id == branchId && b.TenantId == tenantId))
                throw new NotFoundException("Branch not found.");
            if (await _db.HolidayCalendars.AnyAsync(c => c.TenantId == tenantId && c.IsActive && c.Id != e.Id && c.BranchId == branchId))
                throw new ValidationException("That branch already has a holiday calendar.");
        }

        e.Name = dto.Name.Trim();
        e.Code = code;
        e.BranchId = branchId;
        e.Description = string.IsNullOrWhiteSpace(dto.Description) ? null : dto.Description.Trim();
        e.IsDefault = dto.IsDefault;
        if (dto.IsDefault)
        {
            var others = await _db.HolidayCalendars.Where(c => c.TenantId == tenantId && c.IsDefault && c.Id != e.Id).ToListAsync();
            foreach (var o in others) o.IsDefault = false;
        }
    }

    private async Task<HolidayCalendar> LoadCalendarAsync(Guid id, Guid tenantId)
    {
        RequireTenant(tenantId);
        return await _db.HolidayCalendars.FirstOrDefaultAsync(c => c.Id == id && c.TenantId == tenantId && c.IsActive)
               ?? throw new NotFoundException("Holiday calendar not found.");
    }

    private async Task<List<HolidayCalendarDto>> MapCalendarsAsync(List<HolidayCalendar> rows, Guid tenantId)
    {
        var ids = rows.Select(r => r.Id).ToList();
        var year = DateTime.UtcNow.Year;
        var counts = await _db.Holidays.AsNoTracking()
            .Where(h => h.TenantId == tenantId && h.IsActive && ids.Contains(h.HolidayCalendarId) && h.Date.Year == year)
            .GroupBy(h => h.HolidayCalendarId).Select(g => new { g.Key, N = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.N);
        var branchIds = rows.Where(r => r.BranchId.HasValue).Select(r => r.BranchId!.Value).ToList();
        var branches = await _db.Branches.AsNoTracking().Where(b => branchIds.Contains(b.Id))
            .ToDictionaryAsync(b => b.Id, b => b.Name);
        return rows.Select(c => new HolidayCalendarDto
        {
            Id = c.Id, Name = c.Name, Code = c.Code, BranchId = c.BranchId,
            BranchName = c.BranchId.HasValue ? branches.GetValueOrDefault(c.BranchId.Value) : null,
            IsDefault = c.IsDefault, Description = c.Description, HolidaysThisYear = counts.GetValueOrDefault(c.Id)
        }).ToList();
    }

    /* ---------------- Holidays ---------------- */

    public async Task<IReadOnlyList<HolidayDto>> ListHolidaysAsync(Guid tenantId, Guid? calendarId = null, int? year = null)
    {
        if (tenantId == Guid.Empty) return Array.Empty<HolidayDto>();
        var q = HolidayQuery(tenantId);
        if (calendarId.HasValue && calendarId != Guid.Empty) q = q.Where(h => h.HolidayCalendarId == calendarId);
        if (year.HasValue) q = q.Where(h => h.Date.Year == year);
        return (await q.OrderBy(h => h.Date).ToListAsync()).Select(MapHoliday).ToList();
    }

    public async Task<HolidayDto?> GetHolidayAsync(Guid id, Guid tenantId)
    {
        if (tenantId == Guid.Empty) return null;
        var h = await HolidayQuery(tenantId).FirstOrDefaultAsync(x => x.Id == id);
        return h == null ? null : MapHoliday(h);
    }

    /// <summary>Adds a holiday; with EndDate, one row per day (e.g. a three-day Eid).</summary>
    public async Task<IReadOnlyList<HolidayDto>> CreateHolidayAsync(SaveHolidayDto dto, Guid tenantId, Guid userId)
    {
        await LoadCalendarAsync(dto.HolidayCalendarId, tenantId);
        var (type, name) = ValidateHoliday(dto);
        var from = dto.Date.Date;
        var to = (dto.EndDate ?? dto.Date).Date;
        if (to < from) throw new ValidationException("End date cannot be before the start date.");
        if ((to - from).TotalDays + 1 > MaxSpanDays) throw new ValidationException($"A holiday can span at most {MaxSpanDays} days.");

        var taken = await _db.Holidays.AsNoTracking()
            .Where(h => h.TenantId == tenantId && h.HolidayCalendarId == dto.HolidayCalendarId && h.IsActive && h.Date >= from && h.Date <= to)
            .Select(h => h.Date).ToListAsync();
        if (taken.Count > 0)
            throw new ValidationException($"This calendar already has a holiday on {taken.Min():yyyy-MM-dd}.");

        var created = new List<Holiday>();
        for (var d = from; d <= to; d = d.AddDays(1))
        {
            var h = new Holiday
            {
                TenantId = tenantId, HolidayCalendarId = dto.HolidayCalendarId, Date = d, Name = name, HolidayType = type,
                IsHalfDay = dto.IsHalfDay, Notes = string.IsNullOrWhiteSpace(dto.Notes) ? null : dto.Notes.Trim(),
                CreatedBy = userId.ToString()
            };
            _db.Holidays.Add(h);
            created.Add(h);
        }
        await _db.SaveChangesAsync();
        var ids = created.Select(c => c.Id).ToList();
        return (await HolidayQuery(tenantId).Where(h => ids.Contains(h.Id)).OrderBy(h => h.Date).ToListAsync()).Select(MapHoliday).ToList();
    }

    public async Task<HolidayDto> UpdateHolidayAsync(Guid id, SaveHolidayDto dto, Guid tenantId, Guid userId)
    {
        RequireTenant(tenantId);
        var e = await _db.Holidays.FirstOrDefaultAsync(h => h.Id == id && h.TenantId == tenantId && h.IsActive)
                ?? throw new NotFoundException("Holiday not found.");
        if (dto.HolidayCalendarId == Guid.Empty) dto.HolidayCalendarId = e.HolidayCalendarId;
        if (dto.HolidayCalendarId != e.HolidayCalendarId) await LoadCalendarAsync(dto.HolidayCalendarId, tenantId);
        if (dto.Date == default) dto.Date = e.Date;
        var (type, name) = ValidateHoliday(dto);
        var date = dto.Date.Date;
        if (await _db.Holidays.AnyAsync(h => h.TenantId == tenantId && h.IsActive && h.Id != id
                                             && h.HolidayCalendarId == dto.HolidayCalendarId && h.Date == date))
            throw new ValidationException($"This calendar already has a holiday on {date:yyyy-MM-dd}.");

        e.HolidayCalendarId = dto.HolidayCalendarId;
        e.Date = date;
        e.Name = name;
        e.HolidayType = type;
        e.IsHalfDay = dto.IsHalfDay;
        e.Notes = string.IsNullOrWhiteSpace(dto.Notes) ? null : dto.Notes.Trim();
        e.UpdatedAt = DateTime.UtcNow;
        e.UpdatedBy = userId.ToString();
        await _db.SaveChangesAsync();
        return (await GetHolidayAsync(id, tenantId))!;
    }

    public async Task DeleteHolidayAsync(Guid id, Guid tenantId, Guid userId)
    {
        RequireTenant(tenantId);
        var e = await _db.Holidays.FirstOrDefaultAsync(h => h.Id == id && h.TenantId == tenantId && h.IsActive)
                ?? throw new NotFoundException("Holiday not found.");
        e.IsActive = false;
        e.UpdatedAt = DateTime.UtcNow;
        e.UpdatedBy = userId.ToString();
        await _db.SaveChangesAsync();
    }

    private static (string type, string name) ValidateHoliday(SaveHolidayDto dto)
    {
        if (dto.Date == default) throw new ValidationException("Date is required.");
        if (string.IsNullOrWhiteSpace(dto.Name)) throw new ValidationException("Holiday name is required.");
        var type = string.IsNullOrWhiteSpace(dto.HolidayType) ? "Public"
            : HolidayTypes.FirstOrDefault(t => t.Equals(dto.HolidayType.Trim(), StringComparison.OrdinalIgnoreCase))
              ?? throw new ValidationException("Holiday type must be Public, Company or Optional.");
        return (type, dto.Name.Trim());
    }

    private IQueryable<Holiday> HolidayQuery(Guid tenantId) =>
        _db.Holidays.AsNoTracking().Include(h => h.HolidayCalendar)
            .Where(h => h.TenantId == tenantId && h.IsActive);

    private static HolidayDto MapHoliday(Holiday h) => new()
    {
        Id = h.Id, HolidayCalendarId = h.HolidayCalendarId, CalendarName = h.HolidayCalendar?.Name,
        Date = h.Date, DayOfWeek = h.Date.DayOfWeek.ToString(), Name = h.Name, HolidayType = h.HolidayType,
        IsHalfDay = h.IsHalfDay, Notes = h.Notes
    };

    private static void RequireTenant(Guid tenantId)
    {
        if (tenantId == Guid.Empty) throw new ValidationException("Tenant is required.");
    }

    /* ---------------- Attendance support ---------------- */

    /// <summary>
    /// Holidays that count as days off (Public and Company, not Optional) for each employee over a range:
    /// the calendar of the employee's work location, else the tenant's default calendar.
    /// </summary>
    public static async Task<Dictionary<Guid, Dictionary<DateTime, Holiday>>> ForEmployeesAsync(
        ERPDbContext db, Guid tenantId, IReadOnlyCollection<(Guid EmployeeId, Guid? BranchId)> employees, DateTime from, DateTime to)
    {
        var calendars = await db.HolidayCalendars.AsNoTracking().Where(c => c.TenantId == tenantId && c.IsActive).ToListAsync();
        var result = new Dictionary<Guid, Dictionary<DateTime, Holiday>>();
        if (calendars.Count == 0) return result;
        var calIds = calendars.Select(c => c.Id).ToList();
        var holidays = await db.Holidays.AsNoTracking()
            .Where(h => h.TenantId == tenantId && h.IsActive && calIds.Contains(h.HolidayCalendarId)
                        && h.HolidayType != "Optional" && h.Date >= from.Date && h.Date <= to.Date)
            .ToListAsync();
        var byCal = holidays.GroupBy(h => h.HolidayCalendarId)
            .ToDictionary(g => g.Key, g => g.GroupBy(h => h.Date.Date).ToDictionary(x => x.Key, x => x.First()));
        var def = calendars.FirstOrDefault(c => c.IsDefault);
        foreach (var (empId, branchId) in employees)
        {
            var cal = (branchId.HasValue ? calendars.FirstOrDefault(c => c.BranchId == branchId) : null) ?? def;
            if (cal != null && byCal.TryGetValue(cal.Id, out var days)) result[empId] = days;
        }
        return result;
    }
}
