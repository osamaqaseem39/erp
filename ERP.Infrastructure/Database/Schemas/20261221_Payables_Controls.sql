-- Payables controls (client audit: supplier invoice register, 3-way matching, payment voucher).
-- Idempotent; runs on every API startup.
IF OBJECT_ID(N'dbo.PurchaseInvoices', N'U') IS NOT NULL AND COL_LENGTH('dbo.PurchaseInvoices', 'GrnId') IS NULL
    ALTER TABLE [dbo].[PurchaseInvoices] ADD [GrnId] uniqueidentifier NULL;
GO
IF OBJECT_ID(N'dbo.PurchaseInvoices', N'U') IS NOT NULL AND COL_LENGTH('dbo.PurchaseInvoices', 'FreightAmount') IS NULL
    ALTER TABLE [dbo].[PurchaseInvoices] ADD [FreightAmount] decimal(18,2) NOT NULL CONSTRAINT DF_PurchaseInvoices_FreightAmount DEFAULT(0);
GO
IF OBJECT_ID(N'dbo.PurchaseInvoices', N'U') IS NOT NULL AND COL_LENGTH('dbo.PurchaseInvoices', 'WithholdingTax') IS NULL
    ALTER TABLE [dbo].[PurchaseInvoices] ADD [WithholdingTax] decimal(18,2) NOT NULL CONSTRAINT DF_PurchaseInvoices_WithholdingTax DEFAULT(0);
GO
IF OBJECT_ID(N'dbo.PurchaseInvoices', N'U') IS NOT NULL AND COL_LENGTH('dbo.PurchaseInvoices', 'PaymentTerms') IS NULL
    ALTER TABLE [dbo].[PurchaseInvoices] ADD [PaymentTerms] nvarchar(256) NULL;
GO
IF OBJECT_ID(N'dbo.PurchaseInvoices', N'U') IS NOT NULL AND COL_LENGTH('dbo.PurchaseInvoices', 'ReceivedBy') IS NULL
    ALTER TABLE [dbo].[PurchaseInvoices] ADD [ReceivedBy] nvarchar(256) NULL;
GO
IF OBJECT_ID(N'dbo.PurchaseInvoices', N'U') IS NOT NULL AND COL_LENGTH('dbo.PurchaseInvoices', 'AttachmentRef') IS NULL
    ALTER TABLE [dbo].[PurchaseInvoices] ADD [AttachmentRef] nvarchar(256) NULL;
GO
IF OBJECT_ID(N'dbo.PurchaseInvoices', N'U') IS NOT NULL AND COL_LENGTH('dbo.PurchaseInvoices', 'Remarks') IS NULL
    ALTER TABLE [dbo].[PurchaseInvoices] ADD [Remarks] nvarchar(max) NULL;
GO
IF OBJECT_ID(N'dbo.PurchaseInvoices', N'U') IS NOT NULL AND COL_LENGTH('dbo.PurchaseInvoices', 'MatchStatus') IS NULL
    ALTER TABLE [dbo].[PurchaseInvoices] ADD [MatchStatus] nvarchar(32) NULL;
GO
IF OBJECT_ID(N'dbo.ThreeWayMatches', N'U') IS NULL
CREATE TABLE [dbo].[ThreeWayMatches] (
    [Id] uniqueidentifier NOT NULL PRIMARY KEY,
    [TenantId] uniqueidentifier NOT NULL,
    [MatchNumber] nvarchar(64) NOT NULL,
    [PurchaseInvoiceId] uniqueidentifier NOT NULL,
    [PurchaseOrderId] uniqueidentifier NOT NULL,
    [VendorId] uniqueidentifier NOT NULL,
    [GrnNumbers] nvarchar(512) NULL,
    [PoAmount] decimal(18,2) NOT NULL,
    [GrnAcceptedValue] decimal(18,2) NOT NULL,
    [InvoiceAmount] decimal(18,2) NOT NULL,
    [PoVariance] decimal(18,2) NOT NULL,
    [GrnVariance] decimal(18,2) NOT NULL,
    [QtyMatch] nvarchar(16) NOT NULL,
    [PriceMatch] nvarchar(16) NOT NULL,
    [TaxMatch] nvarchar(16) NOT NULL,
    [DocumentsComplete] nvarchar(16) NOT NULL,
    [TolerancePercent] decimal(9,2) NOT NULL,
    [Result] nvarchar(16) NOT NULL,
    [Exception] nvarchar(max) NULL,
    [Resolution] nvarchar(max) NULL,
    [CheckedByUserId] nvarchar(64) NULL,
    [CheckedBy] nvarchar(256) NULL,
    [CheckDate] datetime2 NOT NULL,
    [FinanceApproval] nvarchar(32) NOT NULL,
    [ApprovedBy] nvarchar(256) NULL,
    [ApprovalDate] datetime2 NULL,
    [ApprovalComments] nvarchar(max) NULL,
    [CreatedAt] datetime2 NOT NULL, [UpdatedAt] datetime2 NULL,
    [CreatedBy] nvarchar(max) NULL, [UpdatedBy] nvarchar(max) NULL,
    [IsActive] bit NOT NULL
);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_ThreeWayMatches_Lookup')
    CREATE INDEX [IX_ThreeWayMatches_Lookup] ON [dbo].[ThreeWayMatches] (TenantId, PurchaseInvoiceId);
