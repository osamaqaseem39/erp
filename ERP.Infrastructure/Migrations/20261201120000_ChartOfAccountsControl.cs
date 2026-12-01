using ERP.Infrastructure.Database;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ERP.Infrastructure.Migrations;

/// <summary>
/// Chart of accounts: normal balance (contra accounts), control type (subledger-owned
/// accounts manual journals can't touch) and sibling sort order. Idempotent.
/// </summary>
[DbContext(typeof(ERPDbContext))]
[Migration("20261201120000_ChartOfAccountsControl")]
public partial class ChartOfAccountsControl : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(@"
IF COL_LENGTH('dbo.ChartOfAccounts', 'NormalBalance') IS NULL
    ALTER TABLE dbo.ChartOfAccounts ADD NormalBalance nvarchar(10) NULL;
IF COL_LENGTH('dbo.ChartOfAccounts', 'ControlType') IS NULL
    ALTER TABLE dbo.ChartOfAccounts ADD ControlType nvarchar(30) NULL;
IF COL_LENGTH('dbo.ChartOfAccounts', 'SortOrder') IS NULL
    ALTER TABLE dbo.ChartOfAccounts ADD SortOrder int NOT NULL CONSTRAINT DF_ChartOfAccounts_SortOrder DEFAULT 0;
");
        // Backfill normal balance from type, and sort order from code within each parent.
        migrationBuilder.Sql(@"
UPDATE dbo.ChartOfAccounts
SET NormalBalance = CASE WHEN LOWER(AccountType) IN ('asset', 'expense') THEN 'Debit' ELSE 'Credit' END
WHERE NormalBalance IS NULL;

;WITH o AS (
    SELECT AccountId, ROW_NUMBER() OVER (PARTITION BY TenantId, ParentAccountId ORDER BY AccountCode) AS rn
    FROM dbo.ChartOfAccounts
)
UPDATE c SET SortOrder = o.rn
FROM dbo.ChartOfAccounts c JOIN o ON o.AccountId = c.AccountId
WHERE c.SortOrder = 0;
");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
    }
}
