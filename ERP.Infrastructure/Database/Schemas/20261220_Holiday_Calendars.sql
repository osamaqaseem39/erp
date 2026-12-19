-- Attendance WP 1: holiday calendars (per branch, tenant default) and holidays. Idempotent.
IF OBJECT_ID('dbo.HolidayCalendars') IS NULL
BEGIN
    CREATE TABLE [dbo].[HolidayCalendars] (
        [Id] uniqueidentifier NOT NULL CONSTRAINT [PK_HolidayCalendars] PRIMARY KEY,
        [Name] nvarchar(100) NOT NULL,
        [Code] nvarchar(20) NULL,
        [BranchId] uniqueidentifier NULL,
        [IsDefault] bit NOT NULL,
        [Description] nvarchar(500) NULL,
        [TenantId] uniqueidentifier NOT NULL,
        [CreatedAt] datetime2 NOT NULL,
        [UpdatedAt] datetime2 NULL,
        [CreatedBy] nvarchar(max) NULL,
        [UpdatedBy] nvarchar(max) NULL,
        [IsActive] bit NOT NULL
    );
    CREATE INDEX [IX_HolidayCalendars_TenantId] ON [dbo].[HolidayCalendars] ([TenantId]);
END

IF OBJECT_ID('dbo.Holidays') IS NULL
BEGIN
    CREATE TABLE [dbo].[Holidays] (
        [Id] uniqueidentifier NOT NULL CONSTRAINT [PK_Holidays] PRIMARY KEY,
        [HolidayCalendarId] uniqueidentifier NOT NULL,
        [Date] datetime2 NOT NULL,
        [Name] nvarchar(150) NOT NULL,
        [HolidayType] nvarchar(20) NOT NULL,
        [IsHalfDay] bit NOT NULL,
        [Notes] nvarchar(500) NULL,
        [TenantId] uniqueidentifier NOT NULL,
        [CreatedAt] datetime2 NOT NULL,
        [UpdatedAt] datetime2 NULL,
        [CreatedBy] nvarchar(max) NULL,
        [UpdatedBy] nvarchar(max) NULL,
        [IsActive] bit NOT NULL,
        CONSTRAINT [FK_Holidays_HolidayCalendars_HolidayCalendarId] FOREIGN KEY ([HolidayCalendarId]) REFERENCES [dbo].[HolidayCalendars] ([Id])
    );
    CREATE INDEX [IX_Holidays_TenantId_HolidayCalendarId_Date] ON [dbo].[Holidays] ([TenantId], [HolidayCalendarId], [Date]);
    CREATE INDEX [IX_Holidays_HolidayCalendarId] ON [dbo].[Holidays] ([HolidayCalendarId]);
END
