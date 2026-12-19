-- Planning (client audit forms 1-3: sales forecast, demand forecast, 3-month production plan).
-- Idempotent; runs on every API startup.
IF OBJECT_ID(N'dbo.SalesForecasts', N'U') IS NULL
CREATE TABLE [dbo].[SalesForecasts] (
    [Id] uniqueidentifier NOT NULL PRIMARY KEY,
    [TenantId] uniqueidentifier NOT NULL,
    [ForecastNumber] nvarchar(64) NOT NULL,
    [StartMonth] datetime2 NOT NULL,
    [Owner] nvarchar(max) NULL,
    [PreparedDate] datetime2 NOT NULL,
    [Status] nvarchar(32) NOT NULL,
    [ApprovedBy] nvarchar(max) NULL,
    [ApprovedAt] datetime2 NULL,
    [Remarks] nvarchar(max) NULL,
    [CreatedAt] datetime2 NOT NULL,
    [UpdatedAt] datetime2 NULL,
    [CreatedBy] nvarchar(max) NULL,
    [UpdatedBy] nvarchar(max) NULL,
    [IsActive] bit NOT NULL CONSTRAINT DF_SalesForecasts_IsActive DEFAULT(1)
);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_SalesForecasts_Tenant' AND object_id = OBJECT_ID(N'dbo.SalesForecasts'))
    CREATE INDEX [IX_SalesForecasts_Tenant] ON [dbo].[SalesForecasts] ([TenantId]);
GO
IF OBJECT_ID(N'dbo.SalesForecastLines', N'U') IS NULL
CREATE TABLE [dbo].[SalesForecastLines] (
    [Id] uniqueidentifier NOT NULL PRIMARY KEY,
    [TenantId] uniqueidentifier NOT NULL,
    [SalesForecastId] uniqueidentifier NOT NULL,
    [LineNo] int NOT NULL,
    [ItemId] uniqueidentifier NOT NULL,
    [PackSize] nvarchar(max) NULL,
    [Uom] nvarchar(max) NULL,
    [Month1] decimal(18,4) NOT NULL,
    [Month2] decimal(18,4) NOT NULL,
    [Month3] decimal(18,4) NOT NULL,
    [GrowthPercent] decimal(9,2) NOT NULL,
    [CreatedAt] datetime2 NOT NULL,
    [UpdatedAt] datetime2 NULL,
    [CreatedBy] nvarchar(max) NULL,
    [UpdatedBy] nvarchar(max) NULL,
    [IsActive] bit NOT NULL CONSTRAINT DF_SalesForecastLines_IsActive DEFAULT(1)
);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_SalesForecastLines_Tenant' AND object_id = OBJECT_ID(N'dbo.SalesForecastLines'))
    CREATE INDEX [IX_SalesForecastLines_Tenant] ON [dbo].[SalesForecastLines] ([TenantId]);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_SalesForecastLines_SalesForecastId' AND object_id = OBJECT_ID(N'dbo.SalesForecastLines'))
    CREATE INDEX [IX_SalesForecastLines_SalesForecastId] ON [dbo].[SalesForecastLines] ([SalesForecastId]);
GO
IF OBJECT_ID(N'dbo.DemandForecasts', N'U') IS NULL
CREATE TABLE [dbo].[DemandForecasts] (
    [Id] uniqueidentifier NOT NULL PRIMARY KEY,
    [TenantId] uniqueidentifier NOT NULL,
    [ForecastNumber] nvarchar(64) NOT NULL,
    [StartMonth] datetime2 NOT NULL,
    [SalesForecastId] uniqueidentifier NULL,
    [ForecastMethod] nvarchar(32) NOT NULL,
    [Planner] nvarchar(max) NULL,
    [Status] nvarchar(32) NOT NULL,
    [ApprovedBy] nvarchar(max) NULL,
    [ApprovedAt] datetime2 NULL,
    [Remarks] nvarchar(max) NULL,
    [CreatedAt] datetime2 NOT NULL,
    [UpdatedAt] datetime2 NULL,
    [CreatedBy] nvarchar(max) NULL,
    [UpdatedBy] nvarchar(max) NULL,
    [IsActive] bit NOT NULL CONSTRAINT DF_DemandForecasts_IsActive DEFAULT(1)
);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_DemandForecasts_Tenant' AND object_id = OBJECT_ID(N'dbo.DemandForecasts'))
    CREATE INDEX [IX_DemandForecasts_Tenant] ON [dbo].[DemandForecasts] ([TenantId]);
