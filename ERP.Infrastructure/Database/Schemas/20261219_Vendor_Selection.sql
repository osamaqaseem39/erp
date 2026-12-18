-- Vendor selection (client audit forms: quotation & sample receipt, sample QC, vendor scorecard,
-- bid comparison). Idempotent; runs on every API startup.
IF OBJECT_ID(N'dbo.SupplierSamples', N'U') IS NULL
CREATE TABLE [dbo].[SupplierSamples] (
    [Id] uniqueidentifier NOT NULL PRIMARY KEY,
    [TenantId] uniqueidentifier NOT NULL,
    [SampleNumber] nvarchar(64) NOT NULL,
    [RfqId] uniqueidentifier NULL,
    [VendorId] uniqueidentifier NOT NULL,
    [ItemId] uniqueidentifier NOT NULL,
    [MaterialType] nvarchar(16) NOT NULL,
    [QuoteRef] nvarchar(128) NULL,
    [QuoteDate] datetime2 NULL,
    [QuotedUnitPrice] decimal(18,4) NOT NULL,
    [Currency] nvarchar(8) NOT NULL,
    [FreightCost] decimal(18,4) NOT NULL,
    [Moq] decimal(18,4) NOT NULL,
    [LeadTimeDays] int NOT NULL,
    [PaymentTerms] nvarchar(256) NULL,
    [QuoteValidUntil] datetime2 NULL,
    [ReceivedDate] datetime2 NOT NULL,
    [SampleQty] decimal(18,4) NOT NULL,
    [Uom] nvarchar(32) NULL,
    [BatchLotNumber] nvarchar(64) NULL,
    [SampleCondition] nvarchar(256) NULL,
    [DocumentsReceived] bit NOT NULL,
    [SentToQcAt] datetime2 NULL,
    [SentBy] nvarchar(max) NULL,
    [QcOwner] nvarchar(128) NULL,
    [RequiredTests] nvarchar(max) NULL,
    [AcceptanceCriteria] nvarchar(max) NULL,
    [Status] nvarchar(32) NOT NULL,
    [QcReportRef] nvarchar(128) NULL,
    [DecidedAt] datetime2 NULL,
    [DecidedBy] nvarchar(max) NULL,
    [DeviationCapaRef] nvarchar(128) NULL,
    [SelectionDecision] nvarchar(16) NULL,
    [SelectionReason] nvarchar(max) NULL,
    [Remarks] nvarchar(max) NULL,
    [CreatedAt] datetime2 NOT NULL, [UpdatedAt] datetime2 NULL,
    [CreatedBy] nvarchar(max) NULL, [UpdatedBy] nvarchar(max) NULL,
    [IsActive] bit NOT NULL DEFAULT 1
);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_SupplierSamples_Tenant_Vendor_Item')
    CREATE INDEX [IX_SupplierSamples_Tenant_Vendor_Item] ON [dbo].[SupplierSamples]([TenantId], [VendorId], [ItemId]);
GO
IF OBJECT_ID(N'dbo.SupplierSampleTests', N'U') IS NULL
CREATE TABLE [dbo].[SupplierSampleTests] (
    [Id] uniqueidentifier NOT NULL PRIMARY KEY,
    [TenantId] uniqueidentifier NOT NULL,
    [SampleId] uniqueidentifier NOT NULL
        CONSTRAINT [FK_SupplierSampleTests_Sample] FOREIGN KEY REFERENCES [dbo].[SupplierSamples]([Id]) ON DELETE CASCADE,
    [Parameter] nvarchar(512) NOT NULL,
    [AcceptanceCriteria] nvarchar(512) NULL,
    [Result] nvarchar(512) NULL,
    [Passed] bit NULL,
    [CreatedAt] datetime2 NOT NULL, [UpdatedAt] datetime2 NULL,
    [CreatedBy] nvarchar(max) NULL, [UpdatedBy] nvarchar(max) NULL,
    [IsActive] bit NOT NULL DEFAULT 1
);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_SupplierSampleTests_SampleId')
    CREATE INDEX [IX_SupplierSampleTests_SampleId] ON [dbo].[SupplierSampleTests]([SampleId]);
GO
IF OBJECT_ID(N'dbo.VendorEvaluations', N'U') IS NULL
CREATE TABLE [dbo].[VendorEvaluations] (
    [Id] uniqueidentifier NOT NULL PRIMARY KEY,
    [TenantId] uniqueidentifier NOT NULL,
    [EvaluationNumber] nvarchar(64) NOT NULL,
    [VendorId] uniqueidentifier NOT NULL,
    [SupplierCategory] nvarchar(16) NOT NULL,
    [MaterialProduct] nvarchar(256) NULL,
    [RfqId] uniqueidentifier NULL,
    [EvaluationDate] datetime2 NOT NULL,
    [EvaluatedBy] nvarchar(128) NULL,
    [QualityScore] int NOT NULL, [CommercialScore] int NOT NULL, [DeliveryScore] int NOT NULL, [TechnicalScore] int NOT NULL,
    [CapacityScore] int NOT NULL, [ComplianceScore] int NOT NULL, [ServiceScore] int NOT NULL, [RiskScore] int NOT NULL,
    [QualityGate] bit NOT NULL, [CapacityGate] bit NOT NULL, [ComplianceGate] bit NOT NULL,
    [WeightedScore] decimal(9,2) NOT NULL,
    [Recommendation] nvarchar(32) NOT NULL,
    [Status] nvarchar(16) NOT NULL,
    [ApprovedBy] nvarchar(max) NULL,
    [ApprovedAt] datetime2 NULL,
    [Evidence] nvarchar(max) NULL,
    [CreatedAt] datetime2 NOT NULL, [UpdatedAt] datetime2 NULL,
    [CreatedBy] nvarchar(max) NULL, [UpdatedBy] nvarchar(max) NULL,
    [IsActive] bit NOT NULL DEFAULT 1
);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_VendorEvaluations_Tenant_Vendor')
    CREATE INDEX [IX_VendorEvaluations_Tenant_Vendor] ON [dbo].[VendorEvaluations]([TenantId], [VendorId], [Status]);
GO
