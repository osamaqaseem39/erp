-- Questech baseline §9/§10: meetings → minutes (QAAE "workplace.minutes") → tasks. Idempotent.
IF SCHEMA_ID(N'WS') IS NULL EXEC(N'CREATE SCHEMA [WS]');

IF OBJECT_ID(N'[WS].[Meetings]', N'U') IS NULL
BEGIN
    CREATE TABLE [WS].[Meetings] (
        [Id] uniqueidentifier NOT NULL CONSTRAINT [PK_WS_Meetings] PRIMARY KEY,
        [TenantId] uniqueidentifier NOT NULL,
        [MeetingNumber] nvarchar(40) NOT NULL,
        [Title] nvarchar(300) NOT NULL,
        [Agenda] nvarchar(4000) NULL,
        [ScheduledAt] datetime2 NOT NULL,
        [DurationMinutes] int NOT NULL,
        [Location] nvarchar(300) NULL,
        [OrganizerUserId] uniqueidentifier NOT NULL,
        [Status] nvarchar(30) NOT NULL,
        [Minutes] nvarchar(max) NULL,
        [MinutesSubmittedAt] datetime2 NULL,
        [MinutesApprovedAt] datetime2 NULL,
        [IsActive] bit NOT NULL CONSTRAINT [DF_WS_Meetings_IsActive] DEFAULT 1,
        [CreatedAt] datetime2 NOT NULL CONSTRAINT [DF_WS_Meetings_CreatedAt] DEFAULT SYSUTCDATETIME(),
        [UpdatedAt] datetime2 NULL, [CreatedBy] nvarchar(max) NULL, [UpdatedBy] nvarchar(max) NULL
    );
    CREATE INDEX [IX_WS_Meetings_Tenant] ON [WS].[Meetings] ([TenantId], [ScheduledAt]);
END;

IF OBJECT_ID(N'[WS].[MeetingParticipants]', N'U') IS NULL
BEGIN
    CREATE TABLE [WS].[MeetingParticipants] (
        [Id] uniqueidentifier NOT NULL CONSTRAINT [PK_WS_MeetingParticipants] PRIMARY KEY,
        [TenantId] uniqueidentifier NOT NULL,
        [MeetingId] uniqueidentifier NOT NULL CONSTRAINT [FK_WS_MeetingParticipants_Meeting] REFERENCES [WS].[Meetings]([Id]) ON DELETE CASCADE,
        [UserId] uniqueidentifier NOT NULL,
        [Attended] bit NULL,
        [IsActive] bit NOT NULL CONSTRAINT [DF_WS_MeetingParticipants_IsActive] DEFAULT 1,
        [CreatedAt] datetime2 NOT NULL CONSTRAINT [DF_WS_MeetingParticipants_CreatedAt] DEFAULT SYSUTCDATETIME(),
        [UpdatedAt] datetime2 NULL, [CreatedBy] nvarchar(max) NULL, [UpdatedBy] nvarchar(max) NULL
    );
    CREATE INDEX [IX_WS_MeetingParticipants_Meeting] ON [WS].[MeetingParticipants] ([MeetingId]);
    CREATE INDEX [IX_WS_MeetingParticipants_User] ON [WS].[MeetingParticipants] ([TenantId], [UserId]);
END;

