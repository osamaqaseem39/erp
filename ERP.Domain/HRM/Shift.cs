using ERP.Domain;

namespace ERP.Domain.HRM;

public class Shift : BaseEntity
{
    public string ShiftName { get; set; } = string.Empty;
    public string? Code { get; set; }
    /// <summary>Local start/end time of the shift (see <see cref="TimeZone"/>).</summary>
    public TimeSpan StartTime { get; set; }
    public TimeSpan EndTime { get; set; }
    /// <summary>True when the shift ends on the next day (also implied when EndTime &lt;= StartTime).</summary>
    public bool IsOvernight { get; set; }
    /// <summary>Minutes allowed after start (late) and before end (early leave) without a flag.</summary>
    public int GracePeriodMinutes { get; set; }
    /// <summary>Unpaid break deducted from worked time.</summary>
    public int BreakMinutes { get; set; }
    /// <summary>Net worked minutes below this make the day a half day; 0 = half of the scheduled time.</summary>
    public int HalfDayMinutes { get; set; }
    /// <summary>Extra minutes beyond the scheduled time needed before any overtime counts.</summary>
    public int OvertimeAfterMinutes { get; set; } = 30;
    /// <summary>Comma-separated weekly off days, e.g. "Sun" or "Sat,Sun".</summary>
    public string WeeklyOffDays { get; set; } = "Sun";
    /// <summary>IANA/Windows timezone id; null = the company's timezone.</summary>
    public string? TimeZone { get; set; }
    /// <summary>Used for employees with no assignment.</summary>
    public bool IsDefault { get; set; }
}

/// <summary>Which shift an employee works over a date range (EffectiveTo null = open-ended).</summary>
public class ShiftAssignment : BaseEntity
{
    public Guid EmployeeId { get; set; }
    public Guid ShiftId { get; set; }
    public DateTime EffectiveFrom { get; set; }
    public DateTime? EffectiveTo { get; set; }
    public string? Notes { get; set; }

    public Employee Employee { get; set; } = null!;
    public Shift Shift { get; set; } = null!;
}
