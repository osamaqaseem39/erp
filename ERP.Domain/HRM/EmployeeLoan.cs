namespace ERP.Domain.HRM;

/// <summary>Employee loan repaid in monthly instalments, deducted through payroll (Questech HRMS §4).</summary>
public class EmployeeLoan : BaseEntity
{
    public Guid EmployeeId { get; set; }
    public string LoanNumber { get; set; } = string.Empty;
    /// <summary>Personal | Housing | Vehicle | Medical | Education | Emergency | Other</summary>
    public string LoanType { get; set; } = "Personal";
    public DateTime LoanDate { get; set; }
    public decimal Principal { get; set; }
    /// <summary>Flat annual interest rate in percent (0 for interest-free).</summary>
    public decimal InterestRatePercent { get; set; }
    public int Installments { get; set; }
    public decimal TotalRepayable { get; set; }
    public decimal InstallmentAmount { get; set; }
    /// <summary>First day of the month of the first payroll deduction.</summary>
    public DateTime FirstDeductionMonth { get; set; }
    public decimal RecoveredAmount { get; set; }
    /// <summary>PendingApproval | Active | Closed | Rejected | Cancelled</summary>
    public string Status { get; set; } = "PendingApproval";
    public string? Purpose { get; set; }
    public string? Notes { get; set; }
    public DateTime? ApprovedAt { get; set; }
    public string? ApprovedBy { get; set; }

    public Employee? Employee { get; set; }
    public ICollection<EmployeeLoanInstallment> Schedule { get; set; } = new List<EmployeeLoanInstallment>();
}

public class EmployeeLoanInstallment : BaseEntity
{
    public Guid LoanId { get; set; }
    public int Sequence { get; set; }
    public DateTime DueMonth { get; set; }
    public decimal Amount { get; set; }
    public decimal PaidAmount { get; set; }
    /// <summary>Due | Paid</summary>
    public string Status { get; set; } = "Due";
    /// <summary>Payroll run that deducts (or deducted) this instalment.</summary>
    public Guid? PayrollId { get; set; }
    public DateTime? PaidAt { get; set; }

    public EmployeeLoan? Loan { get; set; }
}
