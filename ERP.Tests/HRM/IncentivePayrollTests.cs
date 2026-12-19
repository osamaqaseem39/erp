using ERP.Application.Core;
using ERP.Application.HRM;
using ERP.Domain.Core;
using ERP.Domain.HRM;
using ERP.Infrastructure.Database;
using ERP.Infrastructure.Repositories.HRM;
using ERP.Shared.DTOs.HRM;
using Microsoft.EntityFrameworkCore;

namespace ERP.Tests.HRM;

/// <summary>Questech HRMS §7: approved incentives are paid through payroll.</summary>
public class IncentivePayrollTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Hr = Guid.NewGuid();
    private static readonly Guid Approver = Guid.NewGuid();
    private static readonly Guid EmployeeId = Guid.NewGuid();

    private sealed record World(ERPDbContext Db, PayrollCrudService Payroll, Guid Approved, Guid Calculated, Guid Future);

    private static async Task<World> SetupAsync()
    {
        var db = new ERPDbContext(new DbContextOptionsBuilder<ERPDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        db.Employees.Add(new Employee
        {
            Id = EmployeeId, TenantId = Tenant, EmployeeCode = "E-1", FirstName = "Ada", LastName = "Lovelace", Status = "Active", IsActive = true,
            EmploymentContract = new EmploymentContract
            {
                Id = Guid.NewGuid(), TenantId = Tenant, EmployeeId = EmployeeId, ContractType = "Permanent", StartDate = new DateTime(2025, 1, 1),
                BaseSalary = 5000m, Currency = "PKR", PayFrequency = "Monthly", Status = "Active", IsActive = true
            }
        });
        foreach (var u in new[] { Hr, Approver })
            db.Users.Add(new User { Id = u, TenantId = Tenant, Username = u.ToString("N"), Email = $"{u:N}@x.test", PrimaryEmail = $"{u:N}@x.test", FirstName = "T", LastName = "U", FullName = "T U", PasswordSalt = "s" });
        var scheme = new IncentiveScheme { Id = Guid.NewGuid(), TenantId = Tenant, Name = "Sales commission", SchemeType = "SalesCommission" };
        db.IncentiveSchemes.Add(scheme);
        IncentiveStatement St(string status, DateTime end, decimal amt) => new()
        {
            Id = Guid.NewGuid(), TenantId = Tenant, EmployeeId = EmployeeId, IncentiveSchemeId = scheme.Id,
            PeriodStart = new DateTime(end.Year, end.Month, 1), PeriodEnd = end, Amount = amt, Status = status
        };
        var approved = St("Approved", new DateTime(2026, 10, 31), 800m);
        var calculated = St("Calculated", new DateTime(2026, 10, 31), 300m);
        var future = St("Approved", new DateTime(2026, 12, 31), 400m);
        db.IncentiveStatements.AddRange(approved, calculated, future);
        await db.SaveChangesAsync();
        var engine = new ApprovalEngine(db, new IApprovalCompletionHandler[] { new PayrollApprovalHandler(db) });
        var payroll = new PayrollCrudService(new PayrollRepository(db), new PayrollLineRepository(db), new EmployeeRepository(db), db, engine);
        return new World(db, payroll, approved.Id, calculated.Id, future.Id);
    }

    private static Task<Guid> NovemberRunAsync(World w) => w.Payroll.CreateAsync(new PayrollDto
    {
        PayPeriodStart = new DateTime(2026, 11, 1), PayPeriodEnd = new DateTime(2026, 11, 30), PayDate = new DateTime(2026, 12, 1), Currency = "PKR"
    }, Tenant, Hr);

    private static IncentiveStatement Get(World w, Guid id)
    {
        w.Db.ChangeTracker.Clear();
        return w.Db.IncentiveStatements.Single(s => s.Id == id);
    }

    [Fact]
    public async Task ApprovedIncentive_IsPaidAsEarning_AndMarkedPaidOnPost()
    {
        var w = await SetupAsync();
        var runId = await NovemberRunAsync(w);
        await w.Payroll.ProcessPayrollAsync(runId, Tenant, Hr);

        var run = (await w.Payroll.GetByIdAsync(runId, Tenant))!;
        Assert.Equal(5800m, run.TotalGross); // 5000 basic + 800 approved incentive; unapproved and future ones excluded
        Assert.Equal(runId, Get(w, w.Approved).PayrollId);
        Assert.Null(Get(w, w.Calculated).PayrollId);
        Assert.Null(Get(w, w.Future).PayrollId);
        var line = w.Db.PayrollLines.Single(l => l.PayrollId == runId);
        Assert.Contains("Incentive: Sales commission (Oct 2026)", line.BreakdownJson);

        await w.Payroll.ProcessPayrollAsync(runId, Tenant, Hr);     // submit
        await w.Payroll.ApproveAsync(runId, null, Tenant, Approver); // post
        var paid = Get(w, w.Approved);
        Assert.Equal("Paid", paid.Status);
        Assert.NotNull(paid.PaidAt);

        // A later run does not pay it again.
        var dec = await w.Payroll.CreateAsync(new PayrollDto
        {
            PayPeriodStart = new DateTime(2026, 12, 1), PayPeriodEnd = new DateTime(2026, 12, 31), PayDate = new DateTime(2027, 1, 1), Currency = "PKR"
        }, Tenant, Hr);
        await w.Payroll.ProcessPayrollAsync(dec, Tenant, Hr);
        Assert.Equal(5400m, (await w.Payroll.GetByIdAsync(dec, Tenant))!.TotalGross); // only December's 400
    }

    [Fact]
    public async Task RejectedOrDeletedRun_ReleasesTheIncentive()
    {
        var w = await SetupAsync();
        var runId = await NovemberRunAsync(w);
        await w.Payroll.ProcessPayrollAsync(runId, Tenant, Hr);
        await w.Payroll.ProcessPayrollAsync(runId, Tenant, Hr);
        await w.Payroll.RejectAsync(runId, "Recheck", Tenant, Approver);
        var st = Get(w, w.Approved);
        Assert.Null(st.PayrollId);
        Assert.Equal("Approved", st.Status);

        var again = await NovemberRunAsync(w);
        await w.Payroll.ProcessPayrollAsync(again, Tenant, Hr);
        Assert.Equal(again, Get(w, w.Approved).PayrollId);
    }
}
