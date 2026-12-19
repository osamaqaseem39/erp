using ERP.Domain.HRM;
using ERP.Infrastructure.Database;
using ERP.Shared.DTOs.HRM;
using ERP.Shared.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace ERP.Application.HRM;

public interface IAttendancePolicyService
{
    Task<IReadOnlyList<AttendancePolicyDto>> ListAsync(Guid tenantId);
    Task<AttendancePolicyDto?> GetAsync(Guid id, Guid tenantId);
    Task<AttendancePolicyDto> CreateAsync(SaveAttendancePolicyDto dto, Guid tenantId, Guid userId);
    Task<AttendancePolicyDto> UpdateAsync(Guid id, SaveAttendancePolicyDto dto, Guid tenantId, Guid userId);
    Task DeleteAsync(Guid id, Guid tenantId, Guid userId);
    /// <summary>The policy that applies to an employee, or null when none does.</summary>
    Task<AttendancePolicyDto?> ForEmployeeAsync(Guid employeeId, Guid tenantId);
}

/// <summary>
/// Attendance policies scoped by company, branch, department, designation and employment category,
/// with late/early grace, half-day and deduction rules. The most specific match wins.
/// </summary>
public class AttendancePolicyService : IAttendancePolicyService
{
    private readonly ERPDbContext _db;

    public AttendancePolicyService(ERPDbContext db) => _db = db;

    public async Task<IReadOnlyList<AttendancePolicyDto>> ListAsync(Guid tenantId)
    {
        if (tenantId == Guid.Empty) return Array.Empty<AttendancePolicyDto>();
        var rows = await _db.AttendancePolicies.AsNoTracking().Where(p => p.TenantId == tenantId && p.IsActive)
            .OrderByDescending(p => p.IsDefault).ThenBy(p => p.Name).ToListAsync();
        return await MapAsync(rows, tenantId);
    }

