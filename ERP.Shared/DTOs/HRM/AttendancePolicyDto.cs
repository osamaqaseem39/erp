namespace ERP.Shared.DTOs.HRM;

public class AttendancePolicyDto
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Code { get; set; }
    public bool IsDefault { get; set; }
    public string? Description { get; set; }
    public Guid? ScopeCompanyId { get; set; }
    public string? CompanyName { get; set; }
    public Guid? BranchId { get; set; }
    public string? BranchName { get; set; }
    public Guid? DepartmentId { get; set; }
    public string? DepartmentName { get; set; }
    public string? Designation { get; set; }
    public string? EmploymentType { get; set; }
    /// <summary>Readable summary of who the policy applies to.</summary>
    public string AppliesTo { get; set; } = string.Empty;
    public int? LateGraceMinutes { get; set; }
    public int? EarlyLeaveGraceMinutes { get; set; }
    public int? HalfDayIfLateByMinutes { get; set; }
    public bool MissingCheckOutAsAbsent { get; set; }
    public int LatesPerDeduction { get; set; }
    public decimal LateDeductionDays { get; set; }
    public int EarlyLeavesPerDeduction { get; set; }
    public decimal EarlyDeductionDays { get; set; }
    public decimal AbsentDeductionDays { get; set; }
    public decimal HalfDayDeductionDays { get; set; }
    public bool DeductLateMinutes { get; set; }
    public bool OvertimeAllowed { get; set; }
    public int? OvertimeAfterMinutes { get; set; }
}

public class SaveAttendancePolicyDto
{
    public string Name { get; set; } = string.Empty;
    public string? Code { get; set; }
    public bool IsDefault { get; set; }
    public string? Description { get; set; }
    public Guid? ScopeCompanyId { get; set; }
    public Guid? BranchId { get; set; }
    public Guid? DepartmentId { get; set; }
    public string? Designation { get; set; }
    public string? EmploymentType { get; set; }
    public int? LateGraceMinutes { get; set; }
    public int? EarlyLeaveGraceMinutes { get; set; }
    public int? HalfDayIfLateByMinutes { get; set; }
    public bool MissingCheckOutAsAbsent { get; set; }
    public int LatesPerDeduction { get; set; }
    public decimal LateDeductionDays { get; set; } = 1m;
    public int EarlyLeavesPerDeduction { get; set; }
    public decimal EarlyDeductionDays { get; set; } = 1m;
    public decimal AbsentDeductionDays { get; set; } = 1m;
    public decimal HalfDayDeductionDays { get; set; } = 0.5m;
    public bool DeductLateMinutes { get; set; }
    public bool OvertimeAllowed { get; set; } = true;
    public int? OvertimeAfterMinutes { get; set; }
}
