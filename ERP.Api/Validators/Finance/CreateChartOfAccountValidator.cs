using ERP.Shared.DTOs.Finance;
using FluentValidation;

namespace ERP.Api.Validators.Finance;

public class CreateChartOfAccountValidator : BaseValidator<CreateChartOfAccountDto>
{
    public CreateChartOfAccountValidator()
    {
        // Optional: a blank code is generated from the parent group.
        RuleFor(x => x.AccountCode)
            .MaximumLength(20).WithMessage("Account code cannot exceed 20 characters")
            .When(x => !string.IsNullOrEmpty(x.AccountCode));

        RuleFor(x => x.AccountName)
            .NotEmpty().WithMessage("Account name is required")
            .MaximumLength(200).WithMessage("Account name cannot exceed 200 characters");

        RuleFor(x => x.AccountType)
            .NotEmpty().WithMessage("Account type is required")
            .MaximumLength(50).WithMessage("Account type cannot exceed 50 characters");

        RuleFor(x => x.CurrencyCode)
            .MaximumLength(3).WithMessage("Currency code cannot exceed 3 characters")
            .When(x => !string.IsNullOrEmpty(x.CurrencyCode));
    }
}