-- Questech baseline §10: transparent, auditable task scoring. Idempotent.
IF COL_LENGTH(N'WS.Tasks', N'AssignedAt') IS NULL ALTER TABLE [WS].[Tasks] ADD [AssignedAt] datetime2 NULL;
IF COL_LENGTH(N'WS.Tasks', N'ReopenCount') IS NULL ALTER TABLE [WS].[Tasks] ADD [ReopenCount] int NOT NULL CONSTRAINT [DF_WS_Tasks_ReopenCount] DEFAULT 0;
GO

IF OBJECT_ID(N'[WS].[TaskScores]', N'U') IS NULL
BEGIN
    CREATE TABLE [WS].[TaskScores] (
        [Id] uniqueidentifier NOT NULL CONSTRAINT [PK_WS_TaskScores] PRIMARY KEY,
        [TenantId] uniqueidentifier NOT NULL,
        [TaskId] uniqueidentifier NOT NULL CONSTRAINT [FK_WS_TaskScores_Task] REFERENCES [WS].[Tasks]([Id]),
        [UserId] uniqueidentifier NOT NULL,
        [Timeliness] decimal(5,1) NOT NULL,
        [Quality] decimal(5,1) NOT NULL,
        [FirstPass] decimal(5,1) NOT NULL,
        [Score] decimal(5,1) NOT NULL,
        [Weight] int NOT NULL,
        [QualityRating] int NOT NULL,
        [DaysLate] int NOT NULL,
        [DelayExcused] bit NOT NULL,
        [ExcuseReason] nvarchar(500) NULL,
        [Reopens] int NOT NULL,
        [Explanation] nvarchar(1000) NOT NULL,
        [ScoredAt] datetime2 NOT NULL,
        [ScoredByUserId] uniqueidentifier NOT NULL,
        [Status] nvarchar(20) NOT NULL,
        [RevisionReason] nvarchar(500) NULL,
        [SupersedesId] uniqueidentifier NULL,
        [DisputeNote] nvarchar(1000) NULL,
        [DisputedAt] datetime2 NULL,
        [IsActive] bit NOT NULL CONSTRAINT [DF_WS_TaskScores_IsActive] DEFAULT 1,
        [CreatedAt] datetime2 NOT NULL CONSTRAINT [DF_WS_TaskScores_CreatedAt] DEFAULT SYSUTCDATETIME(),
        [UpdatedAt] datetime2 NULL, [CreatedBy] nvarchar(max) NULL, [UpdatedBy] nvarchar(max) NULL
    );
    CREATE INDEX [IX_WS_TaskScores_User] ON [WS].[TaskScores] ([TenantId], [UserId], [Status], [ScoredAt]);
    CREATE INDEX [IX_WS_TaskScores_Task] ON [WS].[TaskScores] ([TaskId]);
END;
