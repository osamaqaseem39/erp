using ERP.Application.Core;
using ERP.Domain.Core;
using ERP.Domain.HRM;
using ERP.Infrastructure.Database;
using ERP.Shared.DTOs.Core;
using ERP.Shared.DTOs.HRM;
using ERP.Shared.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace ERP.Application.HRM;

public interface IEmployeeLoanService
{
    Task<IReadOnlyList<EmployeeLoanDto>> ListAsync(Guid tenantId, Guid? employeeId = null, string? status = null);
    Task<EmployeeLoanDto?> GetAsync(Guid id, Guid tenantId);
    Task<EmployeeLoanDto> RequestAsync(CreateEmployeeLoanDto dto, Guid tenantId, Guid userId);
    Task<EmployeeLoanDto> ApproveAsync(Guid id, string? comments, Guid tenantId, Guid userId);
    Task<EmployeeLoanDto> RejectAsync(Guid id, string? comments, Guid tenantId, Guid userId);
    Task<EmployeeLoanDto> RepayAsync(Guid id, LoanRepaymentDto dto, Guid tenantId, Guid userId);
}

/// <summary>
/// Employee loans (Questech HRMS §4): requested with a flat-interest instalment schedule, authorized through the
/// central approval engine (QAAE, "hrm.loan"), then recovered through payroll deductions or manual repayments.
/// </summary>
public class EmployeeLoanService : IEmployeeLoanService
{
    public const string LoanDocType = "hrm.loan";
    public const string PendingApproval = "PendingApproval";
    public static readonly string[] LoanTypes = ["Personal", "Housing", "Vehicle", "Medical", "Education", "Emergency", "Other"];

    private readonly ERPDbContext _db;
    private readonly IApprovalEngine _approvals;

    public EmployeeLoanService(ERPDbContext db, IApprovalEngine approvals)
    {
        _db = db;
        _approvals = approvals;
    }

    public async Task<IReadOnlyList<EmployeeLoanDto>> ListAsync(Guid tenantId, Guid? employeeId = null, string? status = null)
    {
        if (tenantId == Guid.Empty) return Array.Empty<EmployeeLoanDto>();
        var q = _db.EmployeeLoans.AsNoTracking().Include(l => l.Employee).Include(l => l.Schedule)
            .Where(l => l.TenantId == tenantId && l.IsActive);
        if (employeeId is Guid e && e != Guid.Empty) q = q.Where(l => l.EmployeeId == e);
        if (!string.IsNullOrWhiteSpace(status)) q = q.Where(l => l.Status == status);
        return (await q.OrderByDescending(l => l.LoanDate).ThenByDescending(l => l.CreatedAt).ToListAsync()).Select(Map).ToList();
    }

