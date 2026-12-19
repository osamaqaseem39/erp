-- Questech HRMS §4: resignation / separation with exit clearance (approved through QAAE). Idempotent.
IF SCHEMA_ID(N'HRM') IS NULL EXEC(N'CREATE SCHEMA [HRM]');

IF OBJECT_ID(N'[HRM].[EmployeeSeparations]', N'U') IS NULL
BEGIN
    CREATE TABLE [HRM].[EmployeeSeparations] (
        [Id] uniqueidentifier NOT NULL CONSTRAINT [PK_HRM_EmployeeSeparations] PRIMARY KEY,
        [TenantId] uniqueidentifier NOT NULL,
        [EmployeeId] uniqueidentifier NOT NULL,
        [SeparationNumber] nvarchar(40) NOT NULL,
        [SeparationType] nvarchar(30) NOT NULL,
        [NoticeDate] datetime2 NOT NULL,
        [NoticePeriodDays] int NOT NULL,
        [LastWorkingDay] datetime2 NOT NULL,
        [Reason] nvarchar(1000) NULL,
        [Status] nvarchar(30) NOT NULL,
        [EligibleForRehire] bit NOT NULL CONSTRAINT [DF_HRM_Separations_Rehire] DEFAULT 1,
        [ApprovedAt] datetime2 NULL,
        [CompletedAt] datetime2 NULL,
        [ExitInterviewNotes] nvarchar(4000) NULL,
        [Notes] nvarchar(2000) NULL,
        [IsActive] bit NOT NULL CONSTRAINT [DF_HRM_Separations_IsActive] DEFAULT 1,
        [CreatedAt] datetime2 NOT NULL CONSTRAINT [DF_HRM_Separations_CreatedAt] DEFAULT SYSUTCDATETIME(),
        [UpdatedAt] datetime2 NULL,
        [CreatedBy] nvarchar(max) NULL,
        [UpdatedBy] nvarchar(max) NULL,
        CONSTRAINT [FK_HRM_Separations_Employees] FOREIGN KEY ([EmployeeId]) REFERENCES [dbo].[Employees]([Id])
    );
    CREATE UNIQUE INDEX [UX_HRM_Separations_Tenant_Number] ON [HRM].[EmployeeSeparations]([TenantId], [SeparationNumber]);
    CREATE INDEX [IX_HRM_Separations_Tenant_Employee] ON [HRM].[EmployeeSeparations]([TenantId], [EmployeeId]);
END

IF OBJECT_ID(N'[HRM].[SeparationClearanceItems]', N'U') IS NULL
BEGIN
    CREATE TABLE [HRM].[SeparationClearanceItems] (
        [Id] uniqueidentifier NOT NULL CONSTRAINT [PK_HRM_SeparationClearanceItems] PRIMARY KEY,
        [TenantId] uniqueidentifier NOT NULL,
        [SeparationId] uniqueidentifier NOT NULL,
        [Sequence] int NOT NULL,
        [Department] nvarchar(60) NOT NULL,
        [Item] nvarchar(300) NOT NULL,
        [Status] nvarchar(20) NOT NULL,
        [ClearedBy] nvarchar(100) NULL,
        [ClearedAt] datetime2 NULL,
        [Remarks] nvarchar(1000) NULL,
        [IsActive] bit NOT NULL CONSTRAINT [DF_HRM_Clearance_IsActive] DEFAULT 1,
        [CreatedAt] datetime2 NOT NULL CONSTRAINT [DF_HRM_Clearance_CreatedAt] DEFAULT SYSUTCDATETIME(),
        [UpdatedAt] datetime2 NULL,
        [CreatedBy] nvarchar(max) NULL,
        [UpdatedBy] nvarchar(max) NULL,
        CONSTRAINT [FK_HRM_Clearance_Separations] FOREIGN KEY ([SeparationId]) REFERENCES [HRM].[EmployeeSeparations]([Id]) ON DELETE CASCADE
    );
    CREATE INDEX [IX_HRM_Clearance_Separation] ON [HRM].[SeparationClearanceItems]([SeparationId]);
END
