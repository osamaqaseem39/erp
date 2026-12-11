using ERP.Application.Finance;
using ERP.Application.Procurement;
using ERP.Application.Projects;
using ERP.Domain.Projects;
using ERP.Infrastructure.Database;
using ERP.Infrastructure.Repositories.Finance;
using ERP.Infrastructure.Repositories.Procurement;
using ERP.Infrastructure.Repositories.Projects;
using ERP.Shared.DTOs.Finance;
using ERP.Shared.DTOs.Procurement;
using ERP.Shared.DTOs.Projects;
using Microsoft.EntityFrameworkCore;

namespace ERP.Tests.Workflow;

/// <summary>
/// ERP-FIX-5 / ERP-FIX-6: status free-set guards and same-actor approval blocks.
/// </summary>
public class Fix5Fix6WorkflowTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Creator = Guid.NewGuid();
    private static readonly Guid Approver = Guid.NewGuid();

    private static ERPDbContext Db() => new(
        new DbContextOptionsBuilder<ERPDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);

    // ────────────────────────────────────────────────────────────────
    // PurchaseRequisition — FIX-5 + FIX-6
    // ────────────────────────────────────────────────────────────────

    private static PurchaseRequisitionService PRService(ERPDbContext db) =>
        new(new PurchaseRequisitionRepository(db), new PurchaseRequisitionDetailRepository(db));

    [Fact]
    public async Task PurchaseRequisition_Create_ForcesDraft_IgnoresClientStatus()
    {
        await using var db = Db();
        var svc = PRService(db);

        var id = await svc.CreateAsync(new CreatePurchaseRequisitionDto
        {
            Status = "Approved",  // should be ignored
            Details = []
        }, Tenant, Creator);

        Assert.Equal("Draft", (await svc.GetByIdAsync(id, Tenant))!.Status);
    }

    [Fact]
    public async Task PurchaseRequisition_Update_DoesNotFreeSetStatus()
    {
        await using var db = Db();
        var svc = PRService(db);

        var id = await svc.CreateAsync(new CreatePurchaseRequisitionDto { Details = [] }, Tenant, Creator);

        // Attempt to push Status via Update — should be silently ignored
        var ok = await svc.UpdateAsync(new UpdatePurchaseRequisitionDto
        {
            Id = id,
            Status = "Approved",
            Details = []
        }, Tenant, Creator);

        Assert.True(ok); // update itself succeeds
        Assert.Equal("Draft", (await svc.GetByIdAsync(id, Tenant))!.Status); // but status unchanged
    }

    [Fact]
    public async Task PurchaseRequisition_Approve_SameActor_Rejected_FIX6()
    {
        await using var db = Db();
        var svc = PRService(db);

        var id = await svc.CreateAsync(new CreatePurchaseRequisitionDto { Details = [] }, Tenant, Creator);

        // FIX-6: creator must not be able to approve their own PR
        await Assert.ThrowsAsync<ERP.Shared.Exceptions.ForbiddenException>(() => svc.ApproveAsync(id, Tenant, Creator)); // creator can't approve
        Assert.Equal("Draft", (await svc.GetByIdAsync(id, Tenant))!.Status);
    }

    [Fact]
    public async Task PurchaseRequisition_Approve_DifferentActor_Succeeds()
    {
        await using var db = Db();
        var svc = PRService(db);

        var id = await svc.CreateAsync(new CreatePurchaseRequisitionDto { Details = [] }, Tenant, Creator);

        Assert.True(await svc.ApproveAsync(id, Tenant, Approver));
        Assert.Equal("Approved", (await svc.GetByIdAsync(id, Tenant))!.Status);
    }

    [Fact]
    public async Task PurchaseRequisition_Reject_AfterApprove_IllegalTransition()
    {
        await using var db = Db();
        var svc = PRService(db);

        var id = await svc.CreateAsync(new CreatePurchaseRequisitionDto { Details = [] }, Tenant, Creator);
        Assert.True(await svc.ApproveAsync(id, Tenant, Approver));

        // Approved is terminal — reject must fail
        Assert.False(await svc.RejectAsync(id, Tenant, Approver));
        Assert.Equal("Approved", (await svc.GetByIdAsync(id, Tenant))!.Status);
    }

    [Fact]
    public async Task PurchaseRequisition_Reject_FromDraft_Succeeds()
    {
        await using var db = Db();
        var svc = PRService(db);

        var id = await svc.CreateAsync(new CreatePurchaseRequisitionDto { Details = [] }, Tenant, Creator);

        Assert.True(await svc.RejectAsync(id, Tenant, Approver));
        Assert.Equal("Rejected", (await svc.GetByIdAsync(id, Tenant))!.Status);
    }

    [Fact]
    public async Task PurchaseRequisition_Update_AfterApprove_Rejected()
    {
        await using var db = Db();
        var svc = PRService(db);

        var id = await svc.CreateAsync(new CreatePurchaseRequisitionDto { Details = [] }, Tenant, Creator);
        Assert.True(await svc.ApproveAsync(id, Tenant, Approver));

        // Approved is immutable
        var ok = await svc.UpdateAsync(new UpdatePurchaseRequisitionDto { Id = id, Details = [] }, Tenant, Approver);
        Assert.False(ok);
    }

    // ────────────────────────────────────────────────────────────────
    // InvoiceService (AR) — FIX-5: Update must NOT free-set Status
    // ────────────────────────────────────────────────────────────────

    private static InvoiceService InvService(ERPDbContext db) =>
        new(new ApplicationInvoiceRepositoryAdapter(db));

    [Fact]
    public async Task InvoiceService_Update_DoesNotFreeSetStatus()
    {
        await using var db = Db();
        var svc = InvService(db);

        var id = await svc.AddInvoiceAsync(new InvoiceCreateDto
        {
            InvoiceNumber = "AR-FIX5-001",
            InvoiceDate   = DateTime.UtcNow.Date,
            DueDate       = DateTime.UtcNow.Date.AddDays(30),
            TotalAmount   = 100
        }, Tenant, Creator);

        // Invoice starts Draft
        Assert.Equal("Draft", (await svc.GetInvoiceByIdAsync(id, Tenant))!.Status);

        // Attempt to push status via Update
        await svc.UpdateInvoiceAsync(new InvoiceUpdateDto
        {
            Id           = id,
            InvoiceNumber = "AR-FIX5-001",
            Status       = "Posted",   // must be ignored
            TotalAmount  = 100
        }, Tenant, Creator);

        Assert.Equal("Draft", (await svc.GetInvoiceByIdAsync(id, Tenant))!.Status);
    }

    // ────────────────────────────────────────────────────────────────
    // ExpenseClaim — FIX-5 transitions + FIX-6 same-actor approve
    // ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ExpenseClaim_Approve_SameActor_Rejected_FIX6()
    {
        await using var db = Db();
        var svc = new ExpenseClaimService(db);

        var created = await svc.CreateAsync(new CreateExpenseClaimDto
        {
            ClaimDate = DateTime.UtcNow.Date,
            Lines = [new CreateExpenseClaimLineDto { Amount = 40, ExpenseDate = DateTime.UtcNow.Date }]
        }, Tenant, Creator);

        await svc.SubmitAsync(created.Id, Tenant, Creator);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            svc.ApproveAsync(created.Id, Tenant, Creator));
        Assert.Equal("Submitted", (await svc.GetAsync(created.Id, Tenant))!.Status);
    }

    [Fact]
    public async Task ExpenseClaim_Approve_DifferentActor_Succeeds()
    {
        await using var db = Db();
        var svc = new ExpenseClaimService(db);

        var created = await svc.CreateAsync(new CreateExpenseClaimDto
        {
            ClaimDate = DateTime.UtcNow.Date,
            Lines = [new CreateExpenseClaimLineDto { Amount = 40, ExpenseDate = DateTime.UtcNow.Date }]
        }, Tenant, Creator);

        await svc.SubmitAsync(created.Id, Tenant, Creator);
        var approved = await svc.ApproveAsync(created.Id, Tenant, Approver);
        Assert.Equal("Approved", approved.Status);
    }

    [Fact]
    public async Task ExpenseClaim_IllegalTransition_DraftToPaid_Rejected()
    {
        await using var db = Db();
        var svc = new ExpenseClaimService(db);

        var created = await svc.CreateAsync(new CreateExpenseClaimDto
        {
            ClaimDate = DateTime.UtcNow.Date,
            Lines = [new CreateExpenseClaimLineDto { Amount = 10, ExpenseDate = DateTime.UtcNow.Date }]
        }, Tenant, Creator);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            svc.MarkPaidAsync(created.Id, Tenant, Approver));
        Assert.Equal("Draft", (await svc.GetAsync(created.Id, Tenant))!.Status);
    }

    // ────────────────────────────────────────────────────────────────
    // ProjectTimesheet — FIX-5 + FIX-6
    // ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ProjectTimesheet_Approve_SameActor_Rejected_FIX6()
    {
        await using var db = Db();
        var projectId = Guid.NewGuid();
        db.Projects.Add(new Project
        {
            Id = projectId,
            TenantId = Tenant,
            ProjectCode = "TS-1",
            ProjectName = "Timesheet FIX6",
            Status = "InProgress",
            IsActive = true,
            CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();

        var projects = new ProjectRepository(db);
        var svc = new ProjectTimesheetService(db, projects, new ProjectCostService(db, projects));

        var created = await svc.CreateAsync(new CreateProjectTimesheetDto
        {
            ProjectId = projectId,
            EmployeeId = Guid.NewGuid(),
            PeriodStart = DateTime.UtcNow.Date.AddDays(-7),
            PeriodEnd = DateTime.UtcNow.Date,
            Lines = [new CreateProjectTimesheetLineDto { Hours = 2, WorkDate = DateTime.UtcNow.Date }]
        }, Tenant, Creator);

        await svc.SubmitAsync(created.Id, Tenant, Creator);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            svc.ApproveAsync(created.Id, Tenant, Creator));
        Assert.Equal("Submitted", (await svc.GetAsync(created.Id, Tenant))!.Status);
    }

    [Fact]
    public async Task ProjectTimesheet_Approve_DifferentActor_Succeeds()
    {
        await using var db = Db();
        var projectId = Guid.NewGuid();
        db.Projects.Add(new Project
        {
            Id = projectId,
            TenantId = Tenant,
            ProjectCode = "TS-2",
            ProjectName = "Timesheet OK",
            Status = "InProgress",
            IsActive = true,
            CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();

        var projects = new ProjectRepository(db);
        var svc = new ProjectTimesheetService(db, projects, new ProjectCostService(db, projects));

        var created = await svc.CreateAsync(new CreateProjectTimesheetDto
        {
            ProjectId = projectId,
            EmployeeId = Guid.NewGuid(),
            PeriodStart = DateTime.UtcNow.Date.AddDays(-7),
            PeriodEnd = DateTime.UtcNow.Date,
            Lines = [new CreateProjectTimesheetLineDto { Hours = 2, WorkDate = DateTime.UtcNow.Date }]
        }, Tenant, Creator);

        await svc.SubmitAsync(created.Id, Tenant, Creator);
        var approved = await svc.ApproveAsync(created.Id, Tenant, Approver);
        Assert.Equal("Approved", approved.Status);
    }

    [Fact]
    public async Task LandedCost_Delete_Posted_Rejected()
    {
        await using var db = Db();
        var repo = new LandedCostVoucherRepository(db);
        var svc = new LandedCostVoucherService(repo, db);
        var itemId = Guid.NewGuid();
        db.Items.Add(new ERP.Domain.SCM.Item
        {
            Id = itemId,
            TenantId = Tenant,
            ItemCode = "LC-1",
            ItemName = "Item",
            CostPrice = 10m,
            IsActive = true,
            CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();

        var id = await svc.CreateAsync(new CreateLandedCostVoucherDto
        {
            VendorId = Guid.NewGuid(),
            Lines = [new CreateLandedCostVoucherLineDto { ItemId = itemId, AllocatedAmount = 5 }]
        }, Tenant, Creator);
        Assert.True(await svc.PostAsync(id, Tenant, Approver));
        Assert.False(await svc.DeleteAsync(id, Tenant));
        Assert.NotNull(await svc.GetByIdAsync(id, Tenant));
    }
}