    public async Task<EmployeeLoanDto?> GetAsync(Guid id, Guid tenantId)
    {
        if (tenantId == Guid.Empty) return null;
        var l = await _db.EmployeeLoans.AsNoTracking().Include(x => x.Employee).Include(x => x.Schedule)
            .FirstOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId);
        return l == null ? null : Map(l);
    }

    public async Task<EmployeeLoanDto> RequestAsync(CreateEmployeeLoanDto dto, Guid tenantId, Guid userId)
    {
        if (tenantId == Guid.Empty) throw new ValidationException("Tenant is required.");
        if (dto.EmployeeId == Guid.Empty) throw ValidationException.ForField("employeeId", "Employee is required.");
        if (dto.Principal <= 0) throw ValidationException.ForField("principal", "Loan amount must be positive.");
        if (dto.Installments is < 1 or > 120) throw ValidationException.ForField("installments", "Instalments must be between 1 and 120.");
        if (dto.InterestRatePercent is < 0 or > 100) throw ValidationException.ForField("interestRatePercent", "Interest rate must be between 0 and 100.");
        var type = LoanTypes.FirstOrDefault(t => t.Equals(dto.LoanType?.Trim(), StringComparison.OrdinalIgnoreCase))
                   ?? throw ValidationException.ForField("loanType", $"Loan type must be one of: {string.Join(", ", LoanTypes)}.");

        var emp = await _db.Employees.AsNoTracking()
            .FirstOrDefaultAsync(e => e.Id == dto.EmployeeId && e.TenantId == tenantId && !e.IsDeleted)
            ?? throw new NotFoundException("Employee not found.");
        if (await _db.EmployeeLoans.AnyAsync(l => l.TenantId == tenantId && l.EmployeeId == dto.EmployeeId && l.Status == PendingApproval))
            throw new ConflictException("This employee already has a loan waiting for approval.");

        var loanDate = dto.LoanDate == default ? DateTime.UtcNow.Date : dto.LoanDate.Date;
        var first = MonthStart(dto.FirstDeductionMonth ?? loanDate.AddMonths(1));
        if (first < MonthStart(loanDate)) throw ValidationException.ForField("firstDeductionMonth", "The first deduction can't be before the loan month.");

        var total = Math.Round(dto.Principal * (1 + dto.InterestRatePercent / 100m * dto.Installments / 12m), 2);
        var each = Math.Round(total / dto.Installments, 2);
        var loan = new EmployeeLoan
        {
            TenantId = tenantId,
            EmployeeId = emp.Id,
            LoanNumber = $"LN-{DateTime.UtcNow:yyyyMM}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}",
            LoanType = type,
            LoanDate = loanDate,
            Principal = Math.Round(dto.Principal, 2),
            InterestRatePercent = dto.InterestRatePercent,
            Installments = dto.Installments,
            TotalRepayable = total,
            InstallmentAmount = each,
            FirstDeductionMonth = first,
            Status = PendingApproval,
            Purpose = dto.Purpose?.Trim(),
            Notes = dto.Notes?.Trim(),
            CreatedBy = userId.ToString()
        };
        for (var i = 0; i < dto.Installments; i++)
        {
            loan.Schedule.Add(new EmployeeLoanInstallment
            {
                TenantId = tenantId,
                LoanId = loan.Id,
                Sequence = i + 1,
                DueMonth = first.AddMonths(i),
                // The last instalment absorbs rounding so the schedule adds up to the total exactly.
                Amount = i == dto.Installments - 1 ? total - each * (dto.Installments - 1) : each,
                CreatedBy = userId.ToString()
            });
        }
        _db.EmployeeLoans.Add(loan);

        await _approvals.StageAsync(new SubmitApprovalDto
        {
            DocumentType = LoanDocType,
            DocumentId = loan.Id,
            CompanyId = emp.CompanyId == Guid.Empty ? null : emp.CompanyId,
            Title = $"Loan: {emp.FirstName} {emp.LastName} – {type} {loan.Principal:0.##}".Trim(),
            Summary = $"{loan.Installments} monthly instalment(s) of {each:0.##} from {first:MMM yyyy}; total repayable {total:0.##} at {loan.InterestRatePercent:0.##}% flat. {loan.Purpose}".Trim(),
            Amount = loan.Principal
        }, tenantId, userId);
        await _db.SaveChangesAsync();
        return (await GetAsync(loan.Id, tenantId))!;
    }

    public Task<EmployeeLoanDto> ApproveAsync(Guid id, string? comments, Guid tenantId, Guid userId) =>
        DecideAsync(id, "Approve", comments, tenantId, userId);

    public Task<EmployeeLoanDto> RejectAsync(Guid id, string? comments, Guid tenantId, Guid userId) =>
        DecideAsync(id, "Reject", comments, tenantId, userId);

    private async Task<EmployeeLoanDto> DecideAsync(Guid id, string decision, string? comments, Guid tenantId, Guid userId)
    {
        if (tenantId == Guid.Empty) throw new ValidationException("Tenant is required.");
        if (!await _db.EmployeeLoans.AnyAsync(l => l.Id == id && l.TenantId == tenantId))
            throw new NotFoundException("Loan not found.");
        await _approvals.DecideByDocumentAsync(LoanDocType, id, new ApprovalDecisionDto { Decision = decision, Comments = comments }, tenantId, userId);
        return (await GetAsync(id, tenantId))!;
    }

    public async Task<EmployeeLoanDto> RepayAsync(Guid id, LoanRepaymentDto dto, Guid tenantId, Guid userId)
    {
        if (tenantId == Guid.Empty) throw new ValidationException("Tenant is required.");
        if (dto.Amount <= 0) throw ValidationException.ForField("amount", "Repayment must be positive.");
        var loan = await _db.EmployeeLoans.Include(l => l.Schedule).FirstOrDefaultAsync(l => l.Id == id && l.TenantId == tenantId)
                   ?? throw new NotFoundException("Loan not found.");
        if (loan.Status != "Active") throw new ConflictException($"Only active loans can be repaid (this one is {loan.Status}).");
        var open = loan.Schedule.Where(s => s.Status == "Due" && s.PayrollId == null).OrderBy(s => s.Sequence).ToList();
        var outstanding = open.Sum(s => s.Amount - s.PaidAmount);
        if (dto.Amount > outstanding + 0.01m)
            throw ValidationException.ForField("amount", $"Repayment exceeds the balance not already reserved by a payroll run ({outstanding:0.##}).");

        var left = dto.Amount;
        foreach (var s in open)
        {
            if (left <= 0) break;
            var pay = Math.Min(left, s.Amount - s.PaidAmount);
            s.PaidAmount += pay;
            left -= pay;
            if (s.PaidAmount >= s.Amount) { s.Status = "Paid"; s.PaidAt = DateTime.UtcNow; }
            s.UpdatedAt = DateTime.UtcNow;
            s.UpdatedBy = userId.ToString();
        }
        loan.RecoveredAmount = Math.Round(loan.RecoveredAmount + dto.Amount, 2);
        if (!string.IsNullOrWhiteSpace(dto.Notes))
            loan.Notes = string.IsNullOrWhiteSpace(loan.Notes) ? dto.Notes.Trim() : $"{loan.Notes}\n{dto.Notes.Trim()}";
        CloseIfRepaid(loan);
        loan.UpdatedAt = DateTime.UtcNow;
        loan.UpdatedBy = userId.ToString();
        await _db.SaveChangesAsync();
        return (await GetAsync(id, tenantId))!;
    }

    internal static void CloseIfRepaid(EmployeeLoan loan)
    {
        if (loan.Schedule.All(s => s.Status == "Paid")) loan.Status = "Closed";
    }

    private static DateTime MonthStart(DateTime d) => new(d.Year, d.Month, 1);

    private static EmployeeLoanDto Map(EmployeeLoan l) => new()
    {
        Id = l.Id,
        EmployeeId = l.EmployeeId,
        EmployeeName = l.Employee == null ? null : $"{l.Employee.FirstName} {l.Employee.LastName}".Trim(),
        LoanNumber = l.LoanNumber,
        LoanType = l.LoanType,
        LoanDate = l.LoanDate,
        Principal = l.Principal,
        InterestRatePercent = l.InterestRatePercent,
        Installments = l.Installments,
        TotalRepayable = l.TotalRepayable,
        InstallmentAmount = l.InstallmentAmount,
        FirstDeductionMonth = l.FirstDeductionMonth,
        RecoveredAmount = l.RecoveredAmount,
        Balance = Math.Round(l.TotalRepayable - l.RecoveredAmount, 2),
        InstallmentsPaid = l.Schedule.Count(s => s.Status == "Paid"),
        Status = l.Status,
        Purpose = l.Purpose,
        Notes = l.Notes,
        ApprovedAt = l.ApprovedAt,
        Schedule = l.Schedule.OrderBy(s => s.Sequence).Select(s => new EmployeeLoanInstallmentDto
        {
            Id = s.Id, Sequence = s.Sequence, DueMonth = s.DueMonth, Amount = s.Amount, PaidAmount = s.PaidAmount,
            Status = s.Status, PayrollId = s.PayrollId, PaidAt = s.PaidAt
        }).ToList()
    };
}

