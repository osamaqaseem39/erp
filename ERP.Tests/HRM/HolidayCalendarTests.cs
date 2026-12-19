using ERP.Application.HRM;
using ERP.Domain.Core;
using ERP.Domain.HRM;
using ERP.Infrastructure.Database;
using ERP.Shared.DTOs.HRM;
using ERP.Shared.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace ERP.Tests.HRM;

public class HolidayCalendarTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid OtherTenant = Guid.NewGuid();
    private static readonly Guid User = Guid.NewGuid();
    private static readonly Guid Lahore = Guid.NewGuid();
    private static readonly Guid Karachi = Guid.NewGuid();
    private static readonly Guid EmpLhr = Guid.NewGuid();
    private static readonly Guid EmpKhi = Guid.NewGuid();

    // 2026-06-01 is a Monday.
    private static readonly DateTime Mon = new(2026, 6, 1);

    private static ERPDbContext Db() => new(new DbContextOptionsBuilder<ERPDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private static async Task SeedAsync(ERPDbContext db)
    {
        db.Branches.Add(new Branch { Id = Lahore, TenantId = Tenant, Code = "LHR", Name = "Lahore" });
        db.Branches.Add(new Branch { Id = Karachi, TenantId = Tenant, Code = "KHI", Name = "Karachi" });
        foreach (var (id, code, branch) in new[] { (EmpLhr, "E-1", Lahore), (EmpKhi, "E-2", Karachi) })
            db.Employees.Add(new Employee
            {
                Id = id, TenantId = Tenant, EmployeeCode = code, FirstName = code, LastName = "X", WorkEmail = $"{code}@x.com",
                DateHired = new DateTime(2025, 1, 1), Status = "Active", IsActive = true, WorkLocationId = branch
            });
        await db.SaveChangesAsync();
    }

    private static Task<HolidayCalendarDto> Cal(HolidayService svc, string name, Guid? branch = null, bool isDefault = false) =>
        svc.CreateCalendarAsync(new SaveHolidayCalendarDto { Name = name, BranchId = branch, IsDefault = isDefault }, Tenant, User);

    private static Task<IReadOnlyList<HolidayDto>> Add(HolidayService svc, Guid cal, DateTime date, string name, DateTime? end = null, string? type = null, bool half = false) =>
        svc.CreateHolidayAsync(new SaveHolidayDto { HolidayCalendarId = cal, Date = date, EndDate = end, Name = name, HolidayType = type, IsHalfDay = half }, Tenant, User);

    [Fact]
    public async Task Calendar_rules_default_branch_and_code()
    {
        using var db = Db();
        await SeedAsync(db);
        var svc = new HolidayService(db);
        var a = await Cal(svc, "Pakistan", isDefault: true);
        var b = await svc.CreateCalendarAsync(new SaveHolidayCalendarDto { Name = "Lahore", Code = "lhr", BranchId = Lahore, IsDefault = true }, Tenant, User);
        Assert.Equal("LHR", b.Code);
        Assert.Equal("Lahore", b.BranchName);
        Assert.False((await svc.GetCalendarAsync(a.Id, Tenant))!.IsDefault);

        await Assert.ThrowsAsync<ValidationException>(() => Cal(svc, "Lahore 2", Lahore));
        await Assert.ThrowsAsync<NotFoundException>(() => Cal(svc, "Nowhere", Guid.NewGuid()));
        await Assert.ThrowsAsync<ValidationException>(() => Cal(svc, " "));
        Assert.Empty(await svc.ListCalendarsAsync(OtherTenant));
    }

    [Fact]
    public async Task Multi_day_holiday_creates_one_row_per_day_and_blocks_duplicates()
    {
        using var db = Db();
        await SeedAsync(db);
        var svc = new HolidayService(db);
        var cal = await Cal(svc, "PK", isDefault: true);

        var eid = await Add(svc, cal.Id, new DateTime(2026, 3, 20), "Eid ul Fitr", new DateTime(2026, 3, 22));
        Assert.Equal(3, eid.Count);
        Assert.All(eid, h => Assert.Equal("Public", h.HolidayType));
        await Assert.ThrowsAsync<ValidationException>(() => Add(svc, cal.Id, new DateTime(2026, 3, 21), "Other"));
        await Assert.ThrowsAsync<ValidationException>(() => Add(svc, cal.Id, new DateTime(2026, 4, 1), "Bad", type: "Festival"));
        await Assert.ThrowsAsync<ValidationException>(() => Add(svc, cal.Id, new DateTime(2026, 4, 5), "Back", new DateTime(2026, 4, 1)));
        Assert.Equal(3, (await svc.ListHolidaysAsync(Tenant, cal.Id, 2026)).Count);
    }

    [Fact]
    public async Task Copy_year_keeps_month_day_and_skips_existing_and_feb29()
    {
        using var db = Db();
        await SeedAsync(db);
        var svc = new HolidayService(db);
        var cal = await Cal(svc, "PK", isDefault: true);
        await Add(svc, cal.Id, new DateTime(2024, 8, 14), "Independence Day");
        await Add(svc, cal.Id, new DateTime(2024, 12, 25), "Quaid Day");
        await Add(svc, cal.Id, new DateTime(2024, 2, 29), "Leap");
        await Add(svc, cal.Id, new DateTime(2025, 12, 25), "Quaid Day");

        var r = await svc.CopyYearAsync(cal.Id, new CopyHolidaysDto { FromYear = 2024, ToYear = 2025 }, Tenant, User);

        Assert.Equal(1, r.Copied);
        Assert.Equal(2, r.Skipped);
        var y = await svc.ListHolidaysAsync(Tenant, cal.Id, 2025);
        Assert.Contains(y, h => h.Date == new DateTime(2025, 8, 14) && h.Name == "Independence Day");
        await Assert.ThrowsAsync<ValidationException>(() => svc.CopyYearAsync(cal.Id, new CopyHolidaysDto { FromYear = 2030, ToYear = 2031 }, Tenant, User));
    }

    [Fact]
    public async Task Delete_calendar_hides_its_holidays()
    {
        using var db = Db();
        await SeedAsync(db);
        var svc = new HolidayService(db);
        var cal = await Cal(svc, "PK");
        await Add(svc, cal.Id, Mon, "X");
        await svc.DeleteCalendarAsync(cal.Id, Tenant, User);
        Assert.Empty(await svc.ListHolidaysAsync(Tenant));
        Assert.Empty(await svc.ListCalendarsAsync(Tenant));
    }

    /* ---------- Attendance ---------- */

    private static Shift Rule() => new() { ShiftName = "Day", StartTime = TimeSpan.FromHours(9), EndTime = TimeSpan.FromHours(17), BreakMinutes = 60, GracePeriodMinutes = 10, WeeklyOffDays = "Sun", OvertimeAfterMinutes = 30 };
    private static TimeEntry Punch(DateTime i, DateTime? o) => new() { ClockIn = i, ClockOut = o, Date = i.Date };

    [Fact]
    public void Full_holiday_and_working_on_it()
    {
        var h = new Holiday { Name = "Labour Day" };
        var off = ShiftService.Evaluate(Mon, Rule(), Array.Empty<TimeEntry>(), false, TimeZoneInfo.Utc, h);
        Assert.Equal("Holiday", off.Status);
        Assert.Equal("Labour Day", off.HolidayName);
        Assert.Equal(0, off.ScheduledMinutes);

        var worked = ShiftService.Evaluate(Mon, Rule(), new[] { Punch(Mon.AddHours(10), Mon.AddHours(14)) }, false, TimeZoneInfo.Utc, h);
        Assert.Equal("WorkedOnHoliday", worked.Status);
        Assert.Equal(180, worked.OvertimeMinutes);

        // Holiday beats approved leave: the leave day is not consumed.
        Assert.Equal("Holiday", ShiftService.Evaluate(Mon, Rule(), Array.Empty<TimeEntry>(), true, TimeZoneInfo.Utc, h).Status);
    }

    [Fact]
    public void Half_day_holiday_halves_the_shift()
    {
        var h = new Holiday { Name = "Eve", IsHalfDay = true };
        var d = ShiftService.Evaluate(Mon, Rule(), new[] { Punch(Mon.AddHours(9), Mon.AddHours(13)) }, false, TimeZoneInfo.Utc, h);
        Assert.Equal("Present", d.Status);
        Assert.Equal(240, d.ScheduledMinutes);
        Assert.Equal(0, d.EarlyLeaveMinutes);
        Assert.Equal(240, d.WorkedMinutes);
        Assert.Equal("Absent", ShiftService.Evaluate(Mon, Rule(), Array.Empty<TimeEntry>(), false, TimeZoneInfo.Utc, h).Status);
    }

    [Fact]
    public async Task Sheet_uses_branch_calendar_then_default_and_ignores_optional()
    {
        using var db = Db();
        await SeedAsync(db);
        var hol = new HolidayService(db);
        var shifts = new ShiftService(db);
        await shifts.CreateShiftAsync(new SaveShiftDto { ShiftName = "Day", StartTime = "09:00", EndTime = "17:00", IsDefault = true }, Tenant, User);

        var pk = await Cal(hol, "Pakistan", isDefault: true);
        var lhr = await Cal(hol, "Lahore", Lahore);
        await Add(hol, pk.Id, Mon, "National");                      // Karachi staff (default calendar)
        await Add(hol, lhr.Id, Mon.AddDays(1), "Lahore local");      // Lahore staff only
        await Add(hol, pk.Id, Mon.AddDays(2), "Optional one", type: "Optional");

        var sheet = await shifts.AttendanceSheetAsync(Tenant, Mon, Mon.AddDays(2));

        string S(Guid e, int i) => sheet.Days.Single(x => x.EmployeeId == e && x.Date == Mon.AddDays(i)).Status;
        Assert.Equal("Absent", S(EmpLhr, 0));   // Lahore calendar does not have the national day
        Assert.Equal("Holiday", S(EmpLhr, 1));
        Assert.Equal("Holiday", S(EmpKhi, 0));
        Assert.Equal("Absent", S(EmpKhi, 1));
        Assert.Equal("Absent", S(EmpKhi, 2));   // optional holiday is not a day off
        Assert.Equal(1, sheet.Summary.Single(x => x.EmployeeId == EmpKhi).HolidayDays);
    }
}
