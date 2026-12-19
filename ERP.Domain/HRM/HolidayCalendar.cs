using ERP.Domain;

namespace ERP.Domain.HRM;

/// <summary>A set of holidays. Employees use the calendar of their work location (branch), else the default one.</summary>
public class HolidayCalendar : BaseEntity
{
    public string Name { get; set; } = string.Empty;
    public string? Code { get; set; }
    /// <summary>Branch (Core.Branches) this calendar applies to; null = not location-specific.</summary>
    public Guid? BranchId { get; set; }
    public bool IsDefault { get; set; }
    public string? Description { get; set; }
    public ICollection<Holiday> Holidays { get; set; } = new List<Holiday>();
}

public class Holiday : BaseEntity
{
    public Guid HolidayCalendarId { get; set; }
    public DateTime Date { get; set; }
    public string Name { get; set; } = string.Empty;
    /// <summary>Public, Company or Optional.</summary>
    public string HolidayType { get; set; } = "Public";
    /// <summary>Half working day (scheduled time halved) rather than a full day off.</summary>
    public bool IsHalfDay { get; set; }
    public string? Notes { get; set; }
    public HolidayCalendar HolidayCalendar { get; set; } = null!;
}
