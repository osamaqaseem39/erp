using System.Globalization;
using ERP.Domain.HRM;
using ERP.Infrastructure.Database;
using ERP.Shared.DTOs.HRM;
using ERP.Shared.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace ERP.Application.HRM;

public interface IShiftService
{
    Task<IReadOnlyList<ShiftDto>> ListShiftsAsync(Guid tenantId);
    Task<ShiftDto?> GetShiftAsync(Guid id, Guid tenantId);
    Task<ShiftDto> CreateShiftAsync(SaveShiftDto dto, Guid tenantId, Guid userId);
    Task<ShiftDto> UpdateShiftAsync(Guid id, SaveShiftDto dto, Guid tenantId, Guid userId);
    Task DeleteShiftAsync(Guid id, Guid tenantId, Guid userId);

    Task<IReadOnlyList<ShiftAssignmentDto>> ListAssignmentsAsync(Guid tenantId, Guid? employeeId = null, Guid? shiftId = null);
    Task<ShiftAssignmentDto?> GetAssignmentAsync(Guid id, Guid tenantId);
    Task<IReadOnlyList<ShiftAssignmentDto>> AssignAsync(SaveShiftAssignmentDto dto, Guid tenantId, Guid userId);
    Task<ShiftAssignmentDto> UpdateAssignmentAsync(Guid id, SaveShiftAssignmentDto dto, Guid tenantId, Guid userId);
    Task DeleteAssignmentAsync(Guid id, Guid tenantId, Guid userId);

    Task<AttendanceSheetDto> AttendanceSheetAsync(Guid tenantId, DateTime from, DateTime to, Guid? employeeId = null, Guid? departmentId = null);
}

/// <summary>
/// Shift definitions, employee shift rosters and the daily attendance evaluation against the shift
/// (late, early leave, half day, overtime, weekly off, leave, absent).
/// Clock-ins are stored in UTC; shift times are local to the shift's (or company's) timezone.
/// </summary>
public class ShiftService : IShiftService
{
    public const int MaxSheetDays = 62;
    private static readonly string[] DayNames = { "Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat" };

    private readonly ERPDbContext _db;

    public ShiftService(ERPDbContext db) => _db = db;

    /* ---------------- Shifts ---------------- */

    public async Task<IReadOnlyList<ShiftDto>> ListShiftsAsync(Guid tenantId)
    {
        if (tenantId == Guid.Empty) return Array.Empty<ShiftDto>();
        var shifts = await _db.Shifts.AsNoTracking().Where(s => s.TenantId == tenantId && s.IsActive)
            .OrderByDescending(s => s.IsDefault).ThenBy(s => s.ShiftName).ToListAsync();
        var counts = await CurrentCountsAsync(tenantId);
        return shifts.Select(s => MapShift(s, counts.GetValueOrDefault(s.Id))).ToList();
    }

