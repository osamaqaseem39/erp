namespace ERP.Shared.DTOs.HRM;

public class ShiftDto
{
    public Guid Id { get; set; }
    public string ShiftName { get; set; } = string.Empty;
    public string? Code { get; set; }
    /// <summary>"HH:mm" local time.</summary>
    public string StartTime { get; set; } = "09:00";
    public string EndTime { get; set; } = "17:00";
    public bool IsOvernight { get; set; }
    public int GracePeriodMinutes { get; set; }
    public int BreakMinutes { get; set; }
    public int HalfDayMinutes { get; set; }
    public int OvertimeAfterMinutes { get; set; }
    public string WeeklyOffDays { get; set; } = "Sun";
    public string? TimeZone { get; set; }
    public bool IsDefault { get; set; }
    public int ScheduledMinutes { get; set; }
    public int AssignedEmployees { get; set; }
}

public class SaveShiftDto
{
    public string ShiftName { get; set; } = string.Empty;
    public string? Code { get; set; }
    /// <summary>"HH:mm".</summary>
    public string StartTime { get; set; } = string.Empty;
    public string EndTime { get; set; } = string.Empty;
    public bool IsOvernight { get; set; }
    public int GracePeriodMinutes { get; set; }
    public int BreakMinutes { get; set; }
    public int HalfDayMinutes { get; set; }
    public int? OvertimeAfterMinutes { get; set; }
    public string? WeeklyOffDays { get; set; }
    public string? TimeZone { get; set; }
    public bool IsDefault { get; set; }
}

public class ShiftAssignmentDto
{
    public Guid Id { get; set; }
    public Guid EmployeeId { get; set; }
    public string? EmployeeName { get; set; }
    public Guid ShiftId { get; set; }
    public string? ShiftName { get; set; }
    public DateTime EffectiveFrom { get; set; }
    public DateTime? EffectiveTo { get; set; }
    public string? Notes { get; set; }
    public bool IsCurrent { get; set; }
}

public class SaveShiftAssignmentDto
{
    public Guid EmployeeId { get; set; }
    /// <summary>Assign several employees at once (used instead of EmployeeId when non-empty).</summary>
    public List<Guid>? EmployeeIds { get; set; }
    public Guid ShiftId { get; set; }
    public DateTime EffectiveFrom { get; set; }
    public DateTime? EffectiveTo { get; set; }
    public string? Notes { get; set; }
}

public class AttendanceDayDto
{
    public Guid EmployeeId { get; set; }
    public string? EmployeeName { get; set; }
    public string? EmployeeCode { get; set; }
    public DateTime Date { get; set; }
    public string? ShiftName { get; set; }
    public string? HolidayName { get; set; }
    /// <summary>Present, Late, HalfDay, Absent, WeeklyOff, WorkedOnOff, Holiday, WorkedOnHoliday, OnLeave, NoShift.</summary>
    public string Status { get; set; } = "Absent";
    /// <summary>Local times "HH:mm".</summary>
    public string? FirstIn { get; set; }
    public string? LastOut { get; set; }
    public int WorkedMinutes { get; set; }
    public int ScheduledMinutes { get; set; }
    public int LateMinutes { get; set; }
    public int EarlyLeaveMinutes { get; set; }
    public int OvertimeMinutes { get; set; }
    public bool MissingCheckOut { get; set; }
}

public class ShiftAttendanceSummaryDto
{
    public Guid EmployeeId { get; set; }
    public string? EmployeeName { get; set; }
    public string? EmployeeCode { get; set; }
    public int PresentDays { get; set; }
    public int LateDays { get; set; }
    public int HalfDays { get; set; }
    public int AbsentDays { get; set; }
    public int LeaveDays { get; set; }
    public int OffDays { get; set; }
    public int HolidayDays { get; set; }
    public int EarlyLeaveDays { get; set; }
    public int MissingCheckOutDays { get; set; }
    public int WorkedMinutes { get; set; }
    public int LateMinutes { get; set; }
    public int EarlyLeaveMinutes { get; set; }
    public int OvertimeMinutes { get; set; }
    /// <summary>Attendance policy applied, if any.</summary>
    public string? PolicyName { get; set; }
    /// <summary>Days of pay to deduct under the policy (absent + half days + late/early blocks).</summary>
    public decimal DeductionDays { get; set; }
    /// <summary>Late and early minutes to deduct pro-rata, when the policy says so.</summary>
    public int DeductionMinutes { get; set; }
}

public class AttendanceSheetDto
{
    public DateTime From { get; set; }
    public DateTime To { get; set; }
    public List<AttendanceDayDto> Days { get; set; } = new();
    public List<ShiftAttendanceSummaryDto> Summary { get; set; } = new();
}
