-- Analytic distribution: a journal line split across cost centers / projects by percentage. Idempotent.
SET QUOTED_IDENTIFIER ON;
IF OBJECT_ID('dbo.JournalEntryAnalytics') IS NULL
CREATE TABLE dbo.JournalEntryAnalytics (
    Id uniqueidentifier NOT NULL CONSTRAINT PK_JournalEntryAnalytics PRIMARY KEY,
    TenantId uniqueidentifier NOT NULL,
    JournalId uniqueidentifier NOT NULL,
    EntryId uniqueidentifier NOT NULL,
    Dimension nvarchar(20) NOT NULL,
    TargetId uniqueidentifier NOT NULL,
    Percentage decimal(9,4) NOT NULL,
    CreatedAt datetime2 NOT NULL
);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_JournalEntryAnalytics_TenantId_EntryId')
    CREATE INDEX IX_JournalEntryAnalytics_TenantId_EntryId ON dbo.JournalEntryAnalytics (TenantId, EntryId);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_JournalEntryAnalytics_TenantId_Dimension_TargetId')
    CREATE INDEX IX_JournalEntryAnalytics_TenantId_Dimension_TargetId ON dbo.JournalEntryAnalytics (TenantId, Dimension, TargetId);