    public async Task<ShiftDto?> GetShiftAsync(Guid id, Guid tenantId)
    {
        if (tenantId == Guid.Empty) return null;
        var s = await _db.Shifts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId && x.IsActive);
        if (s == null) return null;
        var counts = await CurrentCountsAsync(tenantId);
        return MapShift(s, counts.GetValueOrDefault(s.Id));
    }

    public async Task<ShiftDto> CreateShiftAsync(SaveShiftDto dto, Guid tenantId, Guid userId)
    {
        RequireTenant(tenantId);
        var entity = new Shift { TenantId = tenantId, CreatedBy = userId.ToString() };
        await ApplyShiftAsync(entity, dto, tenantId);
        _db.Shifts.Add(entity);
        await _db.SaveChangesAsync();
        return (await GetShiftAsync(entity.Id, tenantId))!;
    }

    public async Task<ShiftDto> UpdateShiftAsync(Guid id, SaveShiftDto dto, Guid tenantId, Guid userId)
    {
        RequireTenant(tenantId);
        var entity = await _db.Shifts.FirstOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId && x.IsActive)
                     ?? throw new NotFoundException("Shift not found.");
        await ApplyShiftAsync(entity, dto, tenantId);
        entity.UpdatedAt = DateTime.UtcNow;
        entity.UpdatedBy = userId.ToString();
        await _db.SaveChangesAsync();
        return (await GetShiftAsync(id, tenantId))!;
    }

    public async Task DeleteShiftAsync(Guid id, Guid tenantId, Guid userId)
    {
        RequireTenant(tenantId);
        var entity = await _db.Shifts.FirstOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId && x.IsActive)
                     ?? throw new NotFoundException("Shift not found.");
        var today = DateTime.UtcNow.Date;
        var inUse = await _db.ShiftAssignments.AnyAsync(a => a.TenantId == tenantId && a.IsActive && a.ShiftId == id
                                                           && (a.EffectiveTo == null || a.EffectiveTo >= today));
        if (inUse) throw new ValidationException("This shift is assigned to employees. End those assignments first.");
        entity.IsActive = false;
        entity.IsDefault = false;
        entity.UpdatedAt = DateTime.UtcNow;
        entity.UpdatedBy = userId.ToString();
        await _db.SaveChangesAsync();
    }

    private async Task ApplyShiftAsync(Shift e, SaveShiftDto dto, Guid tenantId)
    {
        if (string.IsNullOrWhiteSpace(dto.ShiftName)) throw new ValidationException("Shift name is required.");
        var start = ParseTime(dto.StartTime, "Start time");
        var end = ParseTime(dto.EndTime, "End time");
        if (start == end) throw new ValidationException("Start and end time cannot be the same.");
        if (dto.GracePeriodMinutes < 0 || dto.BreakMinutes < 0 || dto.HalfDayMinutes < 0 || dto.OvertimeAfterMinutes < 0)
            throw new ValidationException("Minutes cannot be negative.");

        var code = string.IsNullOrWhiteSpace(dto.Code) ? null : dto.Code.Trim().ToUpperInvariant();
        if (code != null && await _db.Shifts.AnyAsync(s => s.TenantId == tenantId && s.IsActive && s.Id != e.Id && s.Code == code))
            throw new ValidationException($"Shift code '{code}' is already used.");

        var overnight = dto.IsOvernight || end <= start;
        var scheduled = (int)((overnight ? end.Add(TimeSpan.FromDays(1)) : end) - start).TotalMinutes;
        if (dto.BreakMinutes >= scheduled) throw new ValidationException("Break must be shorter than the shift.");

        var tz = string.IsNullOrWhiteSpace(dto.TimeZone) ? null : dto.TimeZone.Trim();
        if (tz != null && !TryZone(tz, out _)) throw new ValidationException($"Unknown timezone '{tz}'. Use e.g. Asia/Karachi.");

        e.ShiftName = dto.ShiftName.Trim();
        e.Code = code;
        e.StartTime = start;
        e.EndTime = end;
        e.IsOvernight = overnight;
        e.GracePeriodMinutes = dto.GracePeriodMinutes;
        e.BreakMinutes = dto.BreakMinutes;
        e.HalfDayMinutes = dto.HalfDayMinutes;
        e.OvertimeAfterMinutes = dto.OvertimeAfterMinutes ?? 30;
        e.WeeklyOffDays = NormalizeOffDays(dto.WeeklyOffDays);
        e.TimeZone = tz;
        e.IsDefault = dto.IsDefault;

        if (dto.IsDefault)
        {
            var others = await _db.Shifts.Where(s => s.TenantId == tenantId && s.IsDefault && s.Id != e.Id).ToListAsync();
            foreach (var o in others) o.IsDefault = false;
        }
    }

    private async Task<Dictionary<Guid, int>> CurrentCountsAsync(Guid tenantId)
    {
        var today = DateTime.UtcNow.Date;
        return await _db.ShiftAssignments.AsNoTracking()
            .Where(a => a.TenantId == tenantId && a.IsActive && a.EffectiveFrom <= today && (a.EffectiveTo == null || a.EffectiveTo >= today))
            .GroupBy(a => a.ShiftId)
            .Select(g => new { g.Key, N = g.Select(x => x.EmployeeId).Distinct().Count() })
            .ToDictionaryAsync(x => x.Key, x => x.N);
    }

    /* ---------------- Assignments ---------------- */

    public async Task<IReadOnlyList<ShiftAssignmentDto>> ListAssignmentsAsync(Guid tenantId, Guid? employeeId = null, Guid? shiftId = null)
    {
        if (tenantId == Guid.Empty) return Array.Empty<ShiftAssignmentDto>();
        var q = AssignmentQuery(tenantId);
        if (employeeId.HasValue && employeeId != Guid.Empty) q = q.Where(a => a.EmployeeId == employeeId);
        if (shiftId.HasValue && shiftId != Guid.Empty) q = q.Where(a => a.ShiftId == shiftId);
        var rows = await q.OrderBy(a => a.Employee.FirstName).ThenByDescending(a => a.EffectiveFrom).ToListAsync();
        return rows.Select(MapAssignment).ToList();
    }

    public async Task<ShiftAssignmentDto?> GetAssignmentAsync(Guid id, Guid tenantId)
    {
        if (tenantId == Guid.Empty) return null;
        var a = await AssignmentQuery(tenantId).FirstOrDefaultAsync(x => x.Id == id);
        return a == null ? null : MapAssignment(a);
    }

    /// <summary>
    /// Assigns a shift from a date. An employee's open-ended assignment that started earlier is closed the
    /// day before; any other overlap is refused.
    /// </summary>
    public async Task<IReadOnlyList<ShiftAssignmentDto>> AssignAsync(SaveShiftAssignmentDto dto, Guid tenantId, Guid userId)
    {
        RequireTenant(tenantId);
        var ids = (dto.EmployeeIds is { Count: > 0 } ? dto.EmployeeIds : new List<Guid> { dto.EmployeeId })
            .Where(x => x != Guid.Empty).Distinct().ToList();
        if (ids.Count == 0) throw new ValidationException("Employee is required.");
        var (from, to) = ValidateRange(dto.EffectiveFrom, dto.EffectiveTo);
        await RequireShiftAsync(dto.ShiftId, tenantId);

        var found = await _db.Employees.Where(e => e.TenantId == tenantId && ids.Contains(e.Id)).Select(e => e.Id).ToListAsync();
        if (found.Count != ids.Count) throw new NotFoundException("Employee not found.");

        var created = new List<ShiftAssignment>();
        foreach (var empId in ids)
        {
            var existing = await _db.ShiftAssignments
                .Where(a => a.TenantId == tenantId && a.IsActive && a.EmployeeId == empId).ToListAsync();
            foreach (var a in existing)
            {
                if (!Overlaps(a.EffectiveFrom, a.EffectiveTo, from, to)) continue;
                if (a.EffectiveTo == null && a.EffectiveFrom < from)
                {
                    a.EffectiveTo = from.AddDays(-1);
                    a.UpdatedAt = DateTime.UtcNow;
                    a.UpdatedBy = userId.ToString();
                    continue;
                }
                throw new ValidationException($"The employee already has a shift from {a.EffectiveFrom:yyyy-MM-dd}" +
                                              (a.EffectiveTo.HasValue ? $" to {a.EffectiveTo:yyyy-MM-dd}" : "") + " that overlaps these dates.");
            }

            var entity = new ShiftAssignment
            {
                TenantId = tenantId,
                EmployeeId = empId,
                ShiftId = dto.ShiftId,
                EffectiveFrom = from,
                EffectiveTo = to,
                Notes = string.IsNullOrWhiteSpace(dto.Notes) ? null : dto.Notes.Trim(),
                CreatedBy = userId.ToString()
            };
            _db.ShiftAssignments.Add(entity);
            created.Add(entity);
        }
        await _db.SaveChangesAsync();

        var createdIds = created.Select(c => c.Id).ToList();
        var rows = await AssignmentQuery(tenantId).Where(a => createdIds.Contains(a.Id)).ToListAsync();
        return rows.Select(MapAssignment).ToList();
    }

    public async Task<ShiftAssignmentDto> UpdateAssignmentAsync(Guid id, SaveShiftAssignmentDto dto, Guid tenantId, Guid userId)
    {
        RequireTenant(tenantId);
        var entity = await _db.ShiftAssignments.FirstOrDefaultAsync(a => a.Id == id && a.TenantId == tenantId && a.IsActive)
                     ?? throw new NotFoundException("Shift assignment not found.");
        if (dto.EmployeeId != Guid.Empty && dto.EmployeeId != entity.EmployeeId)
            throw new ValidationException("An assignment cannot be moved to another employee.");
        var (from, to) = ValidateRange(dto.EffectiveFrom == default ? entity.EffectiveFrom : dto.EffectiveFrom, dto.EffectiveTo);
        var shiftId = dto.ShiftId == Guid.Empty ? entity.ShiftId : dto.ShiftId;
        await RequireShiftAsync(shiftId, tenantId);

        var clash = await _db.ShiftAssignments.Where(a => a.TenantId == tenantId && a.IsActive && a.EmployeeId == entity.EmployeeId && a.Id != id)
            .ToListAsync();
        if (clash.Any(a => Overlaps(a.EffectiveFrom, a.EffectiveTo, from, to)))
            throw new ValidationException("These dates overlap another shift assignment for the employee.");

        entity.ShiftId = shiftId;
        entity.EffectiveFrom = from;
        entity.EffectiveTo = to;
        entity.Notes = string.IsNullOrWhiteSpace(dto.Notes) ? null : dto.Notes.Trim();
        entity.UpdatedAt = DateTime.UtcNow;
        entity.UpdatedBy = userId.ToString();
        await _db.SaveChangesAsync();
        return (await GetAssignmentAsync(id, tenantId))!;
    }

    public async Task DeleteAssignmentAsync(Guid id, Guid tenantId, Guid userId)
    {
        RequireTenant(tenantId);
        var entity = await _db.ShiftAssignments.FirstOrDefaultAsync(a => a.Id == id && a.TenantId == tenantId && a.IsActive)
                     ?? throw new NotFoundException("Shift assignment not found.");
        entity.IsActive = false;
        entity.UpdatedAt = DateTime.UtcNow;
        entity.UpdatedBy = userId.ToString();
        await _db.SaveChangesAsync();
    }

    private IQueryable<ShiftAssignment> AssignmentQuery(Guid tenantId) =>
        _db.ShiftAssignments.AsNoTracking().Include(a => a.Employee).Include(a => a.Shift)
            .Where(a => a.TenantId == tenantId && a.IsActive);

    private async Task RequireShiftAsync(Guid shiftId, Guid tenantId)
    {
        if (shiftId == Guid.Empty) throw new ValidationException("Shift is required.");
        if (!await _db.Shifts.AnyAsync(s => s.Id == shiftId && s.TenantId == tenantId && s.IsActive))
            throw new NotFoundException("Shift not found.");
    }

    private static (DateTime from, DateTime? to) ValidateRange(DateTime from, DateTime? to)
    {
        if (from == default) throw new ValidationException("Effective from date is required.");
        var f = from.Date;
        var t = to?.Date;
        if (t.HasValue && t < f) throw new ValidationException("Effective to date cannot be before the from date.");
        return (f, t);
    }

    private static bool Overlaps(DateTime aFrom, DateTime? aTo, DateTime bFrom, DateTime? bTo) =>
        (aTo == null || aTo >= bFrom) && (bTo == null || bTo >= aFrom);

    /* ---------------- Attendance evaluation ---------------- */

    public async Task<AttendanceSheetDto> AttendanceSheetAsync(Guid tenantId, DateTime from, DateTime to, Guid? employeeId = null, Guid? departmentId = null)
    {
        RequireTenant(tenantId);
        var f = from.Date;
        var t = to.Date;
        if (from == default || to == default) throw new ValidationException("From and to dates are required.");
        if (t < f) throw new ValidationException("To date cannot be before from date.");
        if ((t - f).TotalDays + 1 > MaxSheetDays) throw new ValidationException($"Choose a range of at most {MaxSheetDays} days.");

        var empQ = _db.Employees.AsNoTracking().Where(e => e.TenantId == tenantId && e.IsActive && !e.IsDeleted);
        if (employeeId.HasValue && employeeId != Guid.Empty) empQ = empQ.Where(e => e.Id == employeeId);
        else empQ = empQ.Where(e => e.Status != "Terminated");
        if (departmentId.HasValue && departmentId != Guid.Empty) empQ = empQ.Where(e => e.DepartmentId == departmentId);
        var employees = await empQ.OrderBy(e => e.FirstName).ThenBy(e => e.LastName).ToListAsync();
        var empIds = employees.Select(e => e.Id).ToList();

        var shifts = await _db.Shifts.AsNoTracking().Where(s => s.TenantId == tenantId).ToDictionaryAsync(s => s.Id);
        var defaultShift = shifts.Values.FirstOrDefault(s => s.IsDefault && s.IsActive);
        var assignments = await _db.ShiftAssignments.AsNoTracking()
            .Where(a => a.TenantId == tenantId && a.IsActive && empIds.Contains(a.EmployeeId)
                        && a.EffectiveFrom <= t && (a.EffectiveTo == null || a.EffectiveTo >= f))
            .ToListAsync();

        // Entries are UTC; pull a day either side so night shifts and timezone offsets are covered.
        var entries = await _db.TimeEntries.AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.IsActive && empIds.Contains(x.EmployeeId)
                        && x.ClockIn >= f.AddDays(-2) && x.ClockIn < t.AddDays(3))
            .ToListAsync();
        var leaves = await _db.LeaveRequests.AsNoTracking()
            .Where(l => l.TenantId == tenantId && l.IsActive && empIds.Contains(l.EmployeeId)
                        && l.Status == "Approved" && l.StartDate.Date <= t && l.EndDate.Date >= f)
            .ToListAsync();

        var holidays = await HolidayService.ForEmployeesAsync(_db, tenantId,
            employees.Select(e => (e.Id, e.WorkLocationId)).ToList(), f, t);

        var policies = await AttendancePolicyService.ActiveAsync(_db, tenantId);
        var companyZone = await CompanyZoneAsync(tenantId);
        var sheet = new AttendanceSheetDto { From = f, To = t };

        foreach (var emp in employees)
        {
            var name = $"{emp.FirstName} {emp.LastName}".Trim();
            var empAssignments = assignments.Where(a => a.EmployeeId == emp.Id).ToList();
            var empEntries = entries.Where(x => x.EmployeeId == emp.Id).ToList();
            var empLeaves = leaves.Where(l => l.EmployeeId == emp.Id).ToList();
            var sum = new ShiftAttendanceSummaryDto { EmployeeId = emp.Id, EmployeeName = name, EmployeeCode = emp.EmployeeCode };
            var policy = AttendancePolicyService.Resolve(policies, emp);

            for (var d = f; d <= t; d = d.AddDays(1))
            {
                var a = empAssignments.FirstOrDefault(x => x.EffectiveFrom <= d && (x.EffectiveTo == null || x.EffectiveTo >= d));
                var shift = a != null && shifts.TryGetValue(a.ShiftId, out var s) ? s : defaultShift;
                var onLeave = empLeaves.Any(l => l.StartDate.Date <= d && l.EndDate.Date >= d);
                var holiday = holidays.TryGetValue(emp.Id, out var hd) && hd.TryGetValue(d, out var h) ? h : null;
                var day = Evaluate(d, shift, empEntries, onLeave, companyZone, holiday, policy);
                day.EmployeeId = emp.Id;
                day.EmployeeName = name;
                day.EmployeeCode = emp.EmployeeCode;
                sheet.Days.Add(day);
                Accumulate(sum, day);
            }
            AttendancePolicyService.ApplyDeductions(sum, policy);
            sheet.Summary.Add(sum);
        }
        return sheet;
    }

    /// <summary>Evaluates one employee-day against a shift. Public for tests.</summary>
    /// <param name="holiday">A holiday that applies to this employee and day (full or half day), if any.</param>
    /// <param name="policy">The attendance policy for this employee, if any: grace, half-day and overtime rules.</param>
    public static AttendanceDayDto Evaluate(DateTime date, Shift? shift, IEnumerable<TimeEntry> entries, bool onLeave, TimeZoneInfo fallbackZone,
        Holiday? holiday = null, AttendancePolicy? policy = null)
    {
        var day = EvaluateCore(date, shift, entries, onLeave, fallbackZone, holiday, policy);
        if (policy is { OvertimeAllowed: false }) day.OvertimeMinutes = 0;
        return day;
    }

    private static AttendanceDayDto EvaluateCore(DateTime date, Shift? shift, IEnumerable<TimeEntry> entries, bool onLeave, TimeZoneInfo fallbackZone,
        Holiday? holiday, AttendancePolicy? policy)
    {
        var zone = shift?.TimeZone != null && TryZone(shift.TimeZone, out var z) ? z : fallbackZone;
        var day = new AttendanceDayDto { Date = date.Date, ShiftName = shift?.ShiftName, HolidayName = holiday?.Name };
        var halfHoliday = holiday is { IsHalfDay: true };

        DateTime windowStart, windowEnd, start = default, end = default;
        if (shift != null)
        {
            start = date.Date + shift.StartTime;
            end = date.Date + shift.EndTime;
            if (shift.IsOvernight || end <= start) end = end.AddDays(1);
            day.ScheduledMinutes = Math.Max(0, (int)(end - start).TotalMinutes - shift.BreakMinutes);
            if (halfHoliday)
            {
                // Half working day: the shift ends halfway, with no break.
                end = start.AddMinutes((end - start).TotalMinutes / 2);
                day.ScheduledMinutes = (int)(end - start).TotalMinutes;
            }
            // Punches belong to this shift from 4h before it starts until the next day's window opens.
            windowStart = start.AddHours(-4);
            windowEnd = windowStart.AddDays(1);
        }
        else
        {
            windowStart = date.Date;
            windowEnd = date.Date.AddDays(1);
        }

        var local = entries
            .Select(x => (In: ToLocal(x.ClockIn, zone), Out: x.ClockOut.HasValue ? ToLocal(x.ClockOut.Value, zone) : (DateTime?)null))
            .Where(x => x.In >= windowStart && x.In < windowEnd)
            .OrderBy(x => x.In)
            .ToList();

        var gross = 0;
        foreach (var p in local)
            if (p.Out.HasValue && p.Out > p.In) gross += (int)(p.Out.Value - p.In).TotalMinutes;
        day.MissingCheckOut = local.Any(p => p.Out == null);
        if (local.Count > 0)
        {
            day.FirstIn = local[0].In.ToString("HH:mm", CultureInfo.InvariantCulture);
            var lastOut = local.Where(p => p.Out.HasValue).Select(p => p.Out!.Value).DefaultIfEmpty().Max();
            if (lastOut != default) day.LastOut = lastOut.ToString("HH:mm", CultureInfo.InvariantCulture);
        }

        if (shift == null)
        {
            day.WorkedMinutes = gross;
            day.Status = "NoShift";
            return day;
        }

        var breakMinutes = halfHoliday ? 0 : shift.BreakMinutes;
        var net = Math.Max(0, gross - (gross > breakMinutes ? breakMinutes : 0));
        day.WorkedMinutes = net;
        var isOff = OffDays(shift.WeeklyOffDays).Contains(date.DayOfWeek);

        if (isOff)
        {
            day.ScheduledMinutes = 0;
            if (local.Count == 0) { day.Status = "WeeklyOff"; return day; }
            day.Status = "WorkedOnOff";
            day.OvertimeMinutes = net;
            return day;
        }
        if (holiday != null && !halfHoliday)
        {
            day.ScheduledMinutes = 0;
            if (local.Count == 0) { day.Status = "Holiday"; return day; }
            day.Status = "WorkedOnHoliday";
            day.OvertimeMinutes = net;
            return day;
        }
        if (onLeave && local.Count == 0) { day.Status = "OnLeave"; return day; }
        if (local.Count == 0) { day.Status = "Absent"; return day; }

        var firstIn = local[0].In;
        var late = (int)(firstIn - start).TotalMinutes;
        if (late > (policy?.LateGraceMinutes ?? shift.GracePeriodMinutes)) day.LateMinutes = late;

        if (day.LastOut != null)
        {
            var lastOut = local.Where(p => p.Out.HasValue).Max(p => p.Out!.Value);
            var early = (int)(end - lastOut).TotalMinutes;
            if (early > (policy?.EarlyLeaveGraceMinutes ?? shift.GracePeriodMinutes)) day.EarlyLeaveMinutes = early;
        }

        var extra = net - day.ScheduledMinutes;
        if (extra > 0 && extra >= Math.Max(1, policy?.OvertimeAfterMinutes ?? shift.OvertimeAfterMinutes)) day.OvertimeMinutes = extra;

        var halfDay = shift.HalfDayMinutes > 0 && !halfHoliday ? shift.HalfDayMinutes : day.ScheduledMinutes / 2;
        if (policy is { MissingCheckOutAsAbsent: true } && day.MissingCheckOut && net == 0) day.Status = "Absent";
        else if (!day.MissingCheckOut && net < halfDay) day.Status = "HalfDay";
        else if (policy?.HalfDayIfLateByMinutes is int lateCap && day.LateMinutes > lateCap) day.Status = "HalfDay";
        else if (day.LateMinutes > 0) day.Status = "Late";
        else day.Status = "Present";
        return day;
    }

    private static void Accumulate(ShiftAttendanceSummaryDto s, AttendanceDayDto d)
    {
        switch (d.Status)
        {
            case "Present": s.PresentDays++; break;
            case "Late": s.PresentDays++; s.LateDays++; break;
            case "HalfDay": s.HalfDays++; break;
            case "Absent": s.AbsentDays++; break;
            case "OnLeave": s.LeaveDays++; break;
            case "WeeklyOff": s.OffDays++; break;
            case "WorkedOnOff": s.OffDays++; break;
            case "Holiday": s.HolidayDays++; break;
            case "WorkedOnHoliday": s.HolidayDays++; break;
            case "NoShift": if (d.WorkedMinutes > 0) s.PresentDays++; break;
        }
        s.WorkedMinutes += d.WorkedMinutes;
        s.LateMinutes += d.LateMinutes;
        s.EarlyLeaveMinutes += d.EarlyLeaveMinutes;
        if (d.EarlyLeaveMinutes > 0) s.EarlyLeaveDays++;
        if (d.MissingCheckOut) s.MissingCheckOutDays++;
        s.OvertimeMinutes += d.OvertimeMinutes;
    }

    /* ---------------- Helpers ---------------- */

    private async Task<TimeZoneInfo> CompanyZoneAsync(Guid tenantId)
    {
        var id = await _db.Companies.AsNoTracking().Where(c => c.TenantId == tenantId && c.IsActive)
            .OrderBy(c => c.CreatedAt).Select(c => c.TimeZone).FirstOrDefaultAsync();
        return !string.IsNullOrWhiteSpace(id) && TryZone(id, out var z) ? z : TimeZoneInfo.Utc;
    }

    public static bool TryZone(string id, out TimeZoneInfo zone)
    {
        try { zone = TimeZoneInfo.FindSystemTimeZoneById(id); return true; }
        catch (Exception) { zone = TimeZoneInfo.Utc; return false; }
    }

    private static DateTime ToLocal(DateTime utc, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), zone);

    public static TimeSpan ParseTime(string? value, string label)
    {
        if (string.IsNullOrWhiteSpace(value)) throw new ValidationException($"{label} is required.");
        var formats = new[] { @"hh\:mm", @"h\:mm", @"hh\:mm\:ss", @"h\:mm\:ss" };
        if (TimeSpan.TryParseExact(value.Trim(), formats, CultureInfo.InvariantCulture, out var ts) && ts >= TimeSpan.Zero && ts < TimeSpan.FromDays(1))
            return ts;
        throw new ValidationException($"{label} must be a time like 09:00.");
    }

    public static string NormalizeOffDays(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "Sun";
        var picked = new List<string>();
        foreach (var raw in value.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var key = raw.Trim();
            var match = DayNames.FirstOrDefault(n => key.StartsWith(n, StringComparison.OrdinalIgnoreCase));
            if (match == null) throw new ValidationException($"Unknown weekly off day '{key}'. Use Sun, Mon, Tue, Wed, Thu, Fri or Sat.");
            if (!picked.Contains(match)) picked.Add(match);
        }
        if (picked.Count == 7) throw new ValidationException("A shift needs at least one working day.");
        return string.Join(",", DayNames.Where(picked.Contains));
    }

    private static HashSet<DayOfWeek> OffDays(string? value) =>
        (value ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(v => Array.FindIndex(DayNames, n => n.Equals(v.Trim(), StringComparison.OrdinalIgnoreCase)))
            .Where(i => i >= 0).Select(i => (DayOfWeek)i).ToHashSet();

    private static void RequireTenant(Guid tenantId)
    {
        if (tenantId == Guid.Empty) throw new ValidationException("Tenant is required.");
    }

    private static ShiftDto MapShift(Shift s, int assigned)
    {
        var end = s.EndTime <= s.StartTime || s.IsOvernight ? s.EndTime.Add(TimeSpan.FromDays(1)) : s.EndTime;
        return new ShiftDto
        {
            Id = s.Id,
            ShiftName = s.ShiftName,
            Code = s.Code,
            StartTime = s.StartTime.ToString(@"hh\:mm"),
            EndTime = s.EndTime.ToString(@"hh\:mm"),
            IsOvernight = s.IsOvernight,
            GracePeriodMinutes = s.GracePeriodMinutes,
            BreakMinutes = s.BreakMinutes,
            HalfDayMinutes = s.HalfDayMinutes,
            OvertimeAfterMinutes = s.OvertimeAfterMinutes,
            WeeklyOffDays = s.WeeklyOffDays,
            TimeZone = s.TimeZone,
            IsDefault = s.IsDefault,
            ScheduledMinutes = Math.Max(0, (int)(end - s.StartTime).TotalMinutes - s.BreakMinutes),
            AssignedEmployees = assigned
        };
    }

    private static ShiftAssignmentDto MapAssignment(ShiftAssignment a)
    {
        var today = DateTime.UtcNow.Date;
        return new ShiftAssignmentDto
        {
            Id = a.Id,
            EmployeeId = a.EmployeeId,
            EmployeeName = a.Employee == null ? null : $"{a.Employee.FirstName} {a.Employee.LastName}".Trim(),
            ShiftId = a.ShiftId,
            ShiftName = a.Shift?.ShiftName,
            EffectiveFrom = a.EffectiveFrom,
            EffectiveTo = a.EffectiveTo,
            Notes = a.Notes,
            IsCurrent = a.EffectiveFrom <= today && (a.EffectiveTo == null || a.EffectiveTo >= today)
        };
    }
}
