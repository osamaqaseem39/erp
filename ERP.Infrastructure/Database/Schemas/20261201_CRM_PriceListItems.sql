-- CRM price list items: per-item prices on a price list (QA report 2026-12-01, "Total Items").
-- Idempotent; runs on every startup.

IF OBJECT_ID(N'dbo.PriceListItems', N'U') IS NULL
BEGIN
    CREATE TABLE [dbo].[PriceListItems] (
        [Id] UNIQUEIDENTIFIER NOT NULL PRIMARY KEY,
        [TenantId] UNIQUEIDENTIFIER NOT NULL,
        [PriceListId] UNIQUEIDENTIFIER NOT NULL,
        [ItemId] UNIQUEIDENTIFIER NOT NULL,
        [UnitPrice] DECIMAL(18,4) NOT NULL CONSTRAINT DF_PriceListItems_UnitPrice DEFAULT (0),
        [MinQuantity] DECIMAL(18,4) NOT NULL CONSTRAINT DF_PriceListItems_MinQuantity DEFAULT (1),
        [DiscountPercent] DECIMAL(5,2) NOT NULL CONSTRAINT DF_PriceListItems_DiscountPercent DEFAULT (0),
        [Notes] NVARCHAR(500) NULL,
        [IsActive] BIT NOT NULL CONSTRAINT DF_PriceListItems_IsActive DEFAULT (1),
        [CreatedAt] DATETIME2 NOT NULL CONSTRAINT DF_PriceListItems_CreatedAt DEFAULT (GETUTCDATE()),
        [UpdatedAt] DATETIME2 NULL,
        [CreatedBy] NVARCHAR(100) NULL,
        [UpdatedBy] NVARCHAR(100) NULL
    );
    CREATE INDEX IX_PriceListItems_Tenant_PriceList ON [dbo].[PriceListItems]([TenantId], [PriceListId]);
END
GO
