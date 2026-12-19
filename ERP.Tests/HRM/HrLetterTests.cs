using ERP.Application.Core;
using ERP.Application.HRM;
using ERP.Domain.Core;
using ERP.Domain.HRM;
using ERP.Infrastructure.Database;
using ERP.Shared.DTOs.HRM;
using ERP.Shared.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace ERP.Tests.HRM;

/// <summary>HR letters (Questech HRMS §4): templates, placeholders, approval before issue.</summary>
public class HrLetterTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Hr = Guid.NewGuid();
    private static readonly Guid Approver = Guid.NewGuid();
    private static readonly Guid EmployeeUser = Guid.NewGuid();
    private static readonly Guid EmployeeId = Guid.NewGuid();

    private static async Task<(HrLetterService svc, ApprovalEngine engine)> SetupAsync()
    {
        var db = new ERPDbContext(new DbContextOptionsBuilder<ERPDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        db.Companies.Add(new Company { TenantId = Tenant, CompanyName = "Questech Solutions" });
        db.Employees.Add(new Employee
        {
            Id = EmployeeId, TenantId = Tenant, EmployeeCode = "E-7", FirstName = "Ada", LastName = "Lovelace", JobTitle = "Engineer",
            DateHired = new DateTime(2024, 3, 1), Status = "Active", IsActive = true,
            EmploymentContract = new EmploymentContract
            {
                Id = Guid.NewGuid(), TenantId = Tenant, EmployeeId = EmployeeId, ContractType = "Permanent", StartDate = new DateTime(2024, 3, 1),
                BaseSalary = 150000m, Currency = "PKR", PayFrequency = "Monthly", Status = "Active", IsActive = true
            }
        });
        foreach (var u in new[] { Hr, Approver, EmployeeUser })
            db.Users.Add(new User { Id = u, TenantId = Tenant, Username = u.ToString("N"), Email = $"{u:N}@x.test", PrimaryEmail = $"{u:N}@x.test", FirstName = "T", LastName = "U", FullName = "T U", PasswordSalt = "s", EmployeeId = u == EmployeeUser ? EmployeeId : null });
        await db.SaveChangesAsync();
        var engine = new ApprovalEngine(db, new IApprovalCompletionHandler[] { new HrLetterApprovalHandler(db) });
        return (new HrLetterService(db, engine), engine);
    }

    private static Task<LetterTemplateDto> TemplateAsync(HrLetterService svc, bool approval = true, string body =
        "This is to certify that {{EmployeeName}} ({{EmployeeCode}}) has worked at {{CompanyName}} as {{JobTitle}} since {{DateHired}}, drawing {{Currency}} {{BaseSalary}} per month.") =>
        svc.SaveTemplateAsync(null, new SaveLetterTemplateDto
        {
            Name = "Salary certificate" + (approval ? "" : " (self)"), LetterType = "SalaryCertificate",
            Subject = "Salary certificate – {{EmployeeName}}", Body = body, RequiresApproval = approval
        }, Tenant, Hr);

    [Fact]
    public async Task Generated_Letter_Fills_Placeholders_And_Waits_For_Approval()
    {
        var (svc, engine) = await SetupAsync();
        var t = await TemplateAsync(svc);
        var letter = await svc.GenerateAsync(new GenerateHrLetterDto { TemplateId = t.Id, EmployeeId = EmployeeId }, Tenant, Hr);

        Assert.Equal("PendingApproval", letter.Status);
        Assert.Equal("Salary certificate – Ada Lovelace", letter.Subject);
        Assert.Contains("Ada Lovelace (E-7) has worked at Questech Solutions as Engineer since 01 March 2024, drawing PKR 150,000.00", letter.Body);
        Assert.NotNull(await engine.GetLatestForDocumentAsync(HrLetterService.LetterDocType, letter.Id, Tenant));

        await Assert.ThrowsAsync<ForbiddenException>(() => svc.ApproveAsync(letter.Id, null, Tenant, EmployeeUser));
        var issued = await svc.ApproveAsync(letter.Id, null, Tenant, Approver);
        Assert.Equal("Issued", issued.Status);
        Assert.NotNull(issued.IssuedAt);
    }

    [Fact]
    public async Task Missing_Custom_Values_Are_Reported_And_Can_Be_Supplied()
    {
        var (svc, _) = await SetupAsync();
        var t = await TemplateAsync(svc, approval: false, body: "Dear {{FirstName}}, this is a warning about {{Reason}}.");
        var ex = await Assert.ThrowsAsync<ValidationException>(() =>
            svc.GenerateAsync(new GenerateHrLetterDto { TemplateId = t.Id, EmployeeId = EmployeeId }, Tenant, Hr));
        Assert.Contains("Reason", ex.Message);

        var letter = await svc.GenerateAsync(new GenerateHrLetterDto
        {
            TemplateId = t.Id, EmployeeId = EmployeeId, Values = new() { ["Reason"] = "late arrivals" }
        }, Tenant, Hr);
        Assert.Equal("Issued", letter.Status); // template without approval issues at once
        Assert.Equal("Dear Ada, this is a warning about late arrivals.", letter.Body);

        var fromText = await svc.GenerateAsync(new GenerateHrLetterDto
        {
            TemplateId = t.Id, EmployeeId = EmployeeId, ValuesText = "{{Reason}}: missed shifts\r\nignored line"
        }, Tenant, Hr);
        Assert.Equal("Dear Ada, this is a warning about missed shifts.", fromText.Body);
    }

    [Fact]
    public async Task Rejected_Letter_Is_Not_Issued_And_Template_Names_Are_Unique()
    {
        var (svc, _) = await SetupAsync();
        var t = await TemplateAsync(svc);
        await Assert.ThrowsAsync<ConflictException>(() => TemplateAsync(svc));
        var letter = await svc.GenerateAsync(new GenerateHrLetterDto { TemplateId = t.Id, EmployeeId = EmployeeId }, Tenant, Hr);
        var rejected = await svc.RejectAsync(letter.Id, "Wrong salary", Tenant, Approver);
        Assert.Equal("Rejected", rejected.Status);
        Assert.Null(rejected.IssuedAt);
    }
}
