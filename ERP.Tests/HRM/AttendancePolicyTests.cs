using ERP.Application.HRM;
using ERP.Domain.Core;
using ERP.Domain.HRM;
using ERP.Infrastructure.Database;
using ERP.Shared.DTOs.HRM;
using ERP.Shared.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace ERP.Tests.HRM;

public class AttendancePolicyTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid User = Guid.NewGuid();
    private static readonly Guid Lahore = Guid.NewGuid();
    private static readonly Guid Sales = Guid.NewGuid();
    private static readonly Guid EmpA = Guid.NewGuid(); // Lahore, Sales, Manager, Permanent
    private static readonly Guid EmpB = Guid.NewGuid(); // Lahore, Sales, Executive, Contract
    private static readonly Guid EmpC = Guid.NewGuid(); // no branch, no dept
    // 2026-06-01 is a Monday.
    private static readonly DateTime Mon = new(2026, 6, 1);

    private static ERPDbContext Db() => new(new DbContextOptionsBuilder<ERPDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private static async Task SeedAsync(ERPDbContext db)
    {
        db.Branches.Add(new Branch { Id = Lahore, TenantId = Tenant, Code = "LHR", Name = "Lahore" });
        db.Departments.Add(new Department { Id = Sales, TenantId = Tenant, Name = "Sales" });
        foreach (var (id, code, branch, dept, title, type) in new (Guid, string, Guid?, Guid?, string?, string?)[]
                 {
                     (EmpA, "E-1", Lahore, Sales, "Manager", "Permanent"),
                     (EmpB, "E-2", Lahore, Sales, "Executive", "Contract"),
                     (EmpC, "E-3", null, null, null, null)
                 })
            db.Employees.Add(new Employee
            {
                Id = id, TenantId = Tenant, EmployeeCode = code, FirstName = code, LastName = "X", WorkEmail = $"{code}@x.com",
                DateHired = new DateTime(2025, 1, 1), Status = "Active", IsActive = true,
                WorkLocationId = branch, DepartmentId = dept, JobTitle = title, EmploymentType = type
            });
        await db.SaveChangesAsync();
    }

    private static SaveAttendancePolicyDto P(string name, bool isDefault = false, Guid? branch = null, Guid? dept = null,
        string? designation = null, string? type = null) =>
        new() { Name = name, IsDefault = isDefault, BranchId = branch, DepartmentId = dept, Designation = designation, EmploymentType = type };

    [Fact]
    public async Task Most_specific_policy_wins_then_default()
    {
        using var db = Db();
        await SeedAsync(db);
        var svc = new AttendancePolicyService(db);
        Assert.Null(await svc.ForEmployeeAsync(EmpC, Tenant));

        await svc.CreateAsync(P("General", isDefault: true), Tenant, User);
        await svc.CreateAsync(P("Lahore", branch: Lahore), Tenant, User);
        await svc.CreateAsync(P("Sales", dept: Sales), Tenant, User);
        await svc.CreateAsync(P("Managers", designation: "manager"), Tenant, User);

        Assert.Equal("Managers", (await svc.ForEmployeeAsync(EmpA, Tenant))!.Name);
        Assert.Equal("Sales", (await svc.ForEmployeeAsync(EmpB, Tenant))!.Name);
        Assert.Equal("General", (await svc.ForEmployeeAsync(EmpC, Tenant))!.Name);

        await svc.CreateAsync(P("Sales contract", dept: Sales, type: "Contract"), Tenant, User);
        Assert.Equal("Sales contract", (await svc.ForEmployeeAsync(EmpB, Tenant))!.Name);
    }

    [Fact]
    public async Task Validation_rules()
    {
        using var db = Db();
        await SeedAsync(db);
        var svc = new AttendancePolicyService(db);
        await Assert.ThrowsAsync<ValidationException>(() => svc.CreateAsync(P(" ", isDefault: true), Tenant, User));
        await Assert.ThrowsAsync<ValidationException>(() => svc.CreateAsync(P("Nobody"), Tenant, User));
        await Assert.ThrowsAsync<ValidationException>(() => svc.CreateAsync(P("Default+scope", isDefault: true, branch: Lahore), Tenant, User));
        await Assert.ThrowsAsync<NotFoundException>(() => svc.CreateAsync(P("Ghost", branch: Guid.NewGuid()), Tenant, User));
        await Assert.ThrowsAsync<ValidationException>(() => svc.CreateAsync(
            new SaveAttendancePolicyDto { Name = "Bad", IsDefault = true, AbsentDeductionDays = 9 }, Tenant, User));

        await svc.CreateAsync(P("Lahore", branch: Lahore), Tenant, User);
        await Assert.ThrowsAsync<ValidationException>(() => svc.CreateAsync(P("Lahore 2", branch: Lahore), Tenant, User));

        var a = await svc.CreateAsync(P("A", isDefault: true), Tenant, User);
        var b = await svc.CreateAsync(P("B", isDefault: true), Tenant, User);
        Assert.False((await svc.GetAsync(a.Id, Tenant))!.IsDefault);
        Assert.Equal("Everyone else (default)", b.AppliesTo);
    }

    private static Shift NineToSix() => new()
    {
        ShiftName = "Day", StartTime = new TimeSpan(9, 0, 0), EndTime = new TimeSpan(18, 0, 0),
        BreakMinutes = 60, GracePeriodMinutes = 15, OvertimeAfterMinutes = 30, WeeklyOffDays = "Sun"
    };

    private static TimeEntry Punch(DateTime inAt, DateTime? outAt) =>
        new() { EmployeeId = EmpA, ClockIn = inAt, ClockOut = outAt, Source = "Manual", IsActive = true };

    [Fact]
    public void Policy_grace_half_day_and_overtime_rules()
    {
        var shift = NineToSix();
        var entries = new[] { Punch(Mon.AddHours(9).AddMinutes(20), Mon.AddHours(20)) };

        // Shift grace 15: 20 min late is Late.
        var plain = ShiftService.Evaluate(Mon, shift, entries, false, TimeZoneInfo.Utc);
        Assert.Equal("Late", plain.Status);
        Assert.True(plain.OvertimeMinutes > 0);

        // Policy grace 30: on time; overtime switched off.
        var lenient = new AttendancePolicy { Name = "L", LateGraceMinutes = 30, OvertimeAllowed = false };
        var d = ShiftService.Evaluate(Mon, shift, entries, false, TimeZoneInfo.Utc, policy: lenient);
        Assert.Equal("Present", d.Status);
        Assert.Equal(0, d.OvertimeMinutes);

        // Late more than 10 min => half day.
        var strict = new AttendancePolicy { Name = "S", HalfDayIfLateByMinutes = 10, OvertimeAllowed = true };
        Assert.Equal("HalfDay", ShiftService.Evaluate(Mon, shift, entries, false, TimeZoneInfo.Utc, policy: strict).Status);

        // No check-out at all => absent when the policy says so.
        var open = new[] { Punch(Mon.AddHours(9), null) };
        Assert.Equal("Present", ShiftService.Evaluate(Mon, shift, open, false, TimeZoneInfo.Utc).Status);
        var missing = new AttendancePolicy { Name = "M", MissingCheckOutAsAbsent = true, OvertimeAllowed = true };
        Assert.Equal("Absent", ShiftService.Evaluate(Mon, shift, open, false, TimeZoneInfo.Utc, policy: missing).Status);
    }

    [Fact]
    public void Deductions_count_whole_late_blocks()
    {
        var s = new ShiftAttendanceSummaryDto { AbsentDays = 2, HalfDays = 1, LateDays = 5, EarlyLeaveDays = 2, LateMinutes = 50, EarlyLeaveMinutes = 10 };
        AttendancePolicyService.ApplyDeductions(s, new AttendancePolicy
        {
            Name = "Std", AbsentDeductionDays = 1, HalfDayDeductionDays = 0.5m,
            LatesPerDeduction = 3, LateDeductionDays = 1, EarlyLeavesPerDeduction = 2, EarlyDeductionDays = 0.5m, DeductLateMinutes = true
        });
        Assert.Equal("Std", s.PolicyName);
        Assert.Equal(2m + 0.5m + 1m + 0.5m, s.DeductionDays);
        Assert.Equal(60, s.DeductionMinutes);

        var none = new ShiftAttendanceSummaryDto { AbsentDays = 2 };
        AttendancePolicyService.ApplyDeductions(none, null);
        Assert.Equal(0m, none.DeductionDays);
        Assert.Null(none.PolicyName);
    }

    [Fact]
    public async Task Attendance_sheet_applies_the_employee_policy()
    {
        using var db = Db();
        await SeedAsync(db);
        var shift = NineToSix();
        shift.TenantId = Tenant; shift.IsDefault = true; shift.IsActive = true;
        db.Shifts.Add(shift);
        // EmpA: late 20 min Mon-Wed, absent Thu, present Fri.
        for (var i = 0; i < 3; i++)
            db.TimeEntries.Add(new TimeEntry { TenantId = Tenant, EmployeeId = EmpA, ClockIn = Mon.AddDays(i).AddHours(9).AddMinutes(20), ClockOut = Mon.AddDays(i).AddHours(18), Source = "Manual", IsActive = true });
        db.TimeEntries.Add(new TimeEntry { TenantId = Tenant, EmployeeId = EmpA, ClockIn = Mon.AddDays(4).AddHours(9), ClockOut = Mon.AddDays(4).AddHours(18), Source = "Manual", IsActive = true });
        await db.SaveChangesAsync();

        await new AttendancePolicyService(db).CreateAsync(new SaveAttendancePolicyDto
        {
            Name = "Lahore staff", BranchId = Lahore, LatesPerDeduction = 3, LateDeductionDays = 1, AbsentDeductionDays = 1, HalfDayDeductionDays = 0.5m
        }, Tenant, User);

        var sheet = await new ShiftService(db).AttendanceSheetAsync(Tenant, Mon, Mon.AddDays(4), EmpA);
        var sum = Assert.Single(sheet.Summary);
        Assert.Equal("Lahore staff", sum.PolicyName);
        Assert.Equal(3, sum.LateDays);
        Assert.Equal(1, sum.AbsentDays);
        Assert.Equal(2m, sum.DeductionDays);
    }
}
