-- Questech HRMS: promotions & incentives (MoM §7) and central approval engine QAAE (MoM §5).
-- Idempotent; runs on every API startup. Same SQL as migrations 20261219120000 / 20261219130000.

IF SCHEMA_ID(N'Core') IS NULL EXEC(N'CREATE SCHEMA [Core]');

IF OBJECT_ID(N'[Core].[ApprovalWorkflows]', N'U') IS NULL
BEGIN
CREATE TABLE [Core].[ApprovalWorkflows] (
    [Id] uniqueidentifier NOT NULL,
    [TenantId] uniqueidentifier NOT NULL,
    [CreatedAt] datetime2 NOT NULL,
    [UpdatedAt] datetime2 NULL,
    [CreatedBy] nvarchar(max) NULL,
    [UpdatedBy] nvarchar(max) NULL,
    [IsActive] bit NOT NULL,
    [CompanyId] uniqueidentifier NULL,
    [DocumentType] nvarchar(100) NOT NULL,
    [Name] nvarchar(200) NOT NULL,
    [Version] int NOT NULL,
    [AutoApproveMaxAmount] decimal(18,2) NULL,
    [StepDueHours] int NULL,
    CONSTRAINT [PK_ApprovalWorkflows] PRIMARY KEY ([Id])
);
CREATE INDEX [IX_ApprovalWorkflows_TenantId_DocumentType] ON [Core].[ApprovalWorkflows] ([TenantId], [DocumentType]);
END

IF OBJECT_ID(N'[Core].[ApprovalWorkflowSteps]', N'U') IS NULL
BEGIN
CREATE TABLE [Core].[ApprovalWorkflowSteps] (
    [Id] uniqueidentifier NOT NULL,
    [TenantId] uniqueidentifier NOT NULL,
    [CreatedAt] datetime2 NOT NULL,
    [UpdatedAt] datetime2 NULL,
    [CreatedBy] nvarchar(max) NULL,
    [UpdatedBy] nvarchar(max) NULL,
    [IsActive] bit NOT NULL,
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
END

IF OBJECT_ID(N'[Core].[ApprovalRequests]', N'U') IS NULL
BEGIN
CREATE TABLE [Core].[ApprovalRequests] (
    [Id] uniqueidentifier NOT NULL,
    [TenantId] uniqueidentifier NOT NULL,
    [CreatedAt] datetime2 NOT NULL,
    [UpdatedAt] datetime2 NULL,
    [CreatedBy] nvarchar(max) NULL,
    [UpdatedBy] nvarchar(max) NULL,
    [IsActive] bit NOT NULL,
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
END

IF OBJECT_ID(N'[Core].[ApprovalActions]', N'U') IS NULL
BEGIN
CREATE TABLE [Core].[ApprovalActions] (
    [Id] uniqueidentifier NOT NULL,
    [TenantId] uniqueidentifier NOT NULL,
    [CreatedAt] datetime2 NOT NULL,
    [UpdatedAt] datetime2 NULL,
    [CreatedBy] nvarchar(max) NULL,
    [UpdatedBy] nvarchar(max) NULL,
    [IsActive] bit NOT NULL,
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
END

IF OBJECT_ID(N'[Core].[ApprovalDelegations]', N'U') IS NULL
BEGIN
CREATE TABLE [Core].[ApprovalDelegations] (
    [Id] uniqueidentifier NOT NULL,
    [TenantId] uniqueidentifier NOT NULL,
    [CreatedAt] datetime2 NOT NULL,
    [UpdatedAt] datetime2 NULL,
    [CreatedBy] nvarchar(max) NULL,
    [UpdatedBy] nvarchar(max) NULL,
    [IsActive] bit NOT NULL,
    [FromUserId] uniqueidentifier NOT NULL,
    [ToUserId] uniqueidentifier NOT NULL,
    [StartsAt] datetime2 NOT NULL,
    [EndsAt] datetime2 NOT NULL,
    [Reason] nvarchar(500) NULL,
    CONSTRAINT [PK_ApprovalDelegations] PRIMARY KEY ([Id])
);
CREATE INDEX [IX_ApprovalDelegations_TenantId_ToUserId] ON [Core].[ApprovalDelegations] ([TenantId], [ToUserId]);
END

IF SCHEMA_ID(N'HRM') IS NULL EXEC(N'CREATE SCHEMA [HRM]');

IF OBJECT_ID(N'[HRM].[PromotionRules]', N'U') IS NULL
BEGIN
CREATE TABLE [HRM].[PromotionRules] (
    [Id] uniqueidentifier NOT NULL,
    [TenantId] uniqueidentifier NOT NULL,
    [CreatedAt] datetime2 NOT NULL,
    [UpdatedAt] datetime2 NULL,
    [CreatedBy] nvarchar(max) NULL,
    [UpdatedBy] nvarchar(max) NULL,
    [IsActive] bit NOT NULL,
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
END

IF OBJECT_ID(N'[HRM].[PromotionRecommendations]', N'U') IS NULL
BEGIN
CREATE TABLE [HRM].[PromotionRecommendations] (
    [Id] uniqueidentifier NOT NULL,
    [TenantId] uniqueidentifier NOT NULL,
    [CreatedAt] datetime2 NOT NULL,
    [UpdatedAt] datetime2 NULL,
    [CreatedBy] nvarchar(max) NULL,
    [UpdatedBy] nvarchar(max) NULL,
    [IsActive] bit NOT NULL,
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
END

IF OBJECT_ID(N'[HRM].[IncentiveSchemes]', N'U') IS NULL
BEGIN
CREATE TABLE [HRM].[IncentiveSchemes] (
    [Id] uniqueidentifier NOT NULL,
    [TenantId] uniqueidentifier NOT NULL,
    [CreatedAt] datetime2 NOT NULL,
    [UpdatedAt] datetime2 NULL,
    [CreatedBy] nvarchar(max) NULL,
    [UpdatedBy] nvarchar(max) NULL,
    [IsActive] bit NOT NULL,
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
END

IF OBJECT_ID(N'[HRM].[IncentiveStatements]', N'U') IS NULL
BEGIN
CREATE TABLE [HRM].[IncentiveStatements] (
    [Id] uniqueidentifier NOT NULL,
    [TenantId] uniqueidentifier NOT NULL,
    [CreatedAt] datetime2 NOT NULL,
    [UpdatedAt] datetime2 NULL,
    [CreatedBy] nvarchar(max) NULL,
    [UpdatedBy] nvarchar(max) NULL,
    [IsActive] bit NOT NULL,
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
END
