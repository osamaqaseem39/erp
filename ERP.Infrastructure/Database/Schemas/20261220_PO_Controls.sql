-- PO controls (client audit: PO register, chemical / packaging PO, approval hierarchy, delivery schedule,
-- PR / quotation to PO conversion, send to vendor). Idempotent; runs on every API startup.
IF OBJECT_ID(N'dbo.PurchaseOrders', N'U') IS NOT NULL AND COL_LENGTH('dbo.PurchaseOrders', 'PoType') IS NULL
    ALTER TABLE [dbo].[PurchaseOrders] ADD [PoType] nvarchar(16) NULL;
GO
IF OBJECT_ID(N'dbo.PurchaseOrders', N'U') IS NOT NULL AND COL_LENGTH('dbo.PurchaseOrders', 'MaterialCategory') IS NULL
    ALTER TABLE [dbo].[PurchaseOrders] ADD [MaterialCategory] nvarchar(16) NULL;
GO
IF OBJECT_ID(N'dbo.PurchaseOrders', N'U') IS NOT NULL AND COL_LENGTH('dbo.PurchaseOrders', 'VendorTaxStatus') IS NULL
    ALTER TABLE [dbo].[PurchaseOrders] ADD [VendorTaxStatus] nvarchar(64) NULL;
GO
IF OBJECT_ID(N'dbo.PurchaseOrders', N'U') IS NOT NULL AND COL_LENGTH('dbo.PurchaseOrders', 'PurchaseRequisitionId') IS NULL
    ALTER TABLE [dbo].[PurchaseOrders] ADD [PurchaseRequisitionId] uniqueidentifier NULL;
GO
IF OBJECT_ID(N'dbo.PurchaseOrders', N'U') IS NOT NULL AND COL_LENGTH('dbo.PurchaseOrders', 'ScheduleType') IS NULL
    ALTER TABLE [dbo].[PurchaseOrders] ADD [ScheduleType] nvarchar(32) NULL;
GO
IF OBJECT_ID(N'dbo.PurchaseOrders', N'U') IS NOT NULL AND COL_LENGTH('dbo.PurchaseOrders', 'ScheduleStartDate') IS NULL
    ALTER TABLE [dbo].[PurchaseOrders] ADD [ScheduleStartDate] datetime2 NULL;
GO
IF OBJECT_ID(N'dbo.PurchaseOrders', N'U') IS NOT NULL AND COL_LENGTH('dbo.PurchaseOrders', 'ScheduleEndDate') IS NULL
    ALTER TABLE [dbo].[PurchaseOrders] ADD [ScheduleEndDate] datetime2 NULL;
GO
IF OBJECT_ID(N'dbo.PurchaseOrders', N'U') IS NOT NULL AND COL_LENGTH('dbo.PurchaseOrders', 'ShipTo') IS NULL
    ALTER TABLE [dbo].[PurchaseOrders] ADD [ShipTo] nvarchar(256) NULL;
GO
IF OBJECT_ID(N'dbo.PurchaseOrders', N'U') IS NOT NULL AND COL_LENGTH('dbo.PurchaseOrders', 'TaxApplicable') IS NULL
    ALTER TABLE [dbo].[PurchaseOrders] ADD [TaxApplicable] nvarchar(32) NULL;
GO
IF OBJECT_ID(N'dbo.PurchaseOrders', N'U') IS NOT NULL AND COL_LENGTH('dbo.PurchaseOrders', 'AdvancePaymentPercent') IS NULL
    ALTER TABLE [dbo].[PurchaseOrders] ADD [AdvancePaymentPercent] decimal(9,2) NOT NULL CONSTRAINT DF_PurchaseOrders_AdvancePaymentPercent DEFAULT(0);
GO
IF OBJECT_ID(N'dbo.PurchaseOrders', N'U') IS NOT NULL AND COL_LENGTH('dbo.PurchaseOrders', 'ApprovalStatus') IS NULL
    ALTER TABLE [dbo].[PurchaseOrders] ADD [ApprovalStatus] nvarchar(32) NOT NULL CONSTRAINT DF_PurchaseOrders_ApprovalStatus DEFAULT(N'Not Submitted');
GO
IF OBJECT_ID(N'dbo.PurchaseOrders', N'U') IS NOT NULL AND COL_LENGTH('dbo.PurchaseOrders', 'Remarks') IS NULL
    ALTER TABLE [dbo].[PurchaseOrders] ADD [Remarks] nvarchar(max) NULL;
