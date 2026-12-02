-- Customer follow-ups: levels (days overdue → action) and a log of follow-ups. Idempotent.
SET QUOTED_IDENTIFIER ON;
IF OBJECT_ID('dbo.FollowupLevels') IS NULL
CREATE TABLE dbo.FollowupLevels (
    Id uniqueidentifier NOT NULL CONSTRAINT PK_FollowupLevels PRIMARY KEY,
    TenantId uniqueidentifier NOT NULL,
    Name nvarchar(100) NOT NULL,
    DaysOverdue int NOT NULL,
    Action nvarchar(200) NULL,
    MessageTemplate nvarchar(2000) NULL,
    BlockCredit bit NOT NULL CONSTRAINT DF_FollowupLevels_BlockCredit DEFAULT(0),
    CreatedAt datetime2 NOT NULL,
    UpdatedAt datetime2 NULL,
    CreatedBy nvarchar(max) NULL,
    UpdatedBy nvarchar(max) NULL,
    IsActive bit NOT NULL CONSTRAINT DF_FollowupLevels_IsActive DEFAULT(1)
);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_FollowupLevels_TenantId_DaysOverdue')
    CREATE INDEX IX_FollowupLevels_TenantId_DaysOverdue ON dbo.FollowupLevels (TenantId, DaysOverdue);

IF OBJECT_ID('dbo.CustomerFollowups') IS NULL
CREATE TABLE dbo.CustomerFollowups (
    Id uniqueidentifier NOT NULL CONSTRAINT PK_CustomerFollowups PRIMARY KEY,
    TenantId uniqueidentifier NOT NULL,
    CustomerId uniqueidentifier NOT NULL,
    FollowupLevelId uniqueidentifier NULL,
    LevelName nvarchar(100) NOT NULL,
    LevelDays int NOT NULL,
    FollowupDate datetime2 NOT NULL,
    OverdueAmount decimal(18,2) NOT NULL,
    Note nvarchar(2000) NULL,
    NextActionDate datetime2 NULL,
    CreatedAt datetime2 NOT NULL,
    UpdatedAt datetime2 NULL,
    CreatedBy nvarchar(max) NULL,
    UpdatedBy nvarchar(max) NULL,
    IsActive bit NOT NULL CONSTRAINT DF_CustomerFollowups_IsActive DEFAULT(1)
);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_CustomerFollowups_TenantId_CustomerId_FollowupDate')
    CREATE INDEX IX_CustomerFollowups_TenantId_CustomerId_FollowupDate ON dbo.CustomerFollowups (TenantId, CustomerId, FollowupDate);
