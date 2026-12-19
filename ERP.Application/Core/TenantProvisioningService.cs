using ERP.Application.Interfaces.Finance;
using ERP.Domain.Core;
using ERP.Infrastructure.Database;
using ERP.Infrastructure.Security;
using ERP.Shared.DTOs.Core;
using ERP.Shared.Exceptions;
using ERP.Shared.Helpers;
using Microsoft.EntityFrameworkCore;

namespace ERP.Application.Core;

public interface ITenantProvisioningService
{
    /// <summary>
    /// Makes a tenant usable: creates its company if missing, seeds permissions and built-in roles,
    /// and creates a first Administrator when an admin email is given. Safe to run again.
    /// </summary>
    Task<TenantSetupResultDto> SetUpAsync(Guid tenantId, TenantSetupDto dto, string? actor);

    /// <summary>Tenant ids that have a company (i.e. are set up).</summary>
    Task<HashSet<Guid>> SetUpTenantIdsAsync();
}

public class TenantProvisioningService : ITenantProvisioningService
{
    private readonly ERPDbContext _db;
    private readonly IRbacSeeder _rbac;
    private readonly IAccountingService? _accounting;

    public TenantProvisioningService(ERPDbContext db, IRbacSeeder rbac, IAccountingService? accounting = null)
    {
        _db = db;
        _rbac = rbac;
        _accounting = accounting;
    }

    public async Task<HashSet<Guid>> SetUpTenantIdsAsync() =>
        (await _db.Companies.AsNoTracking().Select(c => c.TenantId).Distinct().ToListAsync()).ToHashSet();

    public async Task<TenantSetupResultDto> SetUpAsync(Guid tenantId, TenantSetupDto dto, string? actor)
    {
        var tenant = await _db.Tenants.AsNoTracking().FirstOrDefaultAsync(t => t.Id == tenantId)
            ?? throw new NotFoundException("Tenant not found.");

        var wantsAdmin = !string.IsNullOrWhiteSpace(dto.AdminEmail);
        var email = dto.AdminEmail?.Trim().ToLowerInvariant();
        if (wantsAdmin)
        {
            if (!email!.Contains('@') || email.Length > 200)
                throw new ValidationException("Enter a valid admin email.");
            if (string.IsNullOrWhiteSpace(dto.AdminPassword) || dto.AdminPassword.Length < 8)
                throw new ValidationException("The admin password must be at least 8 characters.");
            if (await _db.Users.AnyAsync(u => u.TenantId == tenantId && (u.PrimaryEmail == email || u.Email == email)))
                throw new ValidationException($"{email} already has a login in this tenant.");
        }

        var startMonth = dto.FiscalYearStartMonth ?? 7;
        if (startMonth is < 1 or > 12) throw new ValidationException("Fiscal year start month must be 1-12.");
        var currency = string.IsNullOrWhiteSpace(dto.Currency) ? "USD" : dto.Currency.Trim().ToUpperInvariant();
        if (currency.Length != 3 || !currency.All(char.IsLetter))
            throw new ValidationException("Currency must be a 3-letter ISO code, e.g. PKR.");

        var company = await _db.Companies.FirstOrDefaultAsync(c => c.TenantId == tenantId);
        var companyCreated = company == null;
        if (company == null)
        {
            company = new Company
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                CompanyName = tenant.TenantName,
                LegalName = tenant.TenantName,
                Country = tenant.Country ?? string.Empty,
                Currency = currency,
                IsActive = true,
                CreatedAt = DateTime.UtcNow,
                CreatedBy = actor,
            };
            _db.Companies.Add(company);
            await _db.SaveChangesAsync();
        }

        var seed = await _rbac.SeedTenantAsync(tenantId);

        // Posting needs a fiscal year, so a new company starts with the one covering today.
        string? yearCreated = null;
        if (!await _db.FiscalYears.AnyAsync(f => f.TenantId == tenantId))
        {
            var year = CurrentFiscalYear(DateTime.UtcNow.Date, startMonth);
            _db.FiscalYears.Add(new FiscalYear
            {
                Id = year.Id, FiscalYearId = year.Id, TenantId = tenantId, Name = year.Name,
                StartDate = year.Start, EndDate = year.End, Status = "Active", IsActive = true,
                CreatedAt = DateTime.UtcNow, CreatedBy = actor,
            });
            await _db.SaveChangesAsync();
            yearCreated = year.Name;
        }

