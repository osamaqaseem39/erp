namespace ERP.Shared.DTOs.HRM;

public class HolidayCalendarDto
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Code { get; set; }
    public Guid? BranchId { get; set; }
    public string? BranchName { get; set; }
    public bool IsDefault { get; set; }
    public string? Description { get; set; }
    public int HolidaysThisYear { get; set; }
}

public class SaveHolidayCalendarDto
{
    public string Name { get; set; } = string.Empty;
    public string? Code { get; set; }
    public Guid? BranchId { get; set; }
    public bool IsDefault { get; set; }
    public string? Description { get; set; }
}

public class HolidayDto
{
    public Guid Id { get; set; }
    public Guid HolidayCalendarId { get; set; }
    public string? CalendarName { get; set; }
    public DateTime Date { get; set; }
    public string DayOfWeek { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string HolidayType { get; set; } = "Public";
    public bool IsHalfDay { get; set; }
    public string? Notes { get; set; }
}

public class SaveHolidayDto
{
    public Guid HolidayCalendarId { get; set; }
    public DateTime Date { get; set; }
    /// <summary>Optional last day for a multi-day holiday (one row is created per day).</summary>
    public DateTime? EndDate { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? HolidayType { get; set; }
    public bool IsHalfDay { get; set; }
    public string? Notes { get; set; }
}

public class CopyHolidaysDto
{
    public int FromYear { get; set; }
    public int ToYear { get; set; }
}

public class CopyHolidaysResultDto
{
    public int Copied { get; set; }
    public int Skipped { get; set; }
}