GO
IF OBJECT_ID(N'dbo.PurchaseOrderDetails', N'U') IS NOT NULL AND COL_LENGTH('dbo.PurchaseOrderDetails', 'Specification') IS NULL
    ALTER TABLE [dbo].[PurchaseOrderDetails] ADD [Specification] nvarchar(512) NULL;
GO
IF OBJECT_ID(N'dbo.PurchaseOrderDetails', N'U') IS NOT NULL AND COL_LENGTH('dbo.PurchaseOrderDetails', 'Origin') IS NULL
    ALTER TABLE [dbo].[PurchaseOrderDetails] ADD [Origin] nvarchar(128) NULL;
GO
IF OBJECT_ID(N'dbo.PurchaseOrderDetails', N'U') IS NOT NULL AND COL_LENGTH('dbo.PurchaseOrderDetails', 'Brand') IS NULL
    ALTER TABLE [dbo].[PurchaseOrderDetails] ADD [Brand] nvarchar(128) NULL;
GO
IF OBJECT_ID(N'dbo.PurchaseOrderDetails', N'U') IS NOT NULL AND COL_LENGTH('dbo.PurchaseOrderDetails', 'Packing') IS NULL
    ALTER TABLE [dbo].[PurchaseOrderDetails] ADD [Packing] nvarchar(128) NULL;
GO
IF OBJECT_ID(N'dbo.PurchaseOrderDetails', N'U') IS NOT NULL AND COL_LENGTH('dbo.PurchaseOrderDetails', 'BatchWeight') IS NULL
    ALTER TABLE [dbo].[PurchaseOrderDetails] ADD [BatchWeight] nvarchar(64) NULL;
GO
IF OBJECT_ID(N'dbo.PurchaseOrderDetails', N'U') IS NOT NULL AND COL_LENGTH('dbo.PurchaseOrderDetails', 'RequiredDeliveryDate') IS NULL
    ALTER TABLE [dbo].[PurchaseOrderDetails] ADD [RequiredDeliveryDate] datetime2 NULL;
GO
IF OBJECT_ID(N'dbo.PurchaseOrderDetails', N'U') IS NOT NULL AND COL_LENGTH('dbo.PurchaseOrderDetails', 'QcRequired') IS NULL
    ALTER TABLE [dbo].[PurchaseOrderDetails] ADD [QcRequired] bit NOT NULL CONSTRAINT DF_PurchaseOrderDetails_QcRequired DEFAULT(1);
GO
IF OBJECT_ID(N'dbo.PurchaseOrderDetails', N'U') IS NOT NULL AND COL_LENGTH('dbo.PurchaseOrderDetails', 'Remarks') IS NULL
    ALTER TABLE [dbo].[PurchaseOrderDetails] ADD [Remarks] nvarchar(max) NULL;
GO
IF OBJECT_ID(N'dbo.PurchaseOrderApprovalSteps', N'U') IS NULL
CREATE TABLE [dbo].[PurchaseOrderApprovalSteps] (
    [Id] uniqueidentifier NOT NULL PRIMARY KEY,
    [TenantId] uniqueidentifier NOT NULL,
    [PurchaseOrderId] uniqueidentifier NOT NULL,
    [Round] int NOT NULL,
    [Sequence] int NOT NULL,
    [Role] nvarchar(128) NOT NULL,
    [Rule] nvarchar(512) NOT NULL,
    [Decision] nvarchar(32) NOT NULL,
    [ApproverUserId] nvarchar(64) NULL,
    [ApproverName] nvarchar(256) NULL,
    [DecisionDate] datetime2 NULL,
    [Comments] nvarchar(max) NULL,
    [EvidenceRef] nvarchar(256) NULL,
    [CreatedAt] datetime2 NOT NULL, [UpdatedAt] datetime2 NULL,
    [CreatedBy] nvarchar(max) NULL, [UpdatedBy] nvarchar(max) NULL,
    [IsActive] bit NOT NULL
);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_PurchaseOrderApprovalSteps_Lookup')
    CREATE INDEX [IX_PurchaseOrderApprovalSteps_Lookup] ON [dbo].[PurchaseOrderApprovalSteps] (TenantId, PurchaseOrderId);
