-- QA release & warehouse putaway (client audit form 28). Idempotent; runs on every API startup.
IF OBJECT_ID(N'dbo.WarehousePutaways', N'U') IS NULL
CREATE TABLE [dbo].[WarehousePutaways] (
    [Id] uniqueidentifier NOT NULL PRIMARY KEY,
    [TenantId] uniqueidentifier NOT NULL,
    [TransferNumber] nvarchar(64) NOT NULL,
    [QuarantineReceiptId] uniqueidentifier NOT NULL,
    [PurchaseOrderId] uniqueidentifier NULL,
    [ItemId] uniqueidentifier NOT NULL,
    [MaterialCategory] nvarchar(32) NOT NULL,
    [InspectionId] uniqueidentifier NULL,
    [ApprovedQty] decimal(18,4) NOT NULL,
    [RejectedQty] decimal(18,4) NOT NULL,
    [DestinationWarehouseId] uniqueidentifier NOT NULL,
    [DestinationLocationId] uniqueidentifier NULL,
    [TransferDate] datetime2 NULL,
    [IssuedBy] nvarchar(max) NULL,
    [IssuedByUserId] uniqueidentifier NULL,
    [ReceivedBy] nvarchar(max) NULL,
    [ReceivedByUserId] uniqueidentifier NULL,
    [PutawayStatus] nvarchar(32) NOT NULL,
    [GoodsReceiptNoteId] uniqueidentifier NULL,
    [Remarks] nvarchar(max) NULL,
    [CreatedAt] datetime2 NOT NULL,
    [UpdatedAt] datetime2 NULL,
    [CreatedBy] nvarchar(max) NULL,
    [UpdatedBy] nvarchar(max) NULL,
    [IsActive] bit NOT NULL CONSTRAINT DF_WarehousePutaways_IsActive DEFAULT(1)
);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_WarehousePutaways_Tenant' AND object_id = OBJECT_ID(N'dbo.WarehousePutaways'))
    CREATE INDEX [IX_WarehousePutaways_Tenant] ON [dbo].[WarehousePutaways] ([TenantId]);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_WarehousePutaways_QuarantineReceiptId' AND object_id = OBJECT_ID(N'dbo.WarehousePutaways'))
    CREATE INDEX [IX_WarehousePutaways_QuarantineReceiptId] ON [dbo].[WarehousePutaways] ([QuarantineReceiptId]);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_WarehousePutaways_GoodsReceiptNoteId' AND object_id = OBJECT_ID(N'dbo.WarehousePutaways'))
    CREATE INDEX [IX_WarehousePutaways_GoodsReceiptNoteId] ON [dbo].[WarehousePutaways] ([GoodsReceiptNoteId]);
GO
