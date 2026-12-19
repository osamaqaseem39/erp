using ERP.Application.Core;
using ERP.Application.HRM;
using ERP.Domain.Core;
using ERP.Domain.HRM;
using ERP.Infrastructure.Database;
using ERP.Infrastructure.Repositories.HRM;
using ERP.Shared.DTOs.Core;
using ERP.Shared.DTOs.HRM;
using ERP.Shared.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace ERP.Tests.HRM;

/// <summary>Payroll finalization routed through QAAE (baseline MoM §5).</summary>
public class PayrollApprovalTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Preparer = Guid.NewGuid();
    private static readonly Guid Finance = Guid.NewGuid();
    private static readonly Guid Ceo = Guid.NewGuid();

    private static async Task<(PayrollCrudService svc, ApprovalEngine engine, Guid payrollId)> SetupAsync()
    {
        var db = new ERPDbContext(new DbContextOptionsBuilder<ERPDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var emp = Guid.NewGuid();
        db.Employees.Add(new Employee
        {
            Id = emp, TenantId = Tenant, EmployeeCode = "E-A", FirstName = "Ada", LastName = "Lovelace", Status = "Active", IsActive = true,
            EmploymentContract = new EmploymentContract
            {
                Id = Guid.NewGuid(), TenantId = Tenant, EmployeeId = emp, ContractType = "Permanent", StartDate = new DateTime(2025, 1, 1),
                BaseSalary = 5000m, Currency = "USD", PayFrequency = "Monthly", Status = "Active", IsActive = true
            }
        });
        foreach (var u in new[] { Preparer, Finance, Ceo })
            db.Users.Add(new User { Id = u, TenantId = Tenant, Username = u.ToString("N"), Email = $"{u:N}@x.test", PrimaryEmail = $"{u:N}@x.test", FirstName = "T", LastName = "U", FullName = "T U", PasswordSalt = "s" });
        await db.SaveChangesAsync();

        var engine = new ApprovalEngine(db, new IApprovalCompletionHandler[] { new PayrollApprovalHandler(db) });
        var svc = new PayrollCrudService(new PayrollRepository(db), new PayrollLineRepository(db), new EmployeeRepository(db), db, engine);
        var id = await svc.CreateAsync(new PayrollDto
        {
            PayPeriodStart = new DateTime(2026, 11, 1), PayPeriodEnd = new DateTime(2026, 11, 30), PayDate = new DateTime(2026, 12, 1), Currency = "USD"
        }, Tenant, Preparer);
        Assert.True(await svc.ProcessPayrollAsync(id, Tenant, Preparer)); // Draft → Processed
        return (svc, engine, id);
    }

    [Fact]
    public async Task Finalizing_Submits_For_Approval_And_Approval_Posts()
    {
        var (svc, engine, id) = await SetupAsync();
        Assert.True(await svc.ProcessPayrollAsync(id, Tenant, Preparer));
        var pending = await svc.GetByIdAsync(id, Tenant);
        Assert.Equal("PendingApproval", pending!.Status);

        var req = await engine.GetLatestForDocumentAsync(PayrollCrudService.PayrollDocType, id, Tenant);
        Assert.Equal("Pending", req!.Status);
        Assert.Equal(pending.TotalNet, req.Amount);
        await Assert.ThrowsAsync<ConflictException>(() => svc.ProcessPayrollAsync(id, Tenant, Preparer));

        await Assert.ThrowsAsync<ForbiddenException>(() => svc.ApproveAsync(id, null, Tenant, Preparer));
        var posted = await svc.ApproveAsync(id, "OK", Tenant, Finance);
        Assert.Equal("Posted", posted.Status);
        Assert.Equal(Finance, posted.ProcessedBy);
    }

    [Fact]
    public async Task Rejection_Returns_Payroll_To_Draft_For_Correction()
    {
        var (svc, _, id) = await SetupAsync();
        await svc.ProcessPayrollAsync(id, Tenant, Preparer);
        var rejected = await svc.RejectAsync(id, "Overtime missing", Tenant, Finance);
        Assert.Equal("Draft", rejected.Status);

        Assert.True(await svc.ProcessPayrollAsync(id, Tenant, Preparer)); // recalculate
        Assert.True(await svc.ProcessPayrollAsync(id, Tenant, Preparer)); // resubmit
        Assert.Equal("PendingApproval", (await svc.GetByIdAsync(id, Tenant))!.Status);
    }

    [Fact]
    public async Task Two_Step_Workflow_Needs_Both_Approvers()
    {
        var (svc, engine, id) = await SetupAsync();
        await engine.SaveWorkflowAsync(null, new SaveApprovalWorkflowDto
        {
            DocumentType = PayrollCrudService.PayrollDocType, Name = "Payroll",
            Steps =
            {
                new ApprovalStepDto { Sequence = 1, Name = "Finance", ApproverType = "User", ApproverUserId = Finance },
                new ApprovalStepDto { Sequence = 2, Name = "CEO", ApproverType = "User", ApproverUserId = Ceo }
            }
        }, Tenant, Ceo);
        await svc.ProcessPayrollAsync(id, Tenant, Preparer);

        Assert.Equal("PendingApproval", (await svc.ApproveAsync(id, null, Tenant, Finance)).Status);
        Assert.Equal("Posted", (await svc.ApproveAsync(id, null, Tenant, Ceo)).Status);
    }
}
