using ERP.Infrastructure.Database;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ERP.Infrastructure.Migrations;

/// <summary>Central approval engine tables (QAAE, Questech HRMS baseline MoM §5).</summary>
[DbContext(typeof(ERPDbContext))]
[Migration("20261219130000_CoreApprovalEngine")]
public partial class CoreApprovalEngine : Migration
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
        migrationBuilder.Sql("IF SCHEMA_ID(N'Core') IS NULL EXEC(N'CREATE SCHEMA [Core]');");

        migrationBuilder.Sql($@"
IF OBJECT_ID(N'[Core].[ApprovalWorkflows]', N'U') IS NULL
BEGIN
CREATE TABLE [Core].[ApprovalWorkflows] (
    [Id] uniqueidentifier NOT NULL,{Audit}
    [CompanyId] uniqueidentifier NULL,
    [DocumentType] nvarchar(100) NOT NULL,
    [Name] nvarchar(200) NOT NULL,
    [Version] int NOT NULL,
    [AutoApproveMaxAmount] decimal(18,2) NULL,
    [StepDueHours] int NULL,
    CONSTRAINT [PK_ApprovalWorkflows] PRIMARY KEY ([Id])
);
CREATE INDEX [IX_ApprovalWorkflows_TenantId_DocumentType] ON [Core].[ApprovalWorkflows] ([TenantId], [DocumentType]);
END");

        migrationBuilder.Sql($@"
IF OBJECT_ID(N'[Core].[ApprovalWorkflowSteps]', N'U') IS NULL
BEGIN
CREATE TABLE [Core].[ApprovalWorkflowSteps] (
    [Id] uniqueidentifier NOT NULL,{Audit}
    [ApprovalWorkflowId] uniqueidentifier NOT NULL,
    [Sequence] int NOT NULL,
    [Name] nvarchar(200) NOT NULL,
    [ApproverType] nvarchar(20) NOT NULL,
    [ApproverUserId] uniqueidentifier NULL,
    [ApproverRole] nvarchar(100) NULL,
    [MinAmount] decimal(18,2) NULL,
    CONSTRAINT [PK_ApprovalWorkflowSteps] PRIMARY KEY ([Id]),
    CONSTRAINT [FK_ApprovalWorkflowSteps_ApprovalWorkflows_ApprovalWorkflowId] FOREIGN KEY ([ApprovalWorkflowId]) REFERENCES [Core].[ApprovalWorkflows] ([Id]) ON DELETE CASCADE
);
CREATE INDEX [IX_ApprovalWorkflowSteps_ApprovalWorkflowId] ON [Core].[ApprovalWorkflowSteps] ([ApprovalWorkflowId]);
END");

        migrationBuilder.Sql($@"
IF OBJECT_ID(N'[Core].[ApprovalRequests]', N'U') IS NULL
BEGIN
CREATE TABLE [Core].[ApprovalRequests] (
    [Id] uniqueidentifier NOT NULL,{Audit}
    [CompanyId] uniqueidentifier NULL,
    [DocumentType] nvarchar(100) NOT NULL,
    [DocumentId] uniqueidentifier NOT NULL,
    [Title] nvarchar(300) NOT NULL,
    [Summary] nvarchar(2000) NULL,
    [Amount] decimal(18,2) NULL,
    [RequestedByUserId] uniqueidentifier NOT NULL,
    [ApprovalWorkflowId] uniqueidentifier NULL,
    [WorkflowVersion] int NOT NULL,
    [StepsJson] nvarchar(max) NOT NULL,
    [CurrentStepIndex] int NOT NULL,
    [Status] nvarchar(20) NOT NULL,
    [SubmittedAt] datetime2 NOT NULL,
    [CurrentStepDueAt] datetime2 NULL,
    [CompletedAt] datetime2 NULL,
    CONSTRAINT [PK_ApprovalRequests] PRIMARY KEY ([Id])
);
CREATE INDEX [IX_ApprovalRequests_TenantId_Status] ON [Core].[ApprovalRequests] ([TenantId], [Status]);
CREATE INDEX [IX_ApprovalRequests_TenantId_DocumentType_DocumentId] ON [Core].[ApprovalRequests] ([TenantId], [DocumentType], [DocumentId]);
CREATE INDEX [IX_ApprovalRequests_TenantId_RequestedByUserId] ON [Core].[ApprovalRequests] ([TenantId], [RequestedByUserId]);
END");

        migrationBuilder.Sql($@"
IF OBJECT_ID(N'[Core].[ApprovalActions]', N'U') IS NULL
BEGIN
CREATE TABLE [Core].[ApprovalActions] (
    [Id] uniqueidentifier NOT NULL,{Audit}
    [ApprovalRequestId] uniqueidentifier NOT NULL,
    [StepIndex] int NOT NULL,
    [StepName] nvarchar(200) NULL,
    [Action] nvarchar(20) NOT NULL,
    [ActorUserId] uniqueidentifier NULL,
    [OnBehalfOfUserId] uniqueidentifier NULL,
    [Comments] nvarchar(2000) NULL,
    [At] datetime2 NOT NULL,
    CONSTRAINT [PK_ApprovalActions] PRIMARY KEY ([Id]),
    CONSTRAINT [FK_ApprovalActions_ApprovalRequests_ApprovalRequestId] FOREIGN KEY ([ApprovalRequestId]) REFERENCES [Core].[ApprovalRequests] ([Id]) ON DELETE CASCADE
);
CREATE INDEX [IX_ApprovalActions_ApprovalRequestId] ON [Core].[ApprovalActions] ([ApprovalRequestId]);
CREATE INDEX [IX_ApprovalActions_TenantId_ActorUserId] ON [Core].[ApprovalActions] ([TenantId], [ActorUserId]);
END");

        migrationBuilder.Sql($@"
IF OBJECT_ID(N'[Core].[ApprovalDelegations]', N'U') IS NULL
BEGIN
CREATE TABLE [Core].[ApprovalDelegations] (
    [Id] uniqueidentifier NOT NULL,{Audit}
    [FromUserId] uniqueidentifier NOT NULL,
    [ToUserId] uniqueidentifier NOT NULL,
    [StartsAt] datetime2 NOT NULL,
    [EndsAt] datetime2 NOT NULL,
    [Reason] nvarchar(500) NULL,
    CONSTRAINT [PK_ApprovalDelegations] PRIMARY KEY ([Id])
);
CREATE INDEX [IX_ApprovalDelegations_TenantId_ToUserId] ON [Core].[ApprovalDelegations] ([TenantId], [ToUserId]);
END");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(@"
DROP TABLE IF EXISTS [Core].[ApprovalActions];
DROP TABLE IF EXISTS [Core].[ApprovalRequests];
DROP TABLE IF EXISTS [Core].[ApprovalWorkflowSteps];
DROP TABLE IF EXISTS [Core].[ApprovalWorkflows];
DROP TABLE IF EXISTS [Core].[ApprovalDelegations];");
    }
}