/// <summary>Loan instalments inside payroll: reserve due instalments when a run is calculated, settle when it posts.</summary>
public static class LoanPayrollRecovery
{
    public sealed record Deduction(string LoanNumber, decimal Amount);

    /// <summary>Reserves every unpaid instalment due by the period end for these employees (catching up missed months).</summary>
    public static async Task<ILookup<Guid, Deduction>> ReserveAsync(ERPDbContext db, Guid payrollId, Guid tenantId,
        IReadOnlyCollection<Guid> employeeIds, DateTime periodEnd)
    {
        await ReleaseAsync(db, payrollId);
        var due = await db.EmployeeLoanInstallments.Include(s => s.Loan)
            .Where(s => s.TenantId == tenantId && s.Status == "Due" && s.PayrollId == null && s.DueMonth <= periodEnd
                && s.Loan!.Status == "Active" && employeeIds.Contains(s.Loan.EmployeeId))
            .ToListAsync();
        foreach (var s in due) s.PayrollId = payrollId;
        return due.ToLookup(s => s.Loan!.EmployeeId, s => new Deduction(s.Loan!.LoanNumber, s.Amount - s.PaidAmount));
    }

    /// <summary>Frees instalments reserved by a run that was recalculated, rejected or deleted.</summary>
    public static async Task ReleaseAsync(ERPDbContext db, Guid payrollId)
    {
        var reserved = await db.EmployeeLoanInstallments.Where(s => s.PayrollId == payrollId && s.Status == "Due").ToListAsync();
        foreach (var s in reserved) s.PayrollId = null;
    }

