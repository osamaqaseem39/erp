namespace ERP.Shared.DTOs.Finance;

public class FollowupLevelDto
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public int DaysOverdue { get; set; }
    public string? Action { get; set; }
    public string? MessageTemplate { get; set; }
    public bool BlockCredit { get; set; }
    public bool IsActive { get; set; } = true;
    /// <summary>True when the tenant has not set up levels and these are the built-in defaults.</summary>
    public bool IsDefault { get; set; }
}

public class CreateFollowupLevelDto
{
    public string Name { get; set; } = string.Empty;
    public int DaysOverdue { get; set; }
    public string? Action { get; set; }
    public string? MessageTemplate { get; set; }
    public bool BlockCredit { get; set; }
}

public class UpdateFollowupLevelDto : CreateFollowupLevelDto
{
    public Guid Id { get; set; }
    public bool? IsActive { get; set; }
}

/// <summary>One customer on the follow-up list.</summary>
public class CustomerFollowupSummaryDto
{
    public Guid CustomerId { get; set; }
    public string CustomerName { get; set; } = string.Empty;
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public decimal TotalDue { get; set; }
    public decimal TotalOverdue { get; set; }
    public int OverdueInvoiceCount { get; set; }
    public int MaxDaysOverdue { get; set; }
    public DateTime? OldestDueDate { get; set; }
    /// <summary>The level the customer has reached by days overdue.</summary>
    public string? DueLevel { get; set; }
    public string? DueAction { get; set; }
    public bool BlockCredit { get; set; }
    public string? LastLevel { get; set; }
    public DateTime? LastFollowupDate { get; set; }
    public DateTime? NextActionDate { get; set; }
    /// <summary>ActionNeeded, Waiting (promise or next level not reached) or UpToDate (nothing overdue).</summary>
    public string Status { get; set; } = "UpToDate";
}

public class OverdueInvoiceDto
{
    public Guid InvoiceId { get; set; }
    public string InvoiceNumber { get; set; } = string.Empty;
    public DateTime InvoiceDate { get; set; }
    public DateTime DueDate { get; set; }
    public decimal TotalAmount { get; set; }
    public decimal Balance { get; set; }
    public int DaysOverdue { get; set; }
}

public class CustomerFollowupDto
{
    public Guid Id { get; set; }
    public Guid CustomerId { get; set; }
    public string LevelName { get; set; } = string.Empty;
    public int LevelDays { get; set; }
    public DateTime FollowupDate { get; set; }
    public decimal OverdueAmount { get; set; }
    public string? Note { get; set; }
    public DateTime? NextActionDate { get; set; }
    public string? CreatedBy { get; set; }
}

/// <summary>A customer's follow-up summary plus their open invoices and history.</summary>
public class CustomerFollowupDetailDto : CustomerFollowupSummaryDto
{
    public List<OverdueInvoiceDto> OpenInvoices { get; set; } = new();
    public List<CustomerFollowupDto> History { get; set; } = new();
    /// <summary>Reminder text for the due level, with {customer}, {amount}, {days} and {invoices} filled in.</summary>
    public string? SuggestedMessage { get; set; }
}

public class RecordFollowupDto
{
    public string? Note { get; set; }
    /// <summary>Do not chase again before this date, e.g. a promised payment date.</summary>
    public DateTime? NextActionDate { get; set; }
    /// <summary>Defaults to today.</summary>
    public DateTime? FollowupDate { get; set; }
}
