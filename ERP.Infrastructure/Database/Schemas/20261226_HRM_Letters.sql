-- Questech HRMS §4: HR letter templates and generated letters (issued after QAAE approval). Idempotent.
IF SCHEMA_ID(N'HRM') IS NULL EXEC(N'CREATE SCHEMA [HRM]');

IF OBJECT_ID(N'[HRM].[LetterTemplates]', N'U') IS NULL
BEGIN
    CREATE TABLE [HRM].[LetterTemplates] (
        [Id] uniqueidentifier NOT NULL CONSTRAINT [PK_HRM_LetterTemplates] PRIMARY KEY,
        [TenantId] uniqueidentifier NOT NULL,
        [Name] nvarchar(150) NOT NULL,
        [LetterType] nvarchar(30) NOT NULL,
        [Subject] nvarchar(300) NOT NULL,
        [Body] nvarchar(max) NOT NULL,
        [RequiresApproval] bit NOT NULL CONSTRAINT [DF_HRM_LetterTemplates_Approval] DEFAULT 1,
        [IsActive] bit NOT NULL CONSTRAINT [DF_HRM_LetterTemplates_IsActive] DEFAULT 1,
        [CreatedAt] datetime2 NOT NULL CONSTRAINT [DF_HRM_LetterTemplates_CreatedAt] DEFAULT SYSUTCDATETIME(),
        [UpdatedAt] datetime2 NULL,
        [CreatedBy] nvarchar(max) NULL,
        [UpdatedBy] nvarchar(max) NULL
    );
    CREATE UNIQUE INDEX [UX_HRM_LetterTemplates_Tenant_Name] ON [HRM].[LetterTemplates]([TenantId], [Name]);
END

IF OBJECT_ID(N'[HRM].[HrLetters]', N'U') IS NULL
BEGIN
    CREATE TABLE [HRM].[HrLetters] (
        [Id] uniqueidentifier NOT NULL CONSTRAINT [PK_HRM_HrLetters] PRIMARY KEY,
        [TenantId] uniqueidentifier NOT NULL,
        [EmployeeId] uniqueidentifier NOT NULL,
        [TemplateId] uniqueidentifier NULL,
        [LetterNumber] nvarchar(40) NOT NULL,
        [LetterType] nvarchar(30) NOT NULL,
        [Subject] nvarchar(500) NOT NULL,
        [Body] nvarchar(max) NOT NULL,
        [Status] nvarchar(30) NOT NULL,
        [IssuedAt] datetime2 NULL,
        [IssuedBy] nvarchar(100) NULL,
        [Notes] nvarchar(2000) NULL,
        [IsActive] bit NOT NULL CONSTRAINT [DF_HRM_HrLetters_IsActive] DEFAULT 1,
        [CreatedAt] datetime2 NOT NULL CONSTRAINT [DF_HRM_HrLetters_CreatedAt] DEFAULT SYSUTCDATETIME(),
        [UpdatedAt] datetime2 NULL,
        [CreatedBy] nvarchar(max) NULL,
        [UpdatedBy] nvarchar(max) NULL,
        CONSTRAINT [FK_HRM_HrLetters_Employees] FOREIGN KEY ([EmployeeId]) REFERENCES [dbo].[Employees]([Id])
    );
    CREATE UNIQUE INDEX [UX_HRM_HrLetters_Tenant_Number] ON [HRM].[HrLetters]([TenantId], [LetterNumber]);
    CREATE INDEX [IX_HRM_HrLetters_Tenant_Employee] ON [HRM].[HrLetters]([TenantId], [EmployeeId]);
END