IF OBJECT_ID(N'[WS].[MeetingActionItems]', N'U') IS NULL
BEGIN
    CREATE TABLE [WS].[MeetingActionItems] (
        [Id] uniqueidentifier NOT NULL CONSTRAINT [PK_WS_MeetingActionItems] PRIMARY KEY,
        [TenantId] uniqueidentifier NOT NULL,
        [MeetingId] uniqueidentifier NOT NULL CONSTRAINT [FK_WS_MeetingActionItems_Meeting] REFERENCES [WS].[Meetings]([Id]) ON DELETE CASCADE,
        [Sequence] int NOT NULL,
        [Description] nvarchar(1000) NOT NULL,
        [AssigneeUserId] uniqueidentifier NOT NULL,
        [DueDate] datetime2 NULL,
        [Priority] nvarchar(20) NOT NULL,
        [TaskId] uniqueidentifier NULL,
        [IsActive] bit NOT NULL CONSTRAINT [DF_WS_MeetingActionItems_IsActive] DEFAULT 1,
        [CreatedAt] datetime2 NOT NULL CONSTRAINT [DF_WS_MeetingActionItems_CreatedAt] DEFAULT SYSUTCDATETIME(),
        [UpdatedAt] datetime2 NULL, [CreatedBy] nvarchar(max) NULL, [UpdatedBy] nvarchar(max) NULL
    );
    CREATE INDEX [IX_WS_MeetingActionItems_Meeting] ON [WS].[MeetingActionItems] ([MeetingId]);
END;

IF OBJECT_ID(N'[WS].[Tasks]', N'U') IS NULL
BEGIN
    CREATE TABLE [WS].[Tasks] (
        [Id] uniqueidentifier NOT NULL CONSTRAINT [PK_WS_Tasks] PRIMARY KEY,
        [TenantId] uniqueidentifier NOT NULL,
        [TaskNumber] nvarchar(40) NOT NULL,
        [Title] nvarchar(300) NOT NULL,
        [Description] nvarchar(4000) NULL,
        [AssigneeUserId] uniqueidentifier NOT NULL,
        [AssignedByUserId] uniqueidentifier NOT NULL,
        [ReviewerUserId] uniqueidentifier NOT NULL,
        [Priority] nvarchar(20) NOT NULL,
        [DueDate] datetime2 NULL,
        [Status] nvarchar(20) NOT NULL,
        [MeetingId] uniqueidentifier NULL,
        [MeetingActionItemId] uniqueidentifier NULL,
        [CompletionNote] nvarchar(4000) NULL,
        [StartedAt] datetime2 NULL,
        [SubmittedAt] datetime2 NULL,
        [CompletedAt] datetime2 NULL,
        [OverdueNotifiedAt] datetime2 NULL,
        [IsActive] bit NOT NULL CONSTRAINT [DF_WS_Tasks_IsActive] DEFAULT 1,
        [CreatedAt] datetime2 NOT NULL CONSTRAINT [DF_WS_Tasks_CreatedAt] DEFAULT SYSUTCDATETIME(),
        [UpdatedAt] datetime2 NULL, [CreatedBy] nvarchar(max) NULL, [UpdatedBy] nvarchar(max) NULL
    );
    CREATE INDEX [IX_WS_Tasks_Assignee] ON [WS].[Tasks] ([TenantId], [AssigneeUserId], [Status]);
    CREATE INDEX [IX_WS_Tasks_Due] ON [WS].[Tasks] ([Status], [DueDate]);
END;

IF OBJECT_ID(N'[WS].[TaskComments]', N'U') IS NULL
BEGIN
    CREATE TABLE [WS].[TaskComments] (
        [Id] uniqueidentifier NOT NULL CONSTRAINT [PK_WS_TaskComments] PRIMARY KEY,
        [TenantId] uniqueidentifier NOT NULL,
        [TaskId] uniqueidentifier NOT NULL CONSTRAINT [FK_WS_TaskComments_Task] REFERENCES [WS].[Tasks]([Id]) ON DELETE CASCADE,
        [UserId] uniqueidentifier NOT NULL,
        [Text] nvarchar(2000) NOT NULL,
        [IsActive] bit NOT NULL CONSTRAINT [DF_WS_TaskComments_IsActive] DEFAULT 1,
        [CreatedAt] datetime2 NOT NULL CONSTRAINT [DF_WS_TaskComments_CreatedAt] DEFAULT SYSUTCDATETIME(),
        [UpdatedAt] datetime2 NULL, [CreatedBy] nvarchar(max) NULL, [UpdatedBy] nvarchar(max) NULL
    );
    CREATE INDEX [IX_WS_TaskComments_Task] ON [WS].[TaskComments] ([TaskId]);
END;
