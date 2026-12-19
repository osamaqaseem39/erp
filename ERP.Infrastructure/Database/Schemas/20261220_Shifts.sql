-- HR WP 2.1: shift management (shift rules + employee shift assignments). Idempotent.
DECLARE @t sysname, @sql nvarchar(max), @k sysname;
DECLARE c CURSOR LOCAL FAST_FORWARD FOR
    SELECT QUOTENAME(s.name) + '.' + QUOTENAME(t.name), s.name
    FROM sys.tables t JOIN sys.schemas s ON s.schema_id = t.schema_id
    WHERE t.name = 'Shifts' AND s.name IN ('dbo', 'HRM');
OPEN c;
FETCH NEXT FROM c INTO @t, @k;
WHILE @@FETCH_STATUS = 0
BEGIN
    SET @sql = N'
IF COL_LENGTH(''' + @t + ''', ''Code'') IS NULL ALTER TABLE ' + @t + ' ADD [Code] nvarchar(20) NULL;
IF COL_LENGTH(''' + @t + ''', ''BreakMinutes'') IS NULL ALTER TABLE ' + @t + ' ADD [BreakMinutes] int NOT NULL CONSTRAINT [DF_' + @k + '_Shifts_BreakMinutes] DEFAULT 0;
IF COL_LENGTH(''' + @t + ''', ''HalfDayMinutes'') IS NULL ALTER TABLE ' + @t + ' ADD [HalfDayMinutes] int NOT NULL CONSTRAINT [DF_' + @k + '_Shifts_HalfDayMinutes] DEFAULT 0;
IF COL_LENGTH(''' + @t + ''', ''OvertimeAfterMinutes'') IS NULL ALTER TABLE ' + @t + ' ADD [OvertimeAfterMinutes] int NOT NULL CONSTRAINT [DF_' + @k + '_Shifts_OvertimeAfter] DEFAULT 30;
IF COL_LENGTH(''' + @t + ''', ''WeeklyOffDays'') IS NULL ALTER TABLE ' + @t + ' ADD [WeeklyOffDays] nvarchar(40) NOT NULL CONSTRAINT [DF_' + @k + '_Shifts_WeeklyOffDays] DEFAULT N''Sun'';
IF COL_LENGTH(''' + @t + ''', ''TimeZone'') IS NULL ALTER TABLE ' + @t + ' ADD [TimeZone] nvarchar(64) NULL;
IF COL_LENGTH(''' + @t + ''', ''IsDefault'') IS NULL ALTER TABLE ' + @t + ' ADD [IsDefault] bit NOT NULL CONSTRAINT [DF_' + @k + '_Shifts_IsDefault] DEFAULT 0;';
    EXEC sp_executesql @sql;
    FETCH NEXT FROM c INTO @t, @k;
END
CLOSE c; DEALLOCATE c;

IF OBJECT_ID('dbo.ShiftAssignments') IS NULL
BEGIN
    CREATE TABLE [dbo].[ShiftAssignments] (
        [Id] uniqueidentifier NOT NULL CONSTRAINT [PK_ShiftAssignments] PRIMARY KEY,
        [EmployeeId] uniqueidentifier NOT NULL,
        [ShiftId] uniqueidentifier NOT NULL,
        [EffectiveFrom] datetime2 NOT NULL,
        [EffectiveTo] datetime2 NULL,
        [Notes] nvarchar(500) NULL,
        [TenantId] uniqueidentifier NOT NULL,
        [CreatedAt] datetime2 NOT NULL,
        [UpdatedAt] datetime2 NULL,
        [CreatedBy] nvarchar(max) NULL,
        [UpdatedBy] nvarchar(max) NULL,
        [IsActive] bit NOT NULL,
        CONSTRAINT [FK_ShiftAssignments_Employees_EmployeeId] FOREIGN KEY ([EmployeeId]) REFERENCES [dbo].[Employees] ([Id]),
        CONSTRAINT [FK_ShiftAssignments_Shifts_ShiftId] FOREIGN KEY ([ShiftId]) REFERENCES [dbo].[Shifts] ([Id])
    );
    CREATE INDEX [IX_ShiftAssignments_TenantId_EmployeeId_EffectiveFrom] ON [dbo].[ShiftAssignments] ([TenantId], [EmployeeId], [EffectiveFrom]);
    CREATE INDEX [IX_ShiftAssignments_ShiftId] ON [dbo].[ShiftAssignments] ([ShiftId]);
END