    /// <summary>Marks the run's instalments paid and closes fully repaid loans (no save).</summary>
    public static async Task SettleAsync(ERPDbContext db, Guid payrollId, string? actor)
    {
        var reserved = await db.EmployeeLoanInstallments.Where(s => s.PayrollId == payrollId && s.Status == "Due").ToListAsync();
        if (reserved.Count == 0) return;
        var loanIds = reserved.Select(s => s.LoanId).Distinct().ToList();
        var loans = await db.EmployeeLoans.Include(l => l.Schedule).Where(l => loanIds.Contains(l.Id)).ToListAsync();
        foreach (var s in reserved)
        {
            var loan = loans.First(l => l.Id == s.LoanId);
            loan.RecoveredAmount = Math.Round(loan.RecoveredAmount + (s.Amount - s.PaidAmount), 2);
            s.PaidAmount = s.Amount;
            s.Status = "Paid";
            s.PaidAt = DateTime.UtcNow;
            s.UpdatedAt = DateTime.UtcNow;
            s.UpdatedBy = actor;
        }
        foreach (var loan in loans) { EmployeeLoanService.CloseIfRepaid(loan); loan.UpdatedAt = DateTime.UtcNow; }
    }
}

/// <summary>Applies QAAE decisions to loans (document type "hrm.loan").</summary>
public class EmployeeLoanApprovalHandler : IApprovalCompletionHandler
{
    private readonly ERPDbContext _db;
    public EmployeeLoanApprovalHandler(ERPDbContext db) => _db = db;
    public string DocumentType => EmployeeLoanService.LoanDocType;

    private async Task<EmployeeLoan?> FindAsync(ApprovalRequest r) =>
        _db.EmployeeLoans.Local.FirstOrDefault(l => l.Id == r.DocumentId)
        ?? await _db.EmployeeLoans.FirstOrDefaultAsync(l => l.Id == r.DocumentId && l.TenantId == r.TenantId);

    public async Task OnApprovedAsync(ApprovalRequest request, Guid actorUserId)
    {
        var loan = await FindAsync(request) ?? throw new NotFoundException("Loan not found.");
        if (loan.Status != EmployeeLoanService.PendingApproval) throw new ConflictException($"Loan is already {loan.Status}.");
        await ApprovalSubjectGuard.EnsureNotSubjectAsync(_db, actorUserId, loan.EmployeeId);
        loan.Status = "Active";
        loan.ApprovedAt = DateTime.UtcNow;
        loan.ApprovedBy = actorUserId == Guid.Empty ? "system:auto-approve" : actorUserId.ToString();
        loan.UpdatedAt = DateTime.UtcNow;
        loan.UpdatedBy = loan.ApprovedBy;
    }

    public async Task OnRejectedAsync(ApprovalRequest request, Guid actorUserId, string? comments)
    {
        var loan = await FindAsync(request);
        if (loan == null || loan.Status != EmployeeLoanService.PendingApproval) return;
        var cancelled = request.Status == "Cancelled";
        if (!cancelled) await ApprovalSubjectGuard.EnsureNotSubjectAsync(_db, actorUserId, loan.EmployeeId);
        loan.Status = cancelled ? "Cancelled" : "Rejected";
        if (!string.IsNullOrWhiteSpace(comments))
            loan.Notes = string.IsNullOrWhiteSpace(loan.Notes) ? $"{loan.Status}: {comments.Trim()}" : $"{loan.Notes}\n{loan.Status}: {comments.Trim()}";
        loan.UpdatedAt = DateTime.UtcNow;
        loan.UpdatedBy = actorUserId.ToString();
    }
}