    public async Task<AttendancePolicyDto?> GetAsync(Guid id, Guid tenantId)
    {
        if (tenantId == Guid.Empty) return null;
        var p = await _db.AttendancePolicies.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId && x.IsActive);
        return p == null ? null : (await MapAsync(new List<AttendancePolicy> { p }, tenantId))[0];
    }

    public async Task<AttendancePolicyDto> CreateAsync(SaveAttendancePolicyDto dto, Guid tenantId, Guid userId)
    {
        RequireTenant(tenantId);
        var e = new AttendancePolicy { TenantId = tenantId, CreatedBy = userId.ToString() };
        await ApplyAsync(e, dto, tenantId);
        _db.AttendancePolicies.Add(e);
        await _db.SaveChangesAsync();
        return (await GetAsync(e.Id, tenantId))!;
    }

    public async Task<AttendancePolicyDto> UpdateAsync(Guid id, SaveAttendancePolicyDto dto, Guid tenantId, Guid userId)
    {
        var e = await LoadAsync(id, tenantId);
        await ApplyAsync(e, dto, tenantId);
        e.UpdatedAt = DateTime.UtcNow;
        e.UpdatedBy = userId.ToString();
        await _db.SaveChangesAsync();
        return (await GetAsync(id, tenantId))!;
    }

    public async Task DeleteAsync(Guid id, Guid tenantId, Guid userId)
    {
        var e = await LoadAsync(id, tenantId);
        e.IsActive = false;
        e.IsDefault = false;
        e.UpdatedAt = DateTime.UtcNow;
        e.UpdatedBy = userId.ToString();
        await _db.SaveChangesAsync();
    }

    public async Task<AttendancePolicyDto?> ForEmployeeAsync(Guid employeeId, Guid tenantId)
    {
        RequireTenant(tenantId);
        var emp = await _db.Employees.AsNoTracking().FirstOrDefaultAsync(e => e.Id == employeeId && e.TenantId == tenantId && e.IsActive)
                  ?? throw new NotFoundException("Employee not found.");
        var policies = await ActiveAsync(_db, tenantId);
        var p = Resolve(policies, emp);
        return p == null ? null : (await MapAsync(new List<AttendancePolicy> { p }, tenantId))[0];
    }

    /* ---------------- Resolution (shared with the attendance sheet) ---------------- */

    public static Task<List<AttendancePolicy>> ActiveAsync(ERPDbContext db, Guid tenantId) =>
        db.AttendancePolicies.AsNoTracking().Where(p => p.TenantId == tenantId && p.IsActive).ToListAsync();

    /// <summary>
    /// Picks the most specific policy whose every scope field matches the employee. Weights:
    /// designation 16, department 8, category 4, branch 2, company 1. Falls back to the default policy.
    /// </summary>
    public static AttendancePolicy? Resolve(IReadOnlyCollection<AttendancePolicy> policies, Employee emp)
    {
        AttendancePolicy? best = null;
        var bestScore = 0;
        foreach (var p in policies.Where(p => !p.IsDefault).OrderBy(p => p.Name))
        {
            var score = Score(p, emp);
            if (score > bestScore) { best = p; bestScore = score; }
        }
        return best ?? policies.FirstOrDefault(p => p.IsDefault);
    }

    /// <summary>0 when the policy does not apply; otherwise its specificity.</summary>
    private static int Score(AttendancePolicy p, Employee e)
    {
        var score = 0;
        if (p.Designation != null)
        {
            if (!Same(p.Designation, e.JobTitle)) return 0;
            score += 16;
        }
        if (p.DepartmentId.HasValue)
        {
            if (p.DepartmentId != e.DepartmentId) return 0;
            score += 8;
        }
        if (p.EmploymentType != null)
        {
            if (!Same(p.EmploymentType, e.EmploymentType)) return 0;
            score += 4;
        }
        if (p.BranchId.HasValue)
        {
            if (p.BranchId != e.WorkLocationId) return 0;
            score += 2;
        }
        if (p.CompanyId.HasValue)
        {
            if (p.CompanyId != e.CompanyId) return 0;
            score += 1;
        }
        return score;
    }

    private static bool Same(string a, string? b) => b != null && string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>Pay deductions for a period under a policy. Late/early blocks are whole: 5 lates at 3-per-deduction = 1 block.</summary>
    public static void ApplyDeductions(ShiftAttendanceSummaryDto s, AttendancePolicy? p)
    {
        if (p == null) return;
        s.PolicyName = p.Name;
        var days = s.AbsentDays * p.AbsentDeductionDays + s.HalfDays * p.HalfDayDeductionDays;
        if (p.LatesPerDeduction > 0) days += s.LateDays / p.LatesPerDeduction * p.LateDeductionDays;
        if (p.EarlyLeavesPerDeduction > 0) days += s.EarlyLeaveDays / p.EarlyLeavesPerDeduction * p.EarlyDeductionDays;
        s.DeductionDays = days;
        s.DeductionMinutes = p.DeductLateMinutes ? s.LateMinutes + s.EarlyLeaveMinutes : 0;
    }

    /* ---------------- Helpers ---------------- */

    private async Task ApplyAsync(AttendancePolicy e, SaveAttendancePolicyDto dto, Guid tenantId)
    {
        if (string.IsNullOrWhiteSpace(dto.Name)) throw new ValidationException("Policy name is required.");
        var code = Clean(dto.Code)?.ToUpperInvariant();
        if (code != null && await _db.AttendancePolicies.AnyAsync(p => p.TenantId == tenantId && p.IsActive && p.Id != e.Id && p.Code == code))
            throw new ValidationException($"Policy code '{code}' is already used.");

        var companyId = dto.ScopeCompanyId == Guid.Empty ? null : dto.ScopeCompanyId;
        var branchId = dto.BranchId == Guid.Empty ? null : dto.BranchId;
        var departmentId = dto.DepartmentId == Guid.Empty ? null : dto.DepartmentId;
        var designation = Clean(dto.Designation);
        var category = Clean(dto.EmploymentType);
        var scoped = companyId.HasValue || branchId.HasValue || departmentId.HasValue || designation != null || category != null;

        if (dto.IsDefault && scoped)
            throw new ValidationException("The default policy applies to everyone; leave company, branch, department, designation and category empty.");
        if (!dto.IsDefault && !scoped)
            throw new ValidationException("Choose who the policy applies to, or mark it as the default.");

        if (companyId.HasValue && !await _db.Companies.AnyAsync(c => c.Id == companyId && c.TenantId == tenantId))
            throw new NotFoundException("Company not found.");
        if (branchId.HasValue && !await _db.Branches.AnyAsync(b => b.Id == branchId && b.TenantId == tenantId))
            throw new NotFoundException("Branch not found.");
        if (departmentId.HasValue && !await _db.Departments.AnyAsync(d => d.Id == departmentId && d.TenantId == tenantId))
            throw new NotFoundException("Department not found.");

        if (scoped)
        {
            var same = await _db.AttendancePolicies.Where(p => p.TenantId == tenantId && p.IsActive && p.Id != e.Id && !p.IsDefault
                    && p.CompanyId == companyId && p.BranchId == branchId && p.DepartmentId == departmentId).ToListAsync();
            if (same.Any(p => Eq(p.Designation, designation) && Eq(p.EmploymentType, category)))
                throw new ValidationException("Another policy already applies to exactly the same group.");
        }

        Range(dto.LateGraceMinutes, 0, 240, "Late grace");
        Range(dto.EarlyLeaveGraceMinutes, 0, 240, "Early-leave grace");
        Range(dto.HalfDayIfLateByMinutes, 1, 720, "Half day if late by");
        Range(dto.OvertimeAfterMinutes, 0, 720, "Overtime after");
        Range(dto.LatesPerDeduction, 0, 31, "Lates per deduction");
        Range(dto.EarlyLeavesPerDeduction, 0, 31, "Early leaves per deduction");
        foreach (var (v, label) in new[] { (dto.LateDeductionDays, "Late deduction"), (dto.EarlyDeductionDays, "Early deduction"),
                     (dto.AbsentDeductionDays, "Absent deduction"), (dto.HalfDayDeductionDays, "Half-day deduction") })
            if (v < 0 || v > 5) throw new ValidationException($"{label} must be between 0 and 5 days.");

        e.Name = dto.Name.Trim();
        e.Code = code;
        e.Description = Clean(dto.Description);
        e.IsDefault = dto.IsDefault;
        e.CompanyId = companyId;
        e.BranchId = branchId;
        e.DepartmentId = departmentId;
        e.Designation = designation;
        e.EmploymentType = category;
        e.LateGraceMinutes = dto.LateGraceMinutes;
        e.EarlyLeaveGraceMinutes = dto.EarlyLeaveGraceMinutes;
        e.HalfDayIfLateByMinutes = dto.HalfDayIfLateByMinutes;
        e.MissingCheckOutAsAbsent = dto.MissingCheckOutAsAbsent;
        e.LatesPerDeduction = dto.LatesPerDeduction;
        e.LateDeductionDays = dto.LateDeductionDays;
        e.EarlyLeavesPerDeduction = dto.EarlyLeavesPerDeduction;
        e.EarlyDeductionDays = dto.EarlyDeductionDays;
        e.AbsentDeductionDays = dto.AbsentDeductionDays;
        e.HalfDayDeductionDays = dto.HalfDayDeductionDays;
        e.DeductLateMinutes = dto.DeductLateMinutes;
        e.OvertimeAllowed = dto.OvertimeAllowed;
        e.OvertimeAfterMinutes = dto.OvertimeAfterMinutes;

        if (dto.IsDefault)
        {
            var others = await _db.AttendancePolicies.Where(p => p.TenantId == tenantId && p.IsDefault && p.Id != e.Id).ToListAsync();
            foreach (var o in others) o.IsDefault = false;
        }
    }

    private static void Range(int? v, int min, int max, string label)
    {
        if (v.HasValue && (v < min || v > max)) throw new ValidationException($"{label} must be between {min} and {max}.");
    }

    private static bool Eq(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private async Task<AttendancePolicy> LoadAsync(Guid id, Guid tenantId)
    {
        RequireTenant(tenantId);
        return await _db.AttendancePolicies.FirstOrDefaultAsync(p => p.Id == id && p.TenantId == tenantId && p.IsActive)
               ?? throw new NotFoundException("Attendance policy not found.");
    }

    private async Task<List<AttendancePolicyDto>> MapAsync(List<AttendancePolicy> rows, Guid tenantId)
    {
        var companyIds = rows.Where(r => r.CompanyId.HasValue).Select(r => r.CompanyId!.Value).Distinct().ToList();
        var branchIds = rows.Where(r => r.BranchId.HasValue).Select(r => r.BranchId!.Value).Distinct().ToList();
        var deptIds = rows.Where(r => r.DepartmentId.HasValue).Select(r => r.DepartmentId!.Value).Distinct().ToList();
        var companies = await _db.Companies.AsNoTracking().Where(c => c.TenantId == tenantId && companyIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.CompanyName);
        var branches = await _db.Branches.AsNoTracking().Where(b => b.TenantId == tenantId && branchIds.Contains(b.Id)).ToDictionaryAsync(b => b.Id, b => b.Name);
        var depts = await _db.Departments.AsNoTracking().Where(d => d.TenantId == tenantId && deptIds.Contains(d.Id)).ToDictionaryAsync(d => d.Id, d => d.Name);

        return rows.Select(p =>
        {
            var dto = new AttendancePolicyDto
            {
                Id = p.Id, Name = p.Name, Code = p.Code, IsDefault = p.IsDefault, Description = p.Description,
                ScopeCompanyId = p.CompanyId, CompanyName = p.CompanyId.HasValue ? companies.GetValueOrDefault(p.CompanyId.Value) : null,
                BranchId = p.BranchId, BranchName = p.BranchId.HasValue ? branches.GetValueOrDefault(p.BranchId.Value) : null,
                DepartmentId = p.DepartmentId, DepartmentName = p.DepartmentId.HasValue ? depts.GetValueOrDefault(p.DepartmentId.Value) : null,
                Designation = p.Designation, EmploymentType = p.EmploymentType,
                LateGraceMinutes = p.LateGraceMinutes, EarlyLeaveGraceMinutes = p.EarlyLeaveGraceMinutes,
                HalfDayIfLateByMinutes = p.HalfDayIfLateByMinutes, MissingCheckOutAsAbsent = p.MissingCheckOutAsAbsent,
                LatesPerDeduction = p.LatesPerDeduction, LateDeductionDays = p.LateDeductionDays,
                EarlyLeavesPerDeduction = p.EarlyLeavesPerDeduction, EarlyDeductionDays = p.EarlyDeductionDays,
                AbsentDeductionDays = p.AbsentDeductionDays, HalfDayDeductionDays = p.HalfDayDeductionDays,
                DeductLateMinutes = p.DeductLateMinutes, OvertimeAllowed = p.OvertimeAllowed, OvertimeAfterMinutes = p.OvertimeAfterMinutes
            };
            var parts = new[] { dto.CompanyName, dto.BranchName, dto.DepartmentName, p.Designation, p.EmploymentType }
                .Where(x => !string.IsNullOrEmpty(x)).ToList();
            dto.AppliesTo = p.IsDefault ? "Everyone else (default)" : string.Join(" · ", parts);
            return dto;
        }).ToList();
    }

    private static void RequireTenant(Guid tenantId)
    {
        if (tenantId == Guid.Empty) throw new ValidationException("Tenant is required.");
    }
}