GO
IF OBJECT_ID(N'dbo.DemandForecastLines', N'U') IS NULL
CREATE TABLE [dbo].[DemandForecastLines] (
    [Id] uniqueidentifier NOT NULL PRIMARY KEY,
    [TenantId] uniqueidentifier NOT NULL,
    [DemandForecastId] uniqueidentifier NOT NULL,
    [LineNo] int NOT NULL,
    [ItemId] uniqueidentifier NOT NULL,
    [SubCategory] nvarchar(max) NULL,
    [BaseMonthSales] decimal(18,4) NOT NULL,
    [GrowthPercent] decimal(9,2) NOT NULL,
    [Month1] decimal(18,4) NOT NULL,
    [Month2] decimal(18,4) NOT NULL,
    [Month3] decimal(18,4) NOT NULL,
    [Remarks] nvarchar(max) NULL,
    [CreatedAt] datetime2 NOT NULL,
    [UpdatedAt] datetime2 NULL,
    [CreatedBy] nvarchar(max) NULL,
    [UpdatedBy] nvarchar(max) NULL,
    [IsActive] bit NOT NULL CONSTRAINT DF_DemandForecastLines_IsActive DEFAULT(1)
);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_DemandForecastLines_Tenant' AND object_id = OBJECT_ID(N'dbo.DemandForecastLines'))
    CREATE INDEX [IX_DemandForecastLines_Tenant] ON [dbo].[DemandForecastLines] ([TenantId]);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_DemandForecastLines_DemandForecastId' AND object_id = OBJECT_ID(N'dbo.DemandForecastLines'))
    CREATE INDEX [IX_DemandForecastLines_DemandForecastId] ON [dbo].[DemandForecastLines] ([DemandForecastId]);
GO
IF OBJECT_ID(N'dbo.ProductionPlans', N'U') IS NULL
CREATE TABLE [dbo].[ProductionPlans] (
    [Id] uniqueidentifier NOT NULL PRIMARY KEY,
    [TenantId] uniqueidentifier NOT NULL,
    [PlanNumber] nvarchar(64) NOT NULL,
    [StartMonth] datetime2 NOT NULL,
    [DemandForecastId] uniqueidentifier NULL,
    [Planner] nvarchar(max) NULL,
    [Status] nvarchar(32) NOT NULL,
    [ApprovedBy] nvarchar(max) NULL,
    [ApprovedAt] datetime2 NULL,
    [PurchaseRequisitionId] uniqueidentifier NULL,
    [Remarks] nvarchar(max) NULL,
    [CreatedAt] datetime2 NOT NULL,
    [UpdatedAt] datetime2 NULL,
    [CreatedBy] nvarchar(max) NULL,
    [UpdatedBy] nvarchar(max) NULL,
    [IsActive] bit NOT NULL CONSTRAINT DF_ProductionPlans_IsActive DEFAULT(1)
);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_ProductionPlans_Tenant' AND object_id = OBJECT_ID(N'dbo.ProductionPlans'))
    CREATE INDEX [IX_ProductionPlans_Tenant] ON [dbo].[ProductionPlans] ([TenantId]);
GO
IF OBJECT_ID(N'dbo.ProductionPlanLines', N'U') IS NULL
CREATE TABLE [dbo].[ProductionPlanLines] (
    [Id] uniqueidentifier NOT NULL PRIMARY KEY,
    [TenantId] uniqueidentifier NOT NULL,
    [ProductionPlanId] uniqueidentifier NOT NULL,
    [LineNo] int NOT NULL,
    [ItemId] uniqueidentifier NOT NULL,
    [Uom] nvarchar(max) NULL,
    [OpeningStock] decimal(18,4) NOT NULL,
    [Month1Demand] decimal(18,4) NOT NULL,
    [Month1TargetClosing] decimal(18,4) NOT NULL,
    [Month1NetProduction] decimal(18,4) NOT NULL,
    [Month2Demand] decimal(18,4) NOT NULL,
    [Month2TargetClosing] decimal(18,4) NOT NULL,
    [Month2NetProduction] decimal(18,4) NOT NULL,
    [Month3Demand] decimal(18,4) NOT NULL,
    [Month3TargetClosing] decimal(18,4) NOT NULL,
    [Month3NetProduction] decimal(18,4) NOT NULL,
    [ProductionLine] nvarchar(max) NULL,
    [CreatedAt] datetime2 NOT NULL,
    [UpdatedAt] datetime2 NULL,
    [CreatedBy] nvarchar(max) NULL,
    [UpdatedBy] nvarchar(max) NULL,
    [IsActive] bit NOT NULL CONSTRAINT DF_ProductionPlanLines_IsActive DEFAULT(1)
);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_ProductionPlanLines_Tenant' AND object_id = OBJECT_ID(N'dbo.ProductionPlanLines'))
    CREATE INDEX [IX_ProductionPlanLines_Tenant] ON [dbo].[ProductionPlanLines] ([TenantId]);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_ProductionPlanLines_ProductionPlanId' AND object_id = OBJECT_ID(N'dbo.ProductionPlanLines'))
    CREATE INDEX [IX_ProductionPlanLines_ProductionPlanId] ON [dbo].[ProductionPlanLines] ([ProductionPlanId]);
GO
