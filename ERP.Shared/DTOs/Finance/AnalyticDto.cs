namespace ERP.Shared.DTOs.Finance;

public static class AnalyticDimensions
{
    public const string CostCenter = "CostCenter";
    public const string Project = "Project";
    public static readonly string[] All = [CostCenter, Project];

    /// <summary>Canonical name, or null when unknown.</summary>
    public static string? Normalize(string? value) => value?.Trim().Replace(" ", "").ToLowerInvariant() switch
    {
        "costcenter" or "costcentre" or "cc" => CostCenter,
        "project" => Project,
        _ => null
    };
}

/// <summary>Share of a journal line charged to one cost center or project.</summary>
public class AnalyticSplitDto
{
    /// <summary>CostCenter or Project.</summary>
    public string Dimension { get; set; } = AnalyticDimensions.CostCenter;
    public Guid TargetId { get; set; }
    public decimal Percentage { get; set; }
    public string? TargetName { get; set; }
}

/// <summary>Income and expense for one cost center or project over a period.</summary>
public class AnalyticReportRowDto
{
    public Guid? TargetId { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public decimal Income { get; set; }
    public decimal Expense { get; set; }
    /// <summary>Income − expense.</summary>
    public decimal Net { get; set; }
    /// <summary>Balance-sheet amounts charged to the target (debit − credit).</summary>
    public decimal Other { get; set; }
    public int LineCount { get; set; }
}

public class AnalyticLineDto
{
    public Guid JournalId { get; set; }
    public string JournalNumber { get; set; } = string.Empty;
    public DateTime Date { get; set; }
    public Guid AccountId { get; set; }
    public string AccountCode { get; set; } = string.Empty;
    public string AccountName { get; set; } = string.Empty;
    public string AccountType { get; set; } = string.Empty;
    public string? Narration { get; set; }
    public decimal Percentage { get; set; }
    /// <summary>Share of debit − credit charged to the target.</summary>
    public decimal Amount { get; set; }
}