        // A new company starts with the standard chart of accounts (digit-only codes) and its posting
        // defaults, so invoices and payments post straight away. Skipped when the tenant already has a chart.
        var chartAccounts = _accounting == null ? 0
            : await _accounting.SeedDefaultChartOfAccountsAsync(tenantId, Guid.TryParse(actor, out var actorId) ? actorId : Guid.Empty);

        Guid? adminId = null;
        if (wantsAdmin)
        {
            var role = await _db.Roles.FirstAsync(r => r.TenantId == tenantId && r.RoleName == RbacSeeder.Administrator);
            var isFirst = !await _db.Users.AnyAsync(u => u.TenantId == tenantId);
            var user = NewUser(tenantId, company.Id, email!, dto.AdminFirstName, dto.AdminLastName, dto.AdminPassword!, actor);
            user.IsTenantOwner = isFirst;
            _db.Users.Add(user);
            _db.UserRoles.Add(new UserRole
            {
                Id = Guid.NewGuid(), TenantId = tenantId, UserId = user.Id, RoleId = role.Id,
                AssignedAt = DateTime.UtcNow, IsActive = true, CreatedAt = DateTime.UtcNow, CreatedBy = actor,
            });
            await _db.SaveChangesAsync();
            adminId = user.Id;
        }

        return new TenantSetupResultDto
        {
            TenantId = tenantId,
            CompanyId = company.Id,
            CompanyCreated = companyCreated,
            PermissionsAdded = seed.PermissionsAdded,
            RolesCreated = seed.RolesCreated,
            FiscalYearCreated = yearCreated,
            ChartAccountsCreated = chartAccounts,
            AdminUserId = adminId,
            AdminEmail = wantsAdmin ? email : null,
        };
    }

    /// <summary>The fiscal year containing <paramref name="today"/>, e.g. FY 2026-27 for July-June.</summary>
    public static (Guid Id, string Name, DateTime Start, DateTime End) CurrentFiscalYear(DateTime today, int startMonth)
    {
        var startYear = today.Month >= startMonth ? today.Year : today.Year - 1;
        var start = new DateTime(startYear, startMonth, 1);
        var end = start.AddYears(1).AddDays(-1);
        var name = start.Year == end.Year ? $"FY {start.Year}" : $"FY {start.Year}-{end.Year % 100:00}";
        return (Guid.NewGuid(), name, start, end);
    }

    /// <summary>A user row with every NOT NULL column filled (the Users table predates nullable columns).</summary>
    public static User NewUser(Guid tenantId, Guid companyId, string email, string? firstName, string? lastName, string password, string? actor)
    {
        var (hash, salt) = PasswordHelper.HashPassword(password);
        firstName = string.IsNullOrWhiteSpace(firstName) ? email.Split('@')[0] : firstName.Trim();
        lastName = lastName?.Trim() ?? string.Empty;
        return new User
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            CompanyId = companyId,
            Username = email,
            Email = email,
            PrimaryEmail = email,
            FirstName = firstName,
            LastName = lastName,
            FullName = string.Join(' ', new[] { firstName, lastName }.Where(s => s.Length > 0)),
            Salutation = string.Empty, Gender = string.Empty, JobTitle = string.Empty, Department = string.Empty,
            Nationality = string.Empty, SecondaryEmail = string.Empty, PrimaryPhone = string.Empty,
            SecondaryPhone = string.Empty, MobilePhone = string.Empty, Fax = string.Empty, LinkedIn = string.Empty,
            Twitter = string.Empty, Facebook = string.Empty, Instagram = string.Empty,
            PreferredCommunicationMethod = string.Empty, LanguagePreference = "en", TimeZone = "UTC",
            PasswordHash = hash,
            PasswordSalt = salt,
            IsActive = true,
            Status = "Active",
            CreatedAt = DateTime.UtcNow,
            CreatedBy = actor,
        };
    }
}
