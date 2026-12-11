-- Chart of accounts control fields, journal idempotency, dated account defaults.
-- Idempotent; runs on every startup. Tables may live in dbo or Finance (older installs
-- have both), so every change is applied to each copy that exists.

SET QUOTED_IDENTIFIER ON;   -- required for the filtered index
SET ANSI_NULLS ON;

-- EF maps AccountDefaults to dbo, but older installs only created Finance.AccountDefaults,
-- so every lookup failed. Create the dbo table EF reads and carry over any rows.
IF OBJECT_ID('dbo.AccountDefaults', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.AccountDefaults (
        AccountDefaultId uniqueidentifier NOT NULL PRIMARY KEY,
        Id uniqueidentifier NOT NULL,
        TenantId uniqueidentifier NOT NULL,
        Purpose nvarchar(50) NOT NULL,
        AccountId uniqueidentifier NOT NULL,
        IsActive bit NOT NULL DEFAULT 1,
        EffectiveFrom datetime2 NULL,
        CreatedAt datetime2 NOT NULL,
        UpdatedAt datetime2 NULL,
        CreatedBy nvarchar(100) NULL,
        UpdatedBy nvarchar(100) NULL
    );
    IF OBJECT_ID('Finance.AccountDefaults', 'U') IS NOT NULL
        EXEC(N'INSERT INTO dbo.AccountDefaults (AccountDefaultId, Id, TenantId, Purpose, AccountId, IsActive, CreatedAt, UpdatedAt, CreatedBy, UpdatedBy)
               SELECT AccountDefaultId, Id, TenantId, Purpose, AccountId, IsActive, CreatedAt, UpdatedAt, CreatedBy, UpdatedBy FROM Finance.AccountDefaults;');
END

DECLARE @schemas TABLE (s sysname);
INSERT INTO @schemas VALUES ('dbo'), ('Finance');
DECLARE @s sysname, @t nvarchar(300), @sql nvarchar(max);

DECLARE c CURSOR LOCAL FAST_FORWARD FOR SELECT s FROM @schemas;
OPEN c;
FETCH NEXT FROM c INTO @s;
WHILE @@FETCH_STATUS = 0
BEGIN
    -- ChartOfAccounts: NormalBalance, ControlType, SortOrder
    SET @t = QUOTENAME(@s) + N'.[ChartOfAccounts]';
    IF OBJECT_ID(@t, 'U') IS NOT NULL
    BEGIN
        IF COL_LENGTH(@t, 'NormalBalance') IS NULL EXEC(N'ALTER TABLE ' + @t + N' ADD NormalBalance nvarchar(10) NULL;');
        IF COL_LENGTH(@t, 'ControlType') IS NULL EXEC(N'ALTER TABLE ' + @t + N' ADD ControlType nvarchar(30) NULL;');
        IF COL_LENGTH(@t, 'SortOrder') IS NULL EXEC(N'ALTER TABLE ' + @t + N' ADD SortOrder int NOT NULL DEFAULT 0;');
        EXEC(N'UPDATE ' + @t + N' SET NormalBalance = CASE WHEN LOWER(AccountType) IN (''asset'', ''expense'') THEN ''Debit'' ELSE ''Credit'' END WHERE NormalBalance IS NULL;');
        EXEC(N';WITH o AS (SELECT SortOrder, ROW_NUMBER() OVER (PARTITION BY TenantId, ParentAccountId ORDER BY AccountCode) AS rn FROM ' + @t + N')
              UPDATE o SET SortOrder = rn WHERE SortOrder = 0;');
    END

    -- Journals: IdempotencyKey + filtered unique index
    SET @t = QUOTENAME(@s) + N'.[Journals]';
    IF OBJECT_ID(@t, 'U') IS NOT NULL
    BEGIN
        IF COL_LENGTH(@t, 'IdempotencyKey') IS NULL EXEC(N'ALTER TABLE ' + @t + N' ADD IdempotencyKey nvarchar(100) NULL;');
        IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_Journals_TenantId_IdempotencyKey' AND object_id = OBJECT_ID(@t))
            EXEC(N'CREATE UNIQUE INDEX IX_Journals_TenantId_IdempotencyKey ON ' + @t + N' (TenantId, IdempotencyKey) WHERE IdempotencyKey IS NOT NULL;');
    END

    -- AccountDefaults: EffectiveFrom; one mapping per purpose per start date
    SET @t = QUOTENAME(@s) + N'.[AccountDefaults]';
    IF OBJECT_ID(@t, 'U') IS NOT NULL
    BEGIN
        IF COL_LENGTH(@t, 'EffectiveFrom') IS NULL EXEC(N'ALTER TABLE ' + @t + N' ADD EffectiveFrom datetime2 NULL;');
        SET @sql = N'';
        SELECT @sql += N'DROP INDEX ' + QUOTENAME(i.name) + N' ON ' + @t + N';'
        FROM sys.indexes i
        WHERE i.object_id = OBJECT_ID(@t) AND i.is_unique = 1 AND i.is_primary_key = 0 AND i.is_unique_constraint = 0
          AND i.name <> 'IX_AccountDefaults_TenantId_Purpose_EffectiveFrom'
          AND EXISTS (SELECT 1 FROM sys.index_columns ic JOIN sys.columns col ON col.object_id = ic.object_id AND col.column_id = ic.column_id
                      WHERE ic.object_id = i.object_id AND ic.index_id = i.index_id AND col.name = 'Purpose');
        -- Unique constraints (not just indexes) on Purpose are dropped too.
        SELECT @sql += N'ALTER TABLE ' + @t + N' DROP CONSTRAINT ' + QUOTENAME(i.name) + N';'
        FROM sys.indexes i
        WHERE i.object_id = OBJECT_ID(@t) AND i.is_unique_constraint = 1
          AND EXISTS (SELECT 1 FROM sys.index_columns ic JOIN sys.columns col ON col.object_id = ic.object_id AND col.column_id = ic.column_id
                      WHERE ic.object_id = i.object_id AND ic.index_id = i.index_id AND col.name = 'Purpose');
        IF LEN(@sql) > 0 EXEC sp_executesql @sql;
        IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_AccountDefaults_TenantId_Purpose_EffectiveFrom' AND object_id = OBJECT_ID(@t))
            EXEC(N'CREATE UNIQUE INDEX IX_AccountDefaults_TenantId_Purpose_EffectiveFrom ON ' + @t + N' (TenantId, Purpose, EffectiveFrom);');
    END

    FETCH NEXT FROM c INTO @s;
END
CLOSE c;
DEALLOCATE c;