GO
IF OBJECT_ID(N'dbo.PurchaseOrderSchedules', N'U') IS NULL
CREATE TABLE [dbo].[PurchaseOrderSchedules] (
    [Id] uniqueidentifier NOT NULL PRIMARY KEY,
    [TenantId] uniqueidentifier NOT NULL,
    [PurchaseOrderId] uniqueidentifier NOT NULL,
    [LineNo] int NOT NULL,
    [ItemId] uniqueidentifier NOT NULL,
    [DeliveryType] nvarchar(16) NOT NULL,
    [ScheduledDate] datetime2 NOT NULL,
    [ScheduledQty] decimal(18,4) NOT NULL,
    [Uom] nvarchar(32) NULL,
    [DeliveryLocation] nvarchar(256) NULL,
    [SupplierConfirmation] nvarchar(16) NOT NULL,
    [ActualDeliveryDate] datetime2 NULL,
    [ReceivedQty] decimal(18,4) NOT NULL,
    [Status] nvarchar(32) NOT NULL,
    [Remarks] nvarchar(max) NULL,
    [CreatedAt] datetime2 NOT NULL, [UpdatedAt] datetime2 NULL,
    [CreatedBy] nvarchar(max) NULL, [UpdatedBy] nvarchar(max) NULL,
    [IsActive] bit NOT NULL
);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_PurchaseOrderSchedules_Lookup')
    CREATE INDEX [IX_PurchaseOrderSchedules_Lookup] ON [dbo].[PurchaseOrderSchedules] (TenantId, PurchaseOrderId);
GO
IF OBJECT_ID(N'dbo.PoConversions', N'U') IS NULL
CREATE TABLE [dbo].[PoConversions] (
    [Id] uniqueidentifier NOT NULL PRIMARY KEY,
    [TenantId] uniqueidentifier NOT NULL,
    [ConversionNumber] nvarchar(64) NOT NULL,
    [SourceType] nvarchar(64) NOT NULL,
    [SourceId] uniqueidentifier NOT NULL,
    [SourceNumber] nvarchar(128) NULL,
    [VendorId] uniqueidentifier NULL,
    [Scope] nvarchar(max) NULL,
    [SourceQty] decimal(18,4) NOT NULL,
    [SourceValue] decimal(18,2) NOT NULL,
    [PurchaseOrderId] uniqueidentifier NULL,
    [ConversionDate] datetime2 NOT NULL,
    [ConvertedBy] nvarchar(256) NULL,
    [Status] nvarchar(16) NOT NULL,
    [ExceptionReason] nvarchar(max) NULL,
    [CreatedAt] datetime2 NOT NULL, [UpdatedAt] datetime2 NULL,
    [CreatedBy] nvarchar(max) NULL, [UpdatedBy] nvarchar(max) NULL,
    [IsActive] bit NOT NULL
);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_PoConversions_Lookup')
    CREATE INDEX [IX_PoConversions_Lookup] ON [dbo].[PoConversions] (TenantId, SourceId);
GO
IF OBJECT_ID(N'dbo.PoDispatches', N'U') IS NULL
CREATE TABLE [dbo].[PoDispatches] (
    [Id] uniqueidentifier NOT NULL PRIMARY KEY,
    [TenantId] uniqueidentifier NOT NULL,
    [DispatchNumber] nvarchar(64) NOT NULL,
    [PurchaseOrderId] uniqueidentifier NOT NULL,
    [SendMethod] nvarchar(32) NOT NULL,
    [VendorEmail] nvarchar(256) NULL,
    [VendorContact] nvarchar(256) NULL,
    [AttachmentRef] nvarchar(256) NULL,
    [Subject] nvarchar(512) NULL,
    [Message] nvarchar(max) NULL,
    [SentBy] nvarchar(256) NULL,
    [DispatchDate] datetime2 NULL,
    [Acknowledgement] nvarchar(64) NULL,
    [AcknowledgementDate] datetime2 NULL,
    [AcknowledgementRef] nvarchar(256) NULL,
    [Status] nvarchar(32) NOT NULL,
    [FollowUpDate] datetime2 NULL,
    [Remarks] nvarchar(max) NULL,
    [CreatedAt] datetime2 NOT NULL, [UpdatedAt] datetime2 NULL,
    [CreatedBy] nvarchar(max) NULL, [UpdatedBy] nvarchar(max) NULL,
    [IsActive] bit NOT NULL
);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_PoDispatches_Lookup')
    CREATE INDEX [IX_PoDispatches_Lookup] ON [dbo].[PoDispatches] (TenantId, PurchaseOrderId);
GO
