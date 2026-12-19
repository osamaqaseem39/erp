-- Questech HRMS §5 career portal. Also creates dbo.JobApplications / dbo.Interviews, which the EF model has always
-- mapped but were never created on some databases (recruitment applications/interviews failed there). Idempotent.
IF OBJECT_ID(N'[dbo].[JobOpenings]', N'U') IS NOT NULL AND COL_LENGTH(N'dbo.JobOpenings', N'IsPublished') IS NULL
    ALTER TABLE [dbo].[JobOpenings] ADD [IsPublished] bit NOT NULL CONSTRAINT [DF_JobOpenings_IsPublished] DEFAULT 0;
IF OBJECT_ID(N'[dbo].[JobOpenings]', N'U') IS NOT NULL AND COL_LENGTH(N'dbo.JobOpenings', N'PublishedAt') IS NULL
    ALTER TABLE [dbo].[JobOpenings] ADD [PublishedAt] datetime2 NULL;
GO

IF OBJECT_ID(N'[dbo].[JobApplications]', N'U') IS NULL
   AND OBJECT_ID(N'[dbo].[JobOpenings]', N'U') IS NOT NULL AND OBJECT_ID(N'[dbo].[Candidates]', N'U') IS NOT NULL
BEGIN
    CREATE TABLE [dbo].[JobApplications] (
        [Id] uniqueidentifier NOT NULL CONSTRAINT [PK_JobApplications] PRIMARY KEY,
        [JobOpeningId] uniqueidentifier NOT NULL CONSTRAINT [FK_JobApplications_JobOpenings_JobOpeningId] REFERENCES [dbo].[JobOpenings]([Id]) ON DELETE CASCADE,
        [CandidateId] uniqueidentifier NOT NULL CONSTRAINT [FK_JobApplications_Candidates_CandidateId] REFERENCES [dbo].[Candidates]([Id]) ON DELETE CASCADE,
        [ResumePath] nvarchar(max) NOT NULL,
        [ResumeUrl] nvarchar(1000) NOT NULL,
        [AppliedDate] datetime2 NOT NULL,
        [Status] nvarchar(50) NOT NULL CONSTRAINT [DF_JobApplications_Status] DEFAULT N'Applied',
        [CoverLetter] nvarchar(max) NOT NULL,
        [Notes] nvarchar(1000) NULL,
        [TenantId] uniqueidentifier NOT NULL,
        [CreatedAt] datetime2 NOT NULL,
        [UpdatedAt] datetime2 NULL,
        [CreatedBy] nvarchar(max) NULL,
        [UpdatedBy] nvarchar(max) NULL,
        [IsActive] bit NOT NULL
    );
    CREATE INDEX [IX_JobApplications_JobOpeningId] ON [dbo].[JobApplications] ([JobOpeningId]);
    CREATE INDEX [IX_JobApplications_CandidateId] ON [dbo].[JobApplications] ([CandidateId]);
END;
GO

IF OBJECT_ID(N'[dbo].[JobApplications]', N'U') IS NOT NULL
BEGIN
    IF COL_LENGTH(N'dbo.JobApplications', N'Source') IS NULL ALTER TABLE [dbo].[JobApplications] ADD [Source] nvarchar(100) NULL;
    IF COL_LENGTH(N'dbo.JobApplications', N'TrackingCode') IS NULL ALTER TABLE [dbo].[JobApplications] ADD [TrackingCode] nvarchar(20) NULL;
    IF COL_LENGTH(N'dbo.JobApplications', N'ResumeFileName') IS NULL ALTER TABLE [dbo].[JobApplications] ADD [ResumeFileName] nvarchar(260) NULL;
    IF COL_LENGTH(N'dbo.JobApplications', N'ConsentAt') IS NULL ALTER TABLE [dbo].[JobApplications] ADD [ConsentAt] datetime2 NULL;
    IF COL_LENGTH(N'dbo.JobApplications', N'RetainUntil') IS NULL ALTER TABLE [dbo].[JobApplications] ADD [RetainUntil] datetime2 NULL;
    IF COL_LENGTH(N'dbo.JobApplications', N'ErasedAt') IS NULL ALTER TABLE [dbo].[JobApplications] ADD [ErasedAt] datetime2 NULL;
