-- CRM setup links (QA report 2026-12-01): customer group / territory on customers,
-- territory hierarchy, salesman territory + commission, price-list currency.
-- Idempotent COL_LENGTH checks; runs on every startup.

IF COL_LENGTH(N'dbo.Customers', N'CustomerGroupId') IS NULL
    ALTER TABLE [dbo].[Customers] ADD [CustomerGroupId] UNIQUEIDENTIFIER NULL;
GO
IF COL_LENGTH(N'dbo.Customers', N'SalesTerritoryId') IS NULL
    ALTER TABLE [dbo].[Customers] ADD [SalesTerritoryId] UNIQUEIDENTIFIER NULL;
GO
IF COL_LENGTH(N'dbo.SalesTerritories', N'ParentTerritoryId') IS NULL
    ALTER TABLE [dbo].[SalesTerritories] ADD [ParentTerritoryId] UNIQUEIDENTIFIER NULL;
GO
IF COL_LENGTH(N'dbo.Salesmen', N'SalesTerritoryId') IS NULL
    ALTER TABLE [dbo].[Salesmen] ADD [SalesTerritoryId] UNIQUEIDENTIFIER NULL;
GO
IF COL_LENGTH(N'dbo.Salesmen', N'CommissionPercent') IS NULL
    ALTER TABLE [dbo].[Salesmen] ADD [CommissionPercent] DECIMAL(5,2) NOT NULL CONSTRAINT [DF_Salesmen_CommissionPercent] DEFAULT (0);
GO
IF COL_LENGTH(N'dbo.PriceLists', N'CurrencyCode') IS NULL
    ALTER TABLE [dbo].[PriceLists] ADD [CurrencyCode] NVARCHAR(10) NOT NULL CONSTRAINT [DF_PriceLists_CurrencyCode] DEFAULT (N'PKR');
GO
