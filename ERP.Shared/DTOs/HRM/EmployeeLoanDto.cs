namespace ERP.Shared.DTOs.HRM;

public class EmployeeLoanDto
{
    public Guid Id { get; set; }
    public Guid EmployeeId { get; set; }
    public string? EmployeeName { get; set; }
    public string LoanNumber { get; set; } = string.Empty;
    public string LoanType { get; set; } = string.Empty;
    public DateTime LoanDate { get; set; }
    public decimal Principal { get; set; }
    public decimal InterestRatePercent { get; set; }
    public int Installments { get; set; }
    public decimal TotalRepayable { get; set; }
    public decimal InstallmentAmount { get; set; }
    public DateTime FirstDeductionMonth { get; set; }
    public decimal RecoveredAmount { get; set; }
    public decimal Balance { get; set; }
    public int InstallmentsPaid { get; set; }
    public string Status { get; set; } = string.Empty;
    public string? Purpose { get; set; }
    public string? Notes { get; set; }
    public DateTime? ApprovedAt { get; set; }
    public List<EmployeeLoanInstallmentDto> Schedule { get; set; } = new();
}

public class EmployeeLoanInstallmentDto
{
    public Guid Id { get; set; }
    public int Sequence { get; set; }
    public DateTime DueMonth { get; set; }
    public decimal Amount { get; set; }
    public decimal PaidAmount { get; set; }
    public string Status { get; set; } = string.Empty;
    public Guid? PayrollId { get; set; }
    public DateTime? PaidAt { get; set; }
}

public class CreateEmployeeLoanDto
{
    public Guid EmployeeId { get; set; }
    public string LoanType { get; set; } = "Personal";
    public DateTime LoanDate { get; set; }
    public decimal Principal { get; set; }
    public decimal InterestRatePercent { get; set; }
    public int Installments { get; set; }
    /// <summary>Month of the first payroll deduction; defaults to the month after the loan date.</summary>
    public DateTime? FirstDeductionMonth { get; set; }
    public string? Purpose { get; set; }
    public string? Notes { get; set; }
}

public class LoanDecisionDto
{
    public string? Comments { get; set; }
}

public class LoanRepaymentDto
{
    public decimal Amount { get; set; }
    public string? Notes { get; set; }
}