GO
IF OBJECT_ID(N'dbo.ThreeWayMatchLines', N'U') IS NULL
CREATE TABLE [dbo].[ThreeWayMatchLines] (
    [Id] uniqueidentifier NOT NULL PRIMARY KEY,
    [TenantId] uniqueidentifier NOT NULL,
    [MatchId] uniqueidentifier NOT NULL,
    [ItemId] uniqueidentifier NOT NULL,
    [PoQty] decimal(18,4) NOT NULL,
    [GrnQty] decimal(18,4) NOT NULL,
    [InvoiceQty] decimal(18,4) NOT NULL,
    [PoPrice] decimal(18,4) NOT NULL,
    [InvoicePrice] decimal(18,4) NOT NULL,
    [QtyOk] bit NOT NULL,
    [PriceOk] bit NOT NULL,
    [Note] nvarchar(512) NULL,
    [CreatedAt] datetime2 NOT NULL, [UpdatedAt] datetime2 NULL,
    [CreatedBy] nvarchar(max) NULL, [UpdatedBy] nvarchar(max) NULL,
    [IsActive] bit NOT NULL
);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_ThreeWayMatchLines_Lookup')
    CREATE INDEX [IX_ThreeWayMatchLines_Lookup] ON [dbo].[ThreeWayMatchLines] (MatchId);
GO
IF OBJECT_ID(N'dbo.PaymentVouchers', N'U') IS NULL
CREATE TABLE [dbo].[PaymentVouchers] (
    [Id] uniqueidentifier NOT NULL PRIMARY KEY,
    [TenantId] uniqueidentifier NOT NULL,
    [VoucherNumber] nvarchar(64) NOT NULL,
    [VendorId] uniqueidentifier NOT NULL,
    [PurchaseInvoiceId] uniqueidentifier NOT NULL,
    [BillId] uniqueidentifier NULL,
    [PurchaseOrderId] uniqueidentifier NULL,
    [MatchId] uniqueidentifier NULL,
    [Currency] nvarchar(8) NOT NULL,
    [InvoiceTotal] decimal(18,2) NOT NULL,
    [ApprovedPayable] decimal(18,2) NOT NULL,
    [AdvancePaid] decimal(18,2) NOT NULL,
    [Withholding] decimal(18,2) NOT NULL,
    [NetPayment] decimal(18,2) NOT NULL,
    [PaymentDueDate] datetime2 NULL,
    [PaymentDate] datetime2 NULL,
    [PaymentMethod] nvarchar(32) NOT NULL,
    [BankAccountId] uniqueidentifier NULL,
    [TransactionRef] nvarchar(128) NULL,
    [PreparedByUserId] nvarchar(64) NULL,
    [PreparedBy] nvarchar(256) NULL,
    [CheckedByUserId] nvarchar(64) NULL,
    [CheckedBy] nvarchar(256) NULL,
    [AuthorizedByUserId] nvarchar(64) NULL,
    [AuthorizedBy] nvarchar(256) NULL,
    [Status] nvarchar(32) NOT NULL,
    [HeldFromStatus] nvarchar(32) NULL,
    [PaymentId] uniqueidentifier NULL,
    [RemittanceRef] nvarchar(128) NULL,
    [Remarks] nvarchar(max) NULL,
    [CreatedAt] datetime2 NOT NULL, [UpdatedAt] datetime2 NULL,
    [CreatedBy] nvarchar(max) NULL, [UpdatedBy] nvarchar(max) NULL,
    [IsActive] bit NOT NULL
);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_PaymentVouchers_Lookup')
    CREATE INDEX [IX_PaymentVouchers_Lookup] ON [dbo].[PaymentVouchers] (TenantId, PurchaseInvoiceId);
GO
