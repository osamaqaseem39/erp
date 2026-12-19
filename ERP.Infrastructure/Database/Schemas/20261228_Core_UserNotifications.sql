-- QAAE §5: in-app notifications for approval steps (with best-effort email). Idempotent.
IF SCHEMA_ID(N'Core') IS NULL EXEC(N'CREATE SCHEMA [Core]');

IF OBJECT_ID(N'[Core].[UserNotifications]', N'U') IS NULL
BEGIN
    CREATE TABLE [Core].[UserNotifications] (
        [Id] uniqueidentifier NOT NULL CONSTRAINT [PK_Core_UserNotifications] PRIMARY KEY,
        [TenantId] uniqueidentifier NOT NULL,
        [UserId] uniqueidentifier NOT NULL,
        [Kind] nvarchar(40) NOT NULL,
        [Title] nvarchar(300) NOT NULL,
        [Body] nvarchar(2000) NULL,
        [Link] nvarchar(300) NULL,
        [ApprovalRequestId] uniqueidentifier NULL,
        [DocumentType] nvarchar(50) NULL,
        [DocumentId] uniqueidentifier NULL,
        [ReadAt] datetime2 NULL,
        [EmailStatus] nvarchar(20) NOT NULL CONSTRAINT [DF_Core_UserNotifications_EmailStatus] DEFAULT N'Pending',
        [EmailAttempts] int NOT NULL CONSTRAINT [DF_Core_UserNotifications_EmailAttempts] DEFAULT 0,
        [EmailedAt] datetime2 NULL,
        [IsActive] bit NOT NULL CONSTRAINT [DF_Core_UserNotifications_IsActive] DEFAULT 1,
        [CreatedAt] datetime2 NOT NULL CONSTRAINT [DF_Core_UserNotifications_CreatedAt] DEFAULT SYSUTCDATETIME(),
        [UpdatedAt] datetime2 NULL,
        [CreatedBy] nvarchar(max) NULL,
        [UpdatedBy] nvarchar(max) NULL
    );
END;

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Core_UserNotifications_User' AND object_id = OBJECT_ID(N'[Core].[UserNotifications]'))
    CREATE INDEX [IX_Core_UserNotifications_User] ON [Core].[UserNotifications] ([TenantId], [UserId], [ReadAt]);

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Core_UserNotifications_Email' AND object_id = OBJECT_ID(N'[Core].[UserNotifications]'))
    CREATE INDEX [IX_Core_UserNotifications_Email] ON [Core].[UserNotifications] ([EmailStatus], [CreatedAt]);
