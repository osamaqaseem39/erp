-- Receiving & incoming QC (client audit forms: gate pass, supply arrival, quarantine, QC parameters,
-- chemical/packaging incoming inspection, QA release). Idempotent; runs on every API startup.
IF OBJECT_ID(N'dbo.InwardGatePasses', N'U') IS NULL
CREATE TABLE [dbo].[InwardGatePasses] (
    [Id] uniqueidentifier NOT NULL PRIMARY KEY,
    [TenantId] uniqueidentifier NOT NULL,
    [GatePassNumber] nvarchar(64) NOT NULL,
    [PurchaseOrderId] uniqueidentifier NULL,
    [VendorId] uniqueidentifier NULL,
    [VehicleNumber] nvarchar(64) NOT NULL,
    [DriverName] nvarchar(128) NOT NULL,
    [DriverContact] nvarchar(64) NULL,
    [DeliveryChallanNumber] nvarchar(64) NULL,
    [PackingListRef] nvarchar(128) NULL,
    [SealContainerNumber] nvarchar(128) NULL,
    [GateInAt] datetime2 NOT NULL,
    [SecurityOfficer] nvarchar(128) NULL,
    [DocumentsChecked] nvarchar(512) NULL,
    [GateEntryDecision] nvarchar(16) NOT NULL,
    [ArrivedAt] datetime2 NULL,
    [ReceivingOfficer] nvarchar(128) NULL,
    [Status] nvarchar(32) NOT NULL,
    [Remarks] nvarchar(max) NULL,
    [CreatedAt] datetime2 NOT NULL, [UpdatedAt] datetime2 NULL,
    [CreatedBy] nvarchar(max) NULL, [UpdatedBy] nvarchar(max) NULL,
    [IsActive] bit NOT NULL DEFAULT 1
);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_InwardGatePasses_Tenant')
    CREATE INDEX [IX_InwardGatePasses_Tenant] ON [dbo].[InwardGatePasses]([TenantId], [GateInAt]);
GO
IF OBJECT_ID(N'dbo.InwardGatePassLines', N'U') IS NULL
CREATE TABLE [dbo].[InwardGatePassLines] (
    [Id] uniqueidentifier NOT NULL PRIMARY KEY,
    [TenantId] uniqueidentifier NOT NULL,
    [GatePassId] uniqueidentifier NOT NULL
        CONSTRAINT [FK_InwardGatePassLines_GatePass] FOREIGN KEY REFERENCES [dbo].[InwardGatePasses]([Id]) ON DELETE CASCADE,
    [ItemId] uniqueidentifier NOT NULL,
    [MaterialDescription] nvarchar(512) NULL,
    [MaterialCategory] nvarchar(32) NOT NULL,
    [Packages] nvarchar(128) NULL,
    [DeclaredQty] decimal(18,4) NOT NULL,
    [Uom] nvarchar(32) NULL,
    [PoQty] decimal(18,4) NOT NULL,
    [DeliveredQty] decimal(18,4) NOT NULL,
    [ShortQty] decimal(18,4) NOT NULL,
    [ExcessQty] decimal(18,4) NOT NULL,
    [InitialCondition] nvarchar(256) NULL,
    [CreatedAt] datetime2 NOT NULL, [UpdatedAt] datetime2 NULL,
    [CreatedBy] nvarchar(max) NULL, [UpdatedBy] nvarchar(max) NULL,
    [IsActive] bit NOT NULL DEFAULT 1
);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_InwardGatePassLines_GatePassId')
    CREATE INDEX [IX_InwardGatePassLines_GatePassId] ON [dbo].[InwardGatePassLines]([GatePassId]);
GO
IF OBJECT_ID(N'dbo.QuarantineReceipts', N'U') IS NULL
CREATE TABLE [dbo].[QuarantineReceipts] (
    [Id] uniqueidentifier NOT NULL PRIMARY KEY,
    [TenantId] uniqueidentifier NOT NULL,
    [QuarantineNumber] nvarchar(64) NOT NULL,
    [GatePassId] uniqueidentifier NOT NULL,
    [GatePassLineId] uniqueidentifier NULL,
    [PurchaseOrderId] uniqueidentifier NULL,
    [VendorId] uniqueidentifier NULL,
    [ItemId] uniqueidentifier NOT NULL,
    [MaterialCategory] nvarchar(32) NOT NULL,
    [ReceivedQty] decimal(18,4) NOT NULL,
    [Uom] nvarchar(32) NULL,
    [QuarantineLocation] nvarchar(128) NULL,
    [QuarantineDate] datetime2 NOT NULL,
    [LabelTagNumber] nvarchar(64) NULL,
    [BatchLotNumber] nvarchar(64) NULL,
    [ExpiryRetestDate] datetime2 NULL,
    [Storekeeper] nvarchar(128) NULL,
    [Status] nvarchar(32) NOT NULL,
    [ApprovedQty] decimal(18,4) NOT NULL,
    [RejectedQty] decimal(18,4) NOT NULL,
    [InspectionId] uniqueidentifier NULL,
    [DestinationWarehouseId] uniqueidentifier NULL,
    [DestinationLocationId] uniqueidentifier NULL,
    [ReleasedAt] datetime2 NULL,
    [ReleasedBy] nvarchar(max) NULL,
    [GoodsReceiptNoteId] uniqueidentifier NULL,
    [Remarks] nvarchar(max) NULL,
    [CreatedAt] datetime2 NOT NULL, [UpdatedAt] datetime2 NULL,
    [CreatedBy] nvarchar(max) NULL, [UpdatedBy] nvarchar(max) NULL,
    [IsActive] bit NOT NULL DEFAULT 1
);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_QuarantineReceipts_Tenant_Status')
    CREATE INDEX [IX_QuarantineReceipts_Tenant_Status] ON [dbo].[QuarantineReceipts]([TenantId], [Status]);
