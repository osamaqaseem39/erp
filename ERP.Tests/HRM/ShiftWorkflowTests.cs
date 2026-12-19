using ERP.Application.HRM;
using ERP.Domain.Core;
using ERP.Domain.HRM;
using ERP.Infrastructure.Database;
using ERP.Shared.DTOs.HRM;
using ERP.Shared.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace ERP.Tests.HRM;

public class ShiftWorkflowTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid OtherTenant = Guid.NewGuid();
    private static readonly Guid User = Guid.NewGuid();
    private static readonly Guid Emp1 = Guid.NewGuid();
    private static readonly Guid Emp2 = Guid.NewGuid();

    private static ERPDbContext Db() => new(new DbContextOptionsBuilder<ERPDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private static async Task SeedAsync(ERPDbContext db)
    {
        foreach (var (id, code, first) in new[] { (Emp1, "E-1", "Ada"), (Emp2, "E-2", "Bob") })
            db.Employees.Add(new Employee
            {
                Id = id, TenantId = Tenant, EmployeeCode = code, FirstName = first, LastName = "X",
                WorkEmail = $"{code}@example.com", DateHired = new DateTime(2025, 1, 1), Status = "Active", IsActive = true
            });
        await db.SaveChangesAsync();
    }

    private static SaveShiftDto Morning(bool isDefault = false) => new()
    {
        ShiftName = "Morning", Code = "m", StartTime = "09:00", EndTime = "17:00",
        GracePeriodMinutes = 15, BreakMinutes = 60, WeeklyOffDays = "sun", IsDefault = isDefault
    };

    private static Shift Rule(string start = "09:00", string end = "17:00", int grace = 15, int brk = 60, string off = "Sun", int otAfter = 30) => new()
    {
        ShiftName = "S", StartTime = TimeSpan.Parse(start), EndTime = TimeSpan.Parse(end),
        GracePeriodMinutes = grace, BreakMinutes = brk, WeeklyOffDays = off, OvertimeAfterMinutes = otAfter,
        IsOvernight = TimeSpan.Parse(end) <= TimeSpan.Parse(start)
    };

    private static TimeEntry Punch(DateTime inUtc, DateTime? outUtc) => new() { ClockIn = inUtc, ClockOut = outUtc, Date = inUtc.Date };

    // 2026-06-01 is a Monday.
    private static readonly DateTime Mon = new(2026, 6, 1);

    /* ---------- Shift rules ---------- */

    [Fact]
    public async Task Create_normalizes_and_computes_scheduled_minutes()
    {
        using var db = Db();
        var svc = new ShiftService(db);
        var s = await svc.CreateShiftAsync(Morning(), Tenant, User);
        Assert.Equal("M", s.Code);
        Assert.Equal("Sun", s.WeeklyOffDays);
        Assert.Equal(420, s.ScheduledMinutes);
        Assert.False(s.IsOvernight);
    }

    [Fact]
    public async Task Night_shift_is_overnight_and_only_one_default()
    {
        using var db = Db();
        var svc = new ShiftService(db);
        var a = await svc.CreateShiftAsync(Morning(isDefault: true), Tenant, User);
        var night = await svc.CreateShiftAsync(new SaveShiftDto { ShiftName = "Night", StartTime = "22:00", EndTime = "06:00", IsDefault = true }, Tenant, User);
        Assert.True(night.IsOvernight);
        Assert.Equal(480, night.ScheduledMinutes);
        Assert.False((await svc.GetShiftAsync(a.Id, Tenant))!.IsDefault);
        Assert.True((await svc.GetShiftAsync(night.Id, Tenant))!.IsDefault);
    }

    [Theory]
    [InlineData("", "17:00")]
    [InlineData("9am", "17:00")]
    [InlineData("09:00", "09:00")]
    [InlineData("25:00", "17:00")]
    public async Task Rejects_bad_times(string start, string end)
    {
        using var db = Db();
        var dto = Morning(); dto.StartTime = start; dto.EndTime = end;
        await Assert.ThrowsAsync<ValidationException>(() => new ShiftService(db).CreateShiftAsync(dto, Tenant, User));
    }

    [Fact]
    public async Task Rejects_duplicate_code_bad_offdays_timezone_and_long_break()
    {
        using var db = Db();
        var svc = new ShiftService(db);
        await svc.CreateShiftAsync(Morning(), Tenant, User);
        await Assert.ThrowsAsync<ValidationException>(() => svc.CreateShiftAsync(Morning(), Tenant, User));
        var d1 = Morning(); d1.Code = "x"; d1.WeeklyOffDays = "Funday";
        await Assert.ThrowsAsync<ValidationException>(() => svc.CreateShiftAsync(d1, Tenant, User));
        var d2 = Morning(); d2.Code = "y"; d2.TimeZone = "Mars/Base";
        await Assert.ThrowsAsync<ValidationException>(() => svc.CreateShiftAsync(d2, Tenant, User));
        var d3 = Morning(); d3.Code = "z"; d3.BreakMinutes = 480;
        await Assert.ThrowsAsync<ValidationException>(() => svc.CreateShiftAsync(d3, Tenant, User));
        // Same code is fine in another tenant.
        await svc.CreateShiftAsync(Morning(), OtherTenant, User);
    }

    /* ---------- Assignments ---------- */

    [Fact]
    public async Task New_assignment_closes_open_ended_previous_one()
    {
        using var db = Db();
        await SeedAsync(db);
        var svc = new ShiftService(db);
        var m = await svc.CreateShiftAsync(Morning(), Tenant, User);
        var n = await svc.CreateShiftAsync(new SaveShiftDto { ShiftName = "Night", StartTime = "22:00", EndTime = "06:00" }, Tenant, User);

        var first = (await svc.AssignAsync(new SaveShiftAssignmentDto { EmployeeId = Emp1, ShiftId = m.Id, EffectiveFrom = Mon }, Tenant, User))[0];
        await svc.AssignAsync(new SaveShiftAssignmentDto { EmployeeId = Emp1, ShiftId = n.Id, EffectiveFrom = Mon.AddDays(14) }, Tenant, User);

        var closed = await svc.GetAssignmentAsync(first.Id, Tenant);
        Assert.Equal(Mon.AddDays(13), closed!.EffectiveTo);
        Assert.Equal(2, (await svc.ListAssignmentsAsync(Tenant, Emp1)).Count);
    }

    [Fact]
    public async Task Overlapping_fixed_assignment_is_refused()
    {
        using var db = Db();
        await SeedAsync(db);
        var svc = new ShiftService(db);
        var m = await svc.CreateShiftAsync(Morning(), Tenant, User);
        await svc.AssignAsync(new SaveShiftAssignmentDto { EmployeeId = Emp1, ShiftId = m.Id, EffectiveFrom = Mon, EffectiveTo = Mon.AddDays(30) }, Tenant, User);
        await Assert.ThrowsAsync<ValidationException>(() =>
            svc.AssignAsync(new SaveShiftAssignmentDto { EmployeeId = Emp1, ShiftId = m.Id, EffectiveFrom = Mon.AddDays(10) }, Tenant, User));
        await Assert.ThrowsAsync<ValidationException>(() =>
            svc.AssignAsync(new SaveShiftAssignmentDto { EmployeeId = Emp2, ShiftId = m.Id, EffectiveFrom = Mon, EffectiveTo = Mon.AddDays(-1) }, Tenant, User));
    }

    [Fact]
    public async Task Bulk_assign_and_shift_in_use_cannot_be_deleted()
    {
        using var db = Db();
        await SeedAsync(db);
        var svc = new ShiftService(db);
        var m = await svc.CreateShiftAsync(Morning(), Tenant, User);
        var rows = await svc.AssignAsync(new SaveShiftAssignmentDto { EmployeeIds = new() { Emp1, Emp2 }, ShiftId = m.Id, EffectiveFrom = DateTime.UtcNow.Date }, Tenant, User);
        Assert.Equal(2, rows.Count);
        Assert.Equal(2, (await svc.GetShiftAsync(m.Id, Tenant))!.AssignedEmployees);
        await Assert.ThrowsAsync<ValidationException>(() => svc.DeleteShiftAsync(m.Id, Tenant, User));
    }

    [Fact]
    public async Task Other_tenant_cannot_assign_or_see()
    {
        using var db = Db();
        await SeedAsync(db);
        var svc = new ShiftService(db);
        var m = await svc.CreateShiftAsync(Morning(), Tenant, User);
        await Assert.ThrowsAsync<NotFoundException>(() =>
            svc.AssignAsync(new SaveShiftAssignmentDto { EmployeeId = Emp1, ShiftId = m.Id, EffectiveFrom = Mon }, OtherTenant, User));
        Assert.Empty(await svc.ListShiftsAsync(OtherTenant));
        Assert.Null(await svc.GetShiftAsync(m.Id, OtherTenant));
    }

    /* ---------- Evaluation ---------- */

    [Fact]
    public void On_time_full_day_is_present()
    {
        var d = ShiftService.Evaluate(Mon, Rule(), new[] { Punch(Mon.AddHours(9), Mon.AddHours(17)) }, false, TimeZoneInfo.Utc);
        Assert.Equal("Present", d.Status);
        Assert.Equal(420, d.WorkedMinutes);
        Assert.Equal(0, d.LateMinutes);
        Assert.Equal("09:00", d.FirstIn);
        Assert.Equal("17:00", d.LastOut);
    }

    [Fact]
    public void Within_grace_is_not_late_beyond_grace_is()
    {
        var ok = ShiftService.Evaluate(Mon, Rule(), new[] { Punch(Mon.AddHours(9).AddMinutes(15), Mon.AddHours(17)) }, false, TimeZoneInfo.Utc);
        Assert.Equal("Present", ok.Status);
        var late = ShiftService.Evaluate(Mon, Rule(), new[] { Punch(Mon.AddHours(9).AddMinutes(40), Mon.AddHours(17)) }, false, TimeZoneInfo.Utc);
        Assert.Equal("Late", late.Status);
        Assert.Equal(40, late.LateMinutes);
    }

    [Fact]
    public void Early_leave_half_day_and_overtime()
    {
        var early = ShiftService.Evaluate(Mon, Rule(), new[] { Punch(Mon.AddHours(9), Mon.AddHours(16)) }, false, TimeZoneInfo.Utc);
        Assert.Equal(60, early.EarlyLeaveMinutes);
        Assert.Equal("Present", early.Status);

        var half = ShiftService.Evaluate(Mon, Rule(), new[] { Punch(Mon.AddHours(9), Mon.AddHours(12)) }, false, TimeZoneInfo.Utc);
        Assert.Equal("HalfDay", half.Status);

        var ot = ShiftService.Evaluate(Mon, Rule(), new[] { Punch(Mon.AddHours(9), Mon.AddHours(19)) }, false, TimeZoneInfo.Utc);
        Assert.Equal(120, ot.OvertimeMinutes);
        var small = ShiftService.Evaluate(Mon, Rule(), new[] { Punch(Mon.AddHours(9), Mon.AddHours(17).AddMinutes(20)) }, false, TimeZoneInfo.Utc);
        Assert.Equal(0, small.OvertimeMinutes);
    }

    [Fact]
    public void Absent_leave_weekly_off_and_work_on_off()
    {
        Assert.Equal("Absent", ShiftService.Evaluate(Mon, Rule(), Array.Empty<TimeEntry>(), false, TimeZoneInfo.Utc).Status);
        Assert.Equal("OnLeave", ShiftService.Evaluate(Mon, Rule(), Array.Empty<TimeEntry>(), true, TimeZoneInfo.Utc).Status);
        var sun = Mon.AddDays(-1);
        Assert.Equal("WeeklyOff", ShiftService.Evaluate(sun, Rule(), Array.Empty<TimeEntry>(), false, TimeZoneInfo.Utc).Status);
        var worked = ShiftService.Evaluate(sun, Rule(), new[] { Punch(sun.AddHours(10), sun.AddHours(14)) }, false, TimeZoneInfo.Utc);
        Assert.Equal("WorkedOnOff", worked.Status);
        Assert.Equal(180, worked.OvertimeMinutes);
    }

    [Fact]
    public void Night_shift_punch_out_next_morning_counts_for_start_day()
    {
        var d = ShiftService.Evaluate(Mon, Rule("22:00", "06:00", brk: 0), new[] { Punch(Mon.AddHours(22), Mon.AddDays(1).AddHours(6)) }, false, TimeZoneInfo.Utc);
        Assert.Equal("Present", d.Status);
        Assert.Equal(480, d.WorkedMinutes);
        var next = ShiftService.Evaluate(Mon.AddDays(1), Rule("22:00", "06:00", brk: 0), new[] { Punch(Mon.AddHours(22), Mon.AddDays(1).AddHours(6)) }, false, TimeZoneInfo.Utc);
        Assert.Equal("Absent", next.Status);
    }

    [Fact]
    public void Missing_checkout_is_flagged_not_half_day()
    {
        var d = ShiftService.Evaluate(Mon, Rule(), new[] { Punch(Mon.AddHours(9), null) }, false, TimeZoneInfo.Utc);
        Assert.True(d.MissingCheckOut);
        Assert.Equal("Present", d.Status);
        Assert.Null(d.LastOut);
    }

    [Fact]
    public void Shift_timezone_converts_utc_punches()
    {
        Assert.True(ShiftService.TryZone("Asia/Karachi", out _));
        var rule = Rule(); rule.TimeZone = "Asia/Karachi"; // UTC+5
        // 04:00 UTC = 09:00 PKT, 12:00 UTC = 17:00 PKT
        var d = ShiftService.Evaluate(Mon, rule, new[] { Punch(Mon.AddHours(4), Mon.AddHours(12)) }, false, TimeZoneInfo.Utc);
        Assert.Equal("Present", d.Status);
        Assert.Equal("09:00", d.FirstIn);
    }

    [Fact]
    public async Task Sheet_uses_assignment_then_default_and_totals()
    {
        using var db = Db();
        await SeedAsync(db);
        var svc = new ShiftService(db);
        var def = await svc.CreateShiftAsync(Morning(isDefault: true), Tenant, User);
        var night = await svc.CreateShiftAsync(new SaveShiftDto { ShiftName = "Night", StartTime = "22:00", EndTime = "06:00" }, Tenant, User);
        await svc.AssignAsync(new SaveShiftAssignmentDto { EmployeeId = Emp2, ShiftId = night.Id, EffectiveFrom = Mon }, Tenant, User);

        db.TimeEntries.Add(new TimeEntry { TenantId = Tenant, EmployeeId = Emp1, ClockIn = Mon.AddHours(9).AddMinutes(30), ClockOut = Mon.AddHours(17), Date = Mon, Source = "Manual", IsActive = true });
        db.LeaveRequests.Add(new LeaveRequest { TenantId = Tenant, EmployeeId = Emp1, LeaveTypeId = Guid.NewGuid(), StartDate = Mon.AddDays(1), EndDate = Mon.AddDays(1), Status = "Approved", IsActive = true });
        await db.SaveChangesAsync();

        var sheet = await svc.AttendanceSheetAsync(Tenant, Mon.AddDays(-1), Mon.AddDays(1));

        Assert.Equal(6, sheet.Days.Count);
        var ada = sheet.Days.Where(x => x.EmployeeId == Emp1).ToList();
        Assert.Equal(new[] { "WeeklyOff", "Late", "OnLeave" }, ada.Select(x => x.Status).ToArray());
        var bob = sheet.Days.Where(x => x.EmployeeId == Emp2).ToList();
        Assert.Equal(new[] { "Morning", "Night", "Night" }, bob.Select(x => x.ShiftName).ToArray()); // assignment starts Monday
        var sum = sheet.Summary.Single(x => x.EmployeeId == Emp1);
        Assert.Equal(1, sum.PresentDays);
        Assert.Equal(1, sum.LateDays);
        Assert.Equal(1, sum.LeaveDays);
        Assert.Equal(30, sum.LateMinutes);
        _ = def;
    }

    [Fact]
    public async Task Sheet_range_limits()
    {
        using var db = Db();
        var svc = new ShiftService(db);
        await Assert.ThrowsAsync<ValidationException>(() => svc.AttendanceSheetAsync(Tenant, Mon, Mon.AddDays(-1)));
        await Assert.ThrowsAsync<ValidationException>(() => svc.AttendanceSheetAsync(Tenant, Mon, Mon.AddDays(70)));
    }
}
