using ERP.Application.Core;
using ERP.Application.HRM;
using ERP.Domain.Core;
using ERP.Domain.HRM;
using ERP.Infrastructure.Database;
using ERP.Infrastructure.Repositories.HRM;
using ERP.Shared.DTOs.HRM;
using ERP.Shared.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace ERP.Tests.HRM;

/// <summary>Employee loans (Questech HRMS §4): QAAE approval, schedule, payroll recovery.</summary>
public class EmployeeLoanTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Hr = Guid.NewGuid();
    private static readonly Guid Approver = Guid.NewGuid();
    private static readonly Guid EmployeeUser = Guid.NewGuid();
    private static readonly Guid EmployeeId = Guid.NewGuid();

    private sealed record World(ERPDbContext Db, EmployeeLoanService Loans, PayrollCrudService Payroll, ApprovalEngine Engine);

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
        foreach (var u in new[] { Hr, Approver, EmployeeUser })
            db.Users.Add(new User { Id = u, TenantId = Tenant, Username = u.ToString("N"), Email = $"{u:N}@x.test", PrimaryEmail = $"{u:N}@x.test", FirstName = "T", LastName = "U", FullName = "T U", PasswordSalt = "s", EmployeeId = u == EmployeeUser ? EmployeeId : null });
        await db.SaveChangesAsync();
        var engine = new ApprovalEngine(db, new IApprovalCompletionHandler[] { new EmployeeLoanApprovalHandler(db), new PayrollApprovalHandler(db) });
        var payroll = new PayrollCrudService(new PayrollRepository(db), new PayrollLineRepository(db), new EmployeeRepository(db), db, engine);
        return new World(db, new EmployeeLoanService(db, engine), payroll, engine);
    }

    private static Task<EmployeeLoanDto> RequestAsync(World w, decimal principal = 12000, int n = 12, decimal rate = 0) =>
        w.Loans.RequestAsync(new CreateEmployeeLoanDto
        {
            EmployeeId = EmployeeId, LoanType = "Personal", LoanDate = new DateTime(2026, 10, 15), Principal = principal,
            InterestRatePercent = rate, Installments = n, Purpose = "Wedding"
        }, Tenant, Hr);

    [Fact]
    public async Task Request_Builds_A_Schedule_That_Adds_Up_And_Waits_For_Approval()
    {
        var w = await SetupAsync();
        var loan = await RequestAsync(w, 10000, 3, 12); // 12% flat for 3 months = 300 interest
        Assert.Equal("PendingApproval", loan.Status);
        Assert.Equal(10300m, loan.TotalRepayable);
        Assert.Equal(3, loan.Schedule.Count);
        Assert.Equal(loan.TotalRepayable, loan.Schedule.Sum(s => s.Amount));
        Assert.Equal(new DateTime(2026, 11, 1), loan.Schedule[0].DueMonth);
        Assert.Equal(new DateTime(2027, 1, 1), loan.Schedule[2].DueMonth);

        var req = await w.Engine.GetLatestForDocumentAsync(EmployeeLoanService.LoanDocType, loan.Id, Tenant);
        Assert.Equal(10000m, req!.Amount);
        await Assert.ThrowsAsync<ConflictException>(() => RequestAsync(w)); // one pending loan at a time
    }

    [Fact]
    public async Task Approval_Rules_Requester_And_Borrower_Cannot_Approve()
    {
        var w = await SetupAsync();
        var loan = await RequestAsync(w);
        await Assert.ThrowsAsync<ForbiddenException>(() => w.Loans.ApproveAsync(loan.Id, null, Tenant, Hr));
        await Assert.ThrowsAsync<ForbiddenException>(() => w.Loans.ApproveAsync(loan.Id, null, Tenant, EmployeeUser));
        Assert.Equal("Active", (await w.Loans.ApproveAsync(loan.Id, null, Tenant, Approver)).Status);

        var other = await w.Loans.RequestAsync(new CreateEmployeeLoanDto { EmployeeId = EmployeeId, LoanType = "Medical", Principal = 500, Installments = 1 }, Tenant, Hr);
        await Assert.ThrowsAsync<ValidationException>(() => w.Loans.RejectAsync(other.Id, null, Tenant, Approver));
        Assert.Equal("Rejected", (await w.Loans.RejectAsync(other.Id, "Policy limit", Tenant, Approver)).Status);
    }

    [Fact]
    public async Task Payroll_Deducts_Due_Instalments_And_Posting_Settles_Them()
    {
        var w = await SetupAsync();
        var loan = await RequestAsync(w, 3000, 3);
        await w.Loans.ApproveAsync(loan.Id, null, Tenant, Approver);

        var runId = await w.Payroll.CreateAsync(new PayrollDto
        {
            PayPeriodStart = new DateTime(2026, 11, 1), PayPeriodEnd = new DateTime(2026, 11, 30), PayDate = new DateTime(2026, 12, 1), Currency = "PKR"
        }, Tenant, Hr);
        await w.Payroll.ProcessPayrollAsync(runId, Tenant, Hr);
        var run = await w.Payroll.GetByIdAsync(runId, Tenant);
        // 5000 basic, 10% tax 500, loan 1000 → net 3500
        Assert.Equal(3500m, run!.TotalNet);

        // Manual repayment can't touch the instalment the run has reserved.
        await Assert.ThrowsAsync<ValidationException>(() => w.Loans.RepayAsync(loan.Id, new LoanRepaymentDto { Amount = 2500 }, Tenant, Hr));

        await w.Payroll.ProcessPayrollAsync(runId, Tenant, Hr);           // submit for approval
        await w.Payroll.ApproveAsync(runId, null, Tenant, Approver);       // post
        var after = (await w.Loans.GetAsync(loan.Id, Tenant))!;
        Assert.Equal(1000m, after.RecoveredAmount);
        Assert.Equal(1, after.InstallmentsPaid);
        Assert.Equal(runId, after.Schedule[0].PayrollId);

        var closed = await w.Loans.RepayAsync(loan.Id, new LoanRepaymentDto { Amount = 2000, Notes = "Settled early" }, Tenant, Hr);
        Assert.Equal("Closed", closed.Status);
        Assert.Equal(0m, closed.Balance);
    }

    [Fact]
    public async Task Rejected_Payroll_Releases_The_Reserved_Instalment()
    {
        var w = await SetupAsync();
        var loan = await RequestAsync(w, 3000, 3);
        await w.Loans.ApproveAsync(loan.Id, null, Tenant, Approver);
        var runId = await w.Payroll.CreateAsync(new PayrollDto
        {
            PayPeriodStart = new DateTime(2026, 11, 1), PayPeriodEnd = new DateTime(2026, 11, 30), PayDate = new DateTime(2026, 12, 1), Currency = "PKR"
        }, Tenant, Hr);
        await w.Payroll.ProcessPayrollAsync(runId, Tenant, Hr);
        await w.Payroll.ProcessPayrollAsync(runId, Tenant, Hr);
        await w.Payroll.RejectAsync(runId, "Recheck", Tenant, Approver);

        var l = (await w.Loans.GetAsync(loan.Id, Tenant))!;
        Assert.Null(l.Schedule[0].PayrollId);
        Assert.Equal("Due", l.Schedule[0].Status);
        Assert.Equal(0m, l.RecoveredAmount);
    }

    [Fact]
    public async Task Pending_Loans_Are_Not_Deducted_Or_Repayable()
    {
        var w = await SetupAsync();
        var loan = await RequestAsync(w, 3000, 3);
        await Assert.ThrowsAsync<ConflictException>(() => w.Loans.RepayAsync(loan.Id, new LoanRepaymentDto { Amount = 100 }, Tenant, Hr));
        var runId = await w.Payroll.CreateAsync(new PayrollDto
        {
            PayPeriodStart = new DateTime(2026, 11, 1), PayPeriodEnd = new DateTime(2026, 11, 30), PayDate = new DateTime(2026, 12, 1), Currency = "PKR"
        }, Tenant, Hr);
        await w.Payroll.ProcessPayrollAsync(runId, Tenant, Hr);
        Assert.Equal(4500m, (await w.Payroll.GetByIdAsync(runId, Tenant))!.TotalNet);
    }
}
