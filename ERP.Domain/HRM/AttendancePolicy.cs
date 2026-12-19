namespace ERP.Domain.HRM;

/// <summary>
/// Attendance rules for a slice of the workforce. Scope fields left empty match everyone; the most specific
/// matching policy wins (designation > department > category > branch > company), else the tenant default.
/// </summary>
public class AttendancePolicy : BaseEntity
{
    public string Name { get; set; } = string.Empty;
    public string? Code { get; set; }
    public bool IsDefault { get; set; }
    public string? Description { get; set; }

    // Scope
    public Guid? CompanyId { get; set; }
    public Guid? BranchId { get; set; }
    public Guid? DepartmentId { get; set; }
    /// <summary>Matches Employee.JobTitle (case-insensitive).</summary>
    public string? Designation { get; set; }
    /// <summary>Matches Employee.EmploymentType, e.g. Permanent, Contract, Intern.</summary>
    public string? EmploymentType { get; set; }

    // Grace overrides (null = use the shift's grace period)
    public int? LateGraceMinutes { get; set; }
    public int? EarlyLeaveGraceMinutes { get; set; }
    /// <summary>Arriving later than this many minutes turns the day into a half day. Null = off.</summary>
    public int? HalfDayIfLateByMinutes { get; set; }
    /// <summary>A day with no check-out counts as Absent instead of being flagged.</summary>
    public bool MissingCheckOutAsAbsent { get; set; }

    // Deductions (in days of pay)
    /// <summary>Every N late arrivals deduct LateDeductionDays. 0 = off.</summary>
    public int LatesPerDeduction { get; set; }
    public decimal LateDeductionDays { get; set; } = 1m;
    /// <summary>Every N early departures deduct EarlyDeductionDays. 0 = off.</summary>
    public int EarlyLeavesPerDeduction { get; set; }
    public decimal EarlyDeductionDays { get; set; } = 1m;
    public decimal AbsentDeductionDays { get; set; } = 1m;
    public decimal HalfDayDeductionDays { get; set; } = 0.5m;
    /// <summary>Also deduct late and early minutes pro-rata (reported as minutes).</summary>
    public bool DeductLateMinutes { get; set; }

    // Overtime
    public bool OvertimeAllowed { get; set; } = true;
    /// <summary>Overrides the shift's OvertimeAfterMinutes when set.</summary>
    public int? OvertimeAfterMinutes { get; set; }
}