GO
IF OBJECT_ID(N'dbo.QcParameters', N'U') IS NULL
CREATE TABLE [dbo].[QcParameters] (
    [Id] uniqueidentifier NOT NULL PRIMARY KEY,
    [TenantId] uniqueidentifier NOT NULL,
    [MaterialType] nvarchar(16) NOT NULL,
    [MaterialCategory] nvarchar(256) NOT NULL,
    [InspectionArea] nvarchar(256) NOT NULL,
    [WhatToCheck] nvarchar(max) NOT NULL,
    [SuggestedTest] nvarchar(512) NULL,
    [AcceptanceCriteria] nvarchar(512) NULL,
    [SamplingFrequency] nvarchar(128) NULL,
    [Criticality] nvarchar(16) NOT NULL,
    [SortOrder] int NOT NULL,
    [CreatedAt] datetime2 NOT NULL, [UpdatedAt] datetime2 NULL,
    [CreatedBy] nvarchar(max) NULL, [UpdatedBy] nvarchar(max) NULL,
    [IsActive] bit NOT NULL DEFAULT 1
);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_QcParameters_Tenant_Type')
    CREATE INDEX [IX_QcParameters_Tenant_Type] ON [dbo].[QcParameters]([TenantId], [MaterialType]);
GO
IF OBJECT_ID(N'dbo.IncomingInspections', N'U') IS NULL
CREATE TABLE [dbo].[IncomingInspections] (
    [Id] uniqueidentifier NOT NULL PRIMARY KEY,
    [TenantId] uniqueidentifier NOT NULL,
    [InspectionNumber] nvarchar(64) NOT NULL,
    [QuarantineReceiptId] uniqueidentifier NOT NULL,
    [MaterialType] nvarchar(16) NOT NULL,
    [SampleId] nvarchar(64) NULL,
    [SampleDate] datetime2 NULL,
    [SupplierBatchNumber] nvarchar(64) NULL,
    [DocumentsVerified] bit NOT NULL,
    [ArtworkSpecRef] nvarchar(256) NULL,
    [Decision] nvarchar(16) NOT NULL,
    [QcOfficer] nvarchar(128) NULL,
    [InspectionDate] datetime2 NULL,
    [QcReportRef] nvarchar(128) NULL,
    [ReleasedQty] decimal(18,4) NOT NULL,
    [RejectedQty] decimal(18,4) NOT NULL,
    [Remarks] nvarchar(max) NULL,
    [CreatedAt] datetime2 NOT NULL, [UpdatedAt] datetime2 NULL,
    [CreatedBy] nvarchar(max) NULL, [UpdatedBy] nvarchar(max) NULL,
    [IsActive] bit NOT NULL DEFAULT 1
);
GO
IF OBJECT_ID(N'dbo.IncomingInspectionLines', N'U') IS NULL
CREATE TABLE [dbo].[IncomingInspectionLines] (
    [Id] uniqueidentifier NOT NULL PRIMARY KEY,
    [TenantId] uniqueidentifier NOT NULL,
    [InspectionId] uniqueidentifier NOT NULL
        CONSTRAINT [FK_IncomingInspectionLines_Inspection] FOREIGN KEY REFERENCES [dbo].[IncomingInspections]([Id]) ON DELETE CASCADE,
    [QcParameterId] uniqueidentifier NULL,
    [Parameter] nvarchar(512) NOT NULL,
    [SpecLimit] nvarchar(512) NULL,
    [Result] nvarchar(512) NULL,
    [Uom] nvarchar(32) NULL,
    [Criticality] nvarchar(16) NOT NULL,
    [Passed] bit NULL,
    [Remarks] nvarchar(max) NULL,
    [CreatedAt] datetime2 NOT NULL, [UpdatedAt] datetime2 NULL,
    [CreatedBy] nvarchar(max) NULL, [UpdatedBy] nvarchar(max) NULL,
    [IsActive] bit NOT NULL DEFAULT 1
);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_IncomingInspectionLines_InspectionId')
    CREATE INDEX [IX_IncomingInspectionLines_InspectionId] ON [dbo].[IncomingInspectionLines]([InspectionId]);
GO
IF OBJECT_ID(N'dbo.GoodsReceiptNotes', N'U') IS NOT NULL AND COL_LENGTH('dbo.GoodsReceiptNotes', 'QuarantineReceiptId') IS NULL
    ALTER TABLE [dbo].[GoodsReceiptNotes] ADD [QuarantineReceiptId] uniqueidentifier NULL;
GO
