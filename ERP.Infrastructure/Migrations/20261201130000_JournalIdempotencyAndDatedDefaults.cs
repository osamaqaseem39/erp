using ERP.Infrastructure.Database;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ERP.Infrastructure.Migrations;

/// <summary>
/// Journals.IdempotencyKey (retries return the first journal) and AccountDefaults.EffectiveFrom
/// (dated purpose → account mappings). Idempotent.
/// </summary>
[DbContext(typeof(ERPDbContext))]
[Migration("20261201130000_JournalIdempotencyAndDatedDefaults")]
public partial class JournalIdempotencyAndDatedDefaults : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(@"
IF COL_LENGTH('dbo.Journals', 'IdempotencyKey') IS NULL
    ALTER TABLE dbo.Journals ADD IdempotencyKey nvarchar(100) NULL;
IF COL_LENGTH('dbo.AccountDefaults', 'EffectiveFrom') IS NULL
    ALTER TABLE dbo.AccountDefaults ADD EffectiveFrom datetime2 NULL;
");
        migrationBuilder.Sql(@"
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_Journals_TenantId_IdempotencyKey' AND object_id = OBJECT_ID('dbo.Journals'))
    CREATE UNIQUE INDEX IX_Journals_TenantId_IdempotencyKey ON dbo.Journals (TenantId, IdempotencyKey) WHERE IdempotencyKey IS NOT NULL;
");
        // Replace the one-mapping-per-purpose unique index (whatever its name) with one that allows dated history.
        migrationBuilder.Sql(@"
DECLARE @sql nvarchar(max) = N'';
SELECT @sql += N'DROP INDEX ' + QUOTENAME(i.name) + N' ON dbo.AccountDefaults;'
FROM sys.indexes i
WHERE i.object_id = OBJECT_ID('dbo.AccountDefaults') AND i.is_unique = 1 AND i.is_primary_key = 0
  AND i.name <> 'IX_AccountDefaults_TenantId_Purpose_EffectiveFrom'
  AND EXISTS (SELECT 1 FROM sys.index_columns ic JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
              WHERE ic.object_id = i.object_id AND ic.index_id = i.index_id AND c.name = 'Purpose');
EXEC sp_executesql @sql;
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_AccountDefaults_TenantId_Purpose_EffectiveFrom' AND object_id = OBJECT_ID('dbo.AccountDefaults'))
    CREATE UNIQUE INDEX IX_AccountDefaults_TenantId_Purpose_EffectiveFrom ON dbo.AccountDefaults (TenantId, Purpose, EffectiveFrom);
");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
    }
}
