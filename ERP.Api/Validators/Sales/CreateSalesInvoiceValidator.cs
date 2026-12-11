using ERP.Shared.DTOs.Sales;
using FluentValidation;

namespace ERP.Api.Validators.Sales;

public class CreateSalesInvoiceValidator : BaseValidator<CreateSalesInvoiceDto>
{
    public CreateSalesInvoiceValidator()
    {
        // Blank = next number from the numbering series (NUM-001).
        RuleFor(x => x.InvoiceNumber)
            .MaximumLength(50).WithMessage("Invoice number cannot exceed 50 characters")
            .When(x => !string.IsNullOrEmpty(x.InvoiceNumber));

        RuleFor(x => x.CustomerId)
            .NotEmpty().WithMessage("Customer ID is required");

        RuleFor(x => x.InvoiceDate)
            .NotEmpty().WithMessage("Invoice date is required");

        // A blank due date is filled from the customer's credit days (SAL-002).
        RuleFor(x => x.DueDate)
            .GreaterThanOrEqualTo(x => x.InvoiceDate).WithMessage("Due date must be greater than or equal to invoice date")
            .When(x => x.DueDate != default);

        RuleFor(x => x.SubTotal)
            .GreaterThanOrEqualTo(0).WithMessage("Sub total must be greater than or equal to 0");

        RuleFor(x => x.TaxAmount)
            .GreaterThanOrEqualTo(0).WithMessage("Tax amount must be greater than or equal to 0");

        RuleFor(x => x.TotalAmount)
            .GreaterThanOrEqualTo(0).WithMessage("Total amount must be greater than or equal to 0");

        // New documents always start as Draft; the server sets the status.
        RuleFor(x => x.Status)
            .MaximumLength(50).WithMessage("Status cannot exceed 50 characters")
            .When(x => !string.IsNullOrEmpty(x.Status));

        RuleFor(x => x.Notes)
            .MaximumLength(1000).WithMessage("Notes cannot exceed 1000 characters")
            .When(x => !string.IsNullOrEmpty(x.Notes));

        RuleFor(x => x.Terms)
            .MaximumLength(500).WithMessage("Terms cannot exceed 500 characters")
            .When(x => !string.IsNullOrEmpty(x.Terms));

        RuleFor(x => x.Lines)
            .NotEmpty().WithMessage("At least one invoice line is required")
            .Must(lines => lines != null && lines.Any()).WithMessage("At least one invoice line is required");
    }
}

