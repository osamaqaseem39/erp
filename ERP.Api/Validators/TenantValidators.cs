using ERP.Shared.DTOs.Core;
using FluentValidation;

namespace ERP.Api.Validators;

public static class TenantRules
{
    /// <summary>A single label (acme) or a hostname (acme.example.com); each label 1-63 chars, no leading/trailing hyphen.</summary>
    public const string Domain = @"^(?=.{1,100}$)([a-zA-Z0-9]([a-zA-Z0-9-]{0,61}[a-zA-Z0-9])?)(\.[a-zA-Z0-9]([a-zA-Z0-9-]{0,61}[a-zA-Z0-9])?)*$";
}

public class CreateTenantValidator : BaseValidator<CreateTenantDto>
{
    public CreateTenantValidator()
    {
        RuleFor(x => x.Name ?? x.TenantName)
            .NotEmpty().WithMessage("Tenant name is required")
            .MaximumLength(200).WithMessage("Tenant name cannot exceed 200 characters")
            .OverridePropertyName("Name");

        RuleFor(x => x.Domain)
            .NotEmpty().WithMessage("Domain is required")
            .MaximumLength(100).WithMessage("Domain cannot exceed 100 characters")
            .Matches(TenantRules.Domain).WithMessage("Enter a domain like acme or acme.example.com (letters, digits, hyphens and dots).");

        RuleFor(x => x.Industry)
            .MaximumLength(100).WithMessage("Industry cannot exceed 100 characters");

        RuleFor(x => x.Country)
            .MaximumLength(100).WithMessage("Country cannot exceed 100 characters");

        RuleFor(x => x.Status)
            .NotEmpty().WithMessage("Status is required")
            .Must(status => new[] { "Active", "Suspended", "Deleted" }.Contains(status))
            .WithMessage("Status must be Active, Suspended, or Deleted");
    }
}

public class UpdateTenantValidator : BaseValidator<UpdateTenantDto>
{
    public UpdateTenantValidator()
    {
        RuleFor(x => x.Id)
            .NotEmpty().WithMessage("Id is required");

        RuleFor(x => x.Name ?? x.TenantName)
            .NotEmpty().When(x => x.Name != null || x.TenantName != null).WithMessage("Tenant name is required")
            .MaximumLength(200).WithMessage("Tenant name cannot exceed 200 characters")
            .OverridePropertyName("Name");

        RuleFor(x => x.Domain)
            .NotEmpty().WithMessage("Domain is required").When(x => x.Domain != null)
            .MaximumLength(100).WithMessage("Domain cannot exceed 100 characters")
            .Matches(TenantRules.Domain).When(x => !string.IsNullOrEmpty(x.Domain)).WithMessage("Enter a domain like acme or acme.example.com (letters, digits, hyphens and dots).");

        RuleFor(x => x.Industry)
            .MaximumLength(100).WithMessage("Industry cannot exceed 100 characters");

        RuleFor(x => x.Country)
            .MaximumLength(100).WithMessage("Country cannot exceed 100 characters");

        RuleFor(x => x.Status)
            .Must(status => new[] { "Active", "Suspended", "Deleted" }.Contains(status))
            .WithMessage("Status must be Active, Suspended, or Deleted")
            .When(x => x.Status != null);
    }
}