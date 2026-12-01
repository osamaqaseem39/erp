using System.Text.RegularExpressions;
using ERP.Infrastructure.Database;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ERP.Infrastructure.Migrations;

/// <summary>
/// Chart of accounts control fields, journal idempotency and dated account defaults.
/// The SQL lives in Database/Schemas/20261201_Finance_GL_Controls.sql, which the startup
/// script runner also applies; it is idempotent and handles tables in dbo or Finance.
/// </summary>
[DbContext(typeof(ERPDbContext))]
[Migration("20261201120000_ChartOfAccountsControl")]
public partial class ChartOfAccountsControl : Migration
{
    private const string Script = "20261201_Finance_GL_Controls.sql";

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        foreach (var batch in Regex.Split(LoadSql(), @"^\s*GO\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase))
            if (!string.IsNullOrWhiteSpace(batch))
                migrationBuilder.Sql(batch);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
    }

    private static string LoadSql()
    {
        var baseDir = Path.GetDirectoryName(typeof(ChartOfAccountsControl).Assembly.Location) ?? AppContext.BaseDirectory;
        var cwd = Directory.GetCurrentDirectory();
        var candidates = new[]
        {
            Path.Combine(baseDir, "Database", "Schemas", Script),
            Path.Combine(baseDir, "..", "..", "..", "..", "ERP.Infrastructure", "Database", "Schemas", Script),
            Path.Combine(cwd, "ERP.Infrastructure", "Database", "Schemas", Script),
            Path.Combine(cwd, "Database", "Schemas", Script),
        };
        foreach (var c in candidates)
            if (File.Exists(Path.GetFullPath(c)))
                return File.ReadAllText(Path.GetFullPath(c));
        throw new FileNotFoundException($"Schema script not found: {Script}");
    }
}
