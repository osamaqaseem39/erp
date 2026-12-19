using ERP.Infrastructure.Database;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ERP.Infrastructure.Migrations;

/// <summary>Promotion rules/recommendations and incentive schemes/statements (Questech HRMS MoM §7).</summary>
[DbContext(typeof(ERPDbContext))]
[Migration("20261219120000_HrmPromotionsIncentives")]
public partial class HrmPromotionsIncentives : Migration
{
    private const string Audit = @"
    [TenantId] uniqueidentifier NOT NULL,
    [CreatedAt] datetime2 NOT NULL,
    [UpdatedAt] datetime2 NULL,
    [CreatedBy] nvarchar(max) NULL,
    [UpdatedBy] nvarchar(max) NULL,
    [IsActive] bit NOT NULL,";

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("IF SCHEMA_ID(N'HRM') IS NULL EXEC(N'CREATE SCHEMA [HRM]');");

        migrationBuilder.Sql($@"
IF OBJECT_ID(N'[HRM].[PromotionRules]', N'U') IS NULL
BEGIN
CREATE TABLE [HRM].[PromotionRules] (
    [Id] uniqueidentifier NOT NULL,{Audit}
    [CompanyId] uniqueidentifier NULL,
    [Name] nvarchar(200) NOT NULL,
    [Description] nvarchar(1000) NULL,
    [FromJobTitle] nvarchar(100) NULL,
    [ToJobTitle] nvarchar(100) NOT NULL,
    [ProposedGrade] nvarchar(50) NULL,
    [MinServiceMonths] int NOT NULL,
    [MinPerformanceRating] decimal(5,2) NULL,
    [MinCompletedTrainings] int NOT NULL,
    [SalaryIncreasePercent] decimal(7,2) NOT NULL,
    CONSTRAINT [PK_PromotionRules] PRIMARY KEY ([Id])
);
CREATE INDEX [IX_PromotionRules_TenantId] ON [HRM].[PromotionRules] ([TenantId]);
END");

        migrationBuilder.Sql($@"
IF OBJECT_ID(N'[HRM].[PromotionRecommendations]', N'U') IS NULL
BEGIN
CREATE TABLE [HRM].[PromotionRecommendations] (
    [Id] uniqueidentifier NOT NULL,{Audit}
    [CompanyId] uniqueidentifier NULL,
    [EmployeeId] uniqueidentifier NOT NULL,
    [PromotionRuleId] uniqueidentifier NOT NULL,
    [CurrentJobTitle] nvarchar(100) NULL,
    [ProposedJobTitle] nvarchar(100) NOT NULL,
    [ProposedGrade] nvarchar(50) NULL,
    [CurrentSalary] decimal(18,2) NULL,
    [ProposedSalary] decimal(18,2) NULL,
    [ServiceMonths] int NOT NULL,
    [LatestRating] decimal(5,2) NULL,
    [CompletedTrainings] int NOT NULL,
    [Rationale] nvarchar(2000) NOT NULL,
    [Status] nvarchar(20) NOT NULL,
    [EffectiveDate] datetime2 NULL,
    [DecidedBy] nvarchar(max) NULL,
    [DecidedAt] datetime2 NULL,
    [DecisionNotes] nvarchar(1000) NULL,
    CONSTRAINT [PK_PromotionRecommendations] PRIMARY KEY ([Id]),
    CONSTRAINT [FK_PromotionRecommendations_Employees_EmployeeId] FOREIGN KEY ([EmployeeId]) REFERENCES [dbo].[Employees] ([Id]),
    CONSTRAINT [FK_PromotionRecommendations_PromotionRules_PromotionRuleId] FOREIGN KEY ([PromotionRuleId]) REFERENCES [HRM].[PromotionRules] ([Id])
);
CREATE INDEX [IX_PromotionRecommendations_EmployeeId] ON [HRM].[PromotionRecommendations] ([EmployeeId]);
CREATE INDEX [IX_PromotionRecommendations_PromotionRuleId] ON [HRM].[PromotionRecommendations] ([PromotionRuleId]);
CREATE INDEX [IX_PromotionRecommendations_TenantId_Status] ON [HRM].[PromotionRecommendations] ([TenantId], [Status]);
END");

        migrationBuilder.Sql($@"
IF OBJECT_ID(N'[HRM].[IncentiveSchemes]', N'U') IS NULL
BEGIN
CREATE TABLE [HRM].[IncentiveSchemes] (
    [Id] uniqueidentifier NOT NULL,{Audit}
    [CompanyId] uniqueidentifier NULL,
    [Name] nvarchar(200) NOT NULL,
    [SchemeType] nvarchar(30) NOT NULL,
    [CalculationMethod] nvarchar(30) NOT NULL,
    [TargetValue] decimal(18,2) NOT NULL,
    [Rate] decimal(9,4) NOT NULL,
    [FixedAmount] decimal(18,2) NOT NULL,
    [CapAmount] decimal(18,2) NULL,
    [AllowOverAchievement] bit NOT NULL,
    [AutoApprove] bit NOT NULL,
    [AutoApproveLimit] decimal(18,2) NULL,
    [ValidFrom] datetime2 NULL,
    [ValidTo] datetime2 NULL,
    CONSTRAINT [PK_IncentiveSchemes] PRIMARY KEY ([Id])
);
CREATE INDEX [IX_IncentiveSchemes_TenantId] ON [HRM].[IncentiveSchemes] ([TenantId]);
END");

        migrationBuilder.Sql($@"
IF OBJECT_ID(N'[HRM].[IncentiveStatements]', N'U') IS NULL
BEGIN
CREATE TABLE [HRM].[IncentiveStatements] (
    [Id] uniqueidentifier NOT NULL,{Audit}
    [CompanyId] uniqueidentifier NULL,
    [IncentiveSchemeId] uniqueidentifier NOT NULL,
    [EmployeeId] uniqueidentifier NOT NULL,
    [PeriodStart] datetime2 NOT NULL,
    [PeriodEnd] datetime2 NOT NULL,
    [TargetValue] decimal(18,2) NOT NULL,
    [AchievedValue] decimal(18,2) NOT NULL,
    [AchievementPercent] decimal(9,2) NOT NULL,
    [Amount] decimal(18,2) NOT NULL,
    [Status] nvarchar(20) NOT NULL,
    [AutoApproved] bit NOT NULL,
    [Notes] nvarchar(1000) NULL,
    [DecidedBy] nvarchar(max) NULL,
    [DecidedAt] datetime2 NULL,
    CONSTRAINT [PK_IncentiveStatements] PRIMARY KEY ([Id]),
    CONSTRAINT [FK_IncentiveStatements_Employees_EmployeeId] FOREIGN KEY ([EmployeeId]) REFERENCES [dbo].[Employees] ([Id]),
    CONSTRAINT [FK_IncentiveStatements_IncentiveSchemes_IncentiveSchemeId] FOREIGN KEY ([IncentiveSchemeId]) REFERENCES [HRM].[IncentiveSchemes] ([Id])
);
CREATE INDEX [IX_IncentiveStatements_EmployeeId] ON [HRM].[IncentiveStatements] ([EmployeeId]);
CREATE INDEX [IX_IncentiveStatements_IncentiveSchemeId] ON [HRM].[IncentiveStatements] ([IncentiveSchemeId]);
CREATE INDEX [IX_IncentiveStatements_TenantId_EmployeeId_IncentiveSchemeId] ON [HRM].[IncentiveStatements] ([TenantId], [EmployeeId], [IncentiveSchemeId]);
END");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(@"
DROP TABLE IF EXISTS [HRM].[IncentiveStatements];
DROP TABLE IF EXISTS [HRM].[IncentiveSchemes];
DROP TABLE IF EXISTS [HRM].[PromotionRecommendations];
DROP TABLE IF EXISTS [HRM].[PromotionRules];");
    }
}
