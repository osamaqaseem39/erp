-- HR WP 0.1: employee documents (metadata, file info, issue/expiry, notes).
-- Idempotent; patches dbo (used by EF) and the legacy HRM copy if present.
DECLARE @t sysname, @sql nvarchar(max);
DECLARE c CURSOR LOCAL FAST_FORWARD FOR
    SELECT QUOTENAME(s.name) + '.' + QUOTENAME(t.name)
    FROM sys.tables t JOIN sys.schemas s ON s.schema_id = t.schema_id
    WHERE t.name = 'EmployeeDocuments' AND s.name IN ('dbo', 'HRM');
OPEN c;
FETCH NEXT FROM c INTO @t;
WHILE @@FETCH_STATUS = 0
BEGIN
    SET @sql = N'
IF COL_LENGTH(''' + @t + ''', ''DocumentName'') IS NULL
    ALTER TABLE ' + @t + ' ADD [DocumentName] nvarchar(200) NOT NULL CONSTRAINT [DF_' + REPLACE(REPLACE(REPLACE(@t,'[',''),']',''),'.','_') + '_DocumentName] DEFAULT N'''';
IF COL_LENGTH(''' + @t + ''', ''DocumentNumber'') IS NULL
    ALTER TABLE ' + @t + ' ADD [DocumentNumber] nvarchar(100) NULL;
IF COL_LENGTH(''' + @t + ''', ''OriginalFileName'') IS NULL
    ALTER TABLE ' + @t + ' ADD [OriginalFileName] nvarchar(260) NULL;
IF COL_LENGTH(''' + @t + ''', ''ContentType'') IS NULL
    ALTER TABLE ' + @t + ' ADD [ContentType] nvarchar(100) NULL;
IF COL_LENGTH(''' + @t + ''', ''FileSize'') IS NULL
    ALTER TABLE ' + @t + ' ADD [FileSize] bigint NOT NULL CONSTRAINT [DF_' + REPLACE(REPLACE(REPLACE(@t,'[',''),']',''),'.','_') + '_FileSize] DEFAULT 0;
IF COL_LENGTH(''' + @t + ''', ''IssueDate'') IS NULL
    ALTER TABLE ' + @t + ' ADD [IssueDate] datetime2 NULL;
IF COL_LENGTH(''' + @t + ''', ''Notes'') IS NULL
    ALTER TABLE ' + @t + ' ADD [Notes] nvarchar(1000) NULL;';
    EXEC sp_executesql @sql;
    FETCH NEXT FROM c INTO @t;
END
CLOSE c; DEALLOCATE c;

IF OBJECT_ID('dbo.EmployeeDocuments') IS NOT NULL
   AND NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_EmployeeDocuments_TenantId_ExpiryDate' AND object_id = OBJECT_ID('dbo.EmployeeDocuments'))
    CREATE INDEX [IX_EmployeeDocuments_TenantId_ExpiryDate] ON [dbo].[EmployeeDocuments] ([TenantId], [ExpiryDate]);