END;
GO
IF OBJECT_ID(N'[dbo].[JobApplications]', N'U') IS NOT NULL
   AND NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_JobApplications_TrackingCode' AND object_id = OBJECT_ID(N'[dbo].[JobApplications]'))
    CREATE INDEX [IX_JobApplications_TrackingCode] ON [dbo].[JobApplications] ([TrackingCode]);
GO

IF OBJECT_ID(N'[dbo].[Interviews]', N'U') IS NULL AND OBJECT_ID(N'[dbo].[JobApplications]', N'U') IS NOT NULL
   AND OBJECT_ID(N'[dbo].[Employees]', N'U') IS NOT NULL
BEGIN
    CREATE TABLE [dbo].[Interviews] (
        [Id] uniqueidentifier NOT NULL CONSTRAINT [PK_Interviews] PRIMARY KEY,
        [JobApplicationId] uniqueidentifier NOT NULL CONSTRAINT [FK_Interviews_JobApplications_JobApplicationId] REFERENCES [dbo].[JobApplications]([Id]),
        [CandidateId] uniqueidentifier NOT NULL CONSTRAINT [FK_Interviews_Candidates_CandidateId] REFERENCES [dbo].[Candidates]([Id]),
        [InterviewerId] uniqueidentifier NOT NULL CONSTRAINT [FK_Interviews_Employees_InterviewerId] REFERENCES [dbo].[Employees]([Id]),
        [InterviewDate] datetime2 NOT NULL,
        [ScheduledDate] datetime2 NOT NULL,
        [Duration] int NOT NULL,
        [InterviewType] nvarchar(50) NOT NULL,
        [Status] nvarchar(50) NOT NULL CONSTRAINT [DF_Interviews_Status] DEFAULT N'Scheduled',
        [Location] nvarchar(200) NULL,
        [Notes] nvarchar(1000) NULL,
        [Feedback] nvarchar(max) NOT NULL,
        [Rating] int NOT NULL,
        [TenantId] uniqueidentifier NOT NULL,
        [CreatedAt] datetime2 NOT NULL,
        [UpdatedAt] datetime2 NULL,
        [CreatedBy] nvarchar(max) NULL,
        [UpdatedBy] nvarchar(max) NULL,
        [IsActive] bit NOT NULL
    );
    CREATE INDEX [IX_Interviews_JobApplicationId] ON [dbo].[Interviews] ([JobApplicationId]);
    CREATE INDEX [IX_Interviews_CandidateId] ON [dbo].[Interviews] ([CandidateId]);
    CREATE INDEX [IX_Interviews_InterviewerId] ON [dbo].[Interviews] ([InterviewerId]);
END;
GO

IF SCHEMA_ID(N'HRM') IS NULL EXEC(N'CREATE SCHEMA [HRM]');
GO
IF OBJECT_ID(N'[HRM].[CareerSites]', N'U') IS NULL
BEGIN
    CREATE TABLE [HRM].[CareerSites] (
        [Id] uniqueidentifier NOT NULL CONSTRAINT [PK_HRM_CareerSites] PRIMARY KEY,
        [TenantId] uniqueidentifier NOT NULL,
        [Slug] nvarchar(60) NOT NULL,
        [IsPublished] bit NOT NULL,
        [DisplayName] nvarchar(200) NOT NULL,
        [Headline] nvarchar(300) NULL,
        [About] nvarchar(4000) NULL,
        [BrandColor] nvarchar(20) NULL,
        [LogoUrl] nvarchar(500) NULL,
        [ContactEmail] nvarchar(255) NULL,
        [ConsentText] nvarchar(2000) NOT NULL,
        [RetentionDays] int NOT NULL,
        [IsActive] bit NOT NULL CONSTRAINT [DF_HRM_CareerSites_IsActive] DEFAULT 1,
        [CreatedAt] datetime2 NOT NULL CONSTRAINT [DF_HRM_CareerSites_CreatedAt] DEFAULT SYSUTCDATETIME(),
        [UpdatedAt] datetime2 NULL, [CreatedBy] nvarchar(max) NULL, [UpdatedBy] nvarchar(max) NULL
    );
    CREATE UNIQUE INDEX [IX_HRM_CareerSites_Slug] ON [HRM].[CareerSites] ([Slug]);
    CREATE UNIQUE INDEX [IX_HRM_CareerSites_Tenant] ON [HRM].[CareerSites] ([TenantId]);
END;
