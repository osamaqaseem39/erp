-- Per-company currency lists. dbo.Currencies stays the shared ISO master list (exchange rates reference it);
-- each company's names, symbols and active flags live here. Rows are filled per company on first use.
IF OBJECT_ID(N'dbo.CompanyCurrencies', N'U') IS NULL
BEGIN
    CREATE TABLE [dbo].[CompanyCurrencies] (
        [Id] uniqueidentifier NOT NULL CONSTRAINT [PK_CompanyCurrencies] PRIMARY KEY,
        [TenantId] uniqueidentifier NOT NULL,
        [CurrencyCode] nvarchar(10) NOT NULL,
        [CurrencyName] nvarchar(100) NOT NULL,
        [Symbol] nvarchar(10) NULL,
        [IsActive] bit NOT NULL CONSTRAINT [DF_CompanyCurrencies_IsActive] DEFAULT 1,
        [CreatedAt] datetime2 NOT NULL CONSTRAINT [DF_CompanyCurrencies_CreatedAt] DEFAULT SYSUTCDATETIME(),
        [UpdatedAt] datetime2 NULL
    );
    CREATE UNIQUE INDEX [IX_CompanyCurrencies_Tenant_Code] ON [dbo].[CompanyCurrencies] ([TenantId], [CurrencyCode]);
END
GO
