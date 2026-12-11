using ERP.Infrastructure.Database;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ERP.Infrastructure.Migrations;

/// <summary>Persist the company's currency (QA ORG-001: it was ignored by EF, so saves silently reverted to USD).</summary>
[DbContext(typeof(ERPDbContext))]
[Migration("20261204120000_CompanyCurrency")]
public partial class CompanyCurrency : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(@"
IF COL_LENGTH('Core.Companies', 'Currency') IS NULL
    ALTER TABLE [Core].[Companies] ADD [Currency] nvarchar(3) NOT NULL CONSTRAINT [DF_Companies_Currency] DEFAULT N'USD';");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(@"
IF COL_LENGTH('Core.Companies', 'Currency') IS NOT NULL
BEGIN
    ALTER TABLE [Core].[Companies] DROP CONSTRAINT IF EXISTS [DF_Companies_Currency];
    ALTER TABLE [Core].[Companies] DROP COLUMN [Currency];
END");
    }
}
