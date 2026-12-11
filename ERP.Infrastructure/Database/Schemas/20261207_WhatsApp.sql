-- CRM WhatsApp (Meta Cloud API): per-tenant account settings and the message log.
IF OBJECT_ID(N'dbo.WhatsAppAccounts', N'U') IS NULL
CREATE TABLE [dbo].[WhatsAppAccounts] (
    [Id] uniqueidentifier NOT NULL PRIMARY KEY,
    [TenantId] uniqueidentifier NOT NULL,
    [PhoneNumberId] nvarchar(64) NOT NULL,
    [BusinessAccountId] nvarchar(64) NOT NULL,
    [DisplayPhoneNumber] nvarchar(32) NULL,
    [AccessTokenProtected] nvarchar(max) NULL,
    [AppSecretProtected] nvarchar(max) NULL,
    [VerifyToken] nvarchar(128) NOT NULL,
    [AutoCreateLeads] bit NOT NULL DEFAULT 1,
    [CreatedAt] datetime2 NOT NULL,
    [UpdatedAt] datetime2 NULL,
    [CreatedBy] nvarchar(max) NULL,
    [UpdatedBy] nvarchar(max) NULL,
    [IsActive] bit NOT NULL DEFAULT 1
);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'UX_WhatsAppAccounts_PhoneNumberId')
    CREATE UNIQUE INDEX [UX_WhatsAppAccounts_PhoneNumberId] ON [dbo].[WhatsAppAccounts]([PhoneNumberId]);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'UX_WhatsAppAccounts_TenantId')
    CREATE UNIQUE INDEX [UX_WhatsAppAccounts_TenantId] ON [dbo].[WhatsAppAccounts]([TenantId]);
GO
IF OBJECT_ID(N'dbo.WhatsAppMessages', N'U') IS NULL
CREATE TABLE [dbo].[WhatsAppMessages] (
    [Id] uniqueidentifier NOT NULL PRIMARY KEY,
    [TenantId] uniqueidentifier NOT NULL,
    [WaMessageId] nvarchar(128) NULL,
    [Direction] nvarchar(8) NOT NULL,
    [ContactPhone] nvarchar(32) NOT NULL,
    [ContactName] nvarchar(256) NULL,
    [LeadId] uniqueidentifier NULL,
    [CustomerId] uniqueidentifier NULL,
    [ContactId] uniqueidentifier NULL,
    [MessageType] nvarchar(32) NOT NULL,
    [Body] nvarchar(max) NULL,
    [TemplateName] nvarchar(256) NULL,
    [Status] nvarchar(32) NOT NULL,
    [Error] nvarchar(max) NULL,
    [SentAt] datetime2 NOT NULL,
    [SentByUserId] uniqueidentifier NULL,
    [CreatedAt] datetime2 NOT NULL,
    [UpdatedAt] datetime2 NULL,
    [CreatedBy] nvarchar(max) NULL,
    [UpdatedBy] nvarchar(max) NULL,
    [IsActive] bit NOT NULL DEFAULT 1
);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_WhatsAppMessages_Tenant_Phone')
    CREATE INDEX [IX_WhatsAppMessages_Tenant_Phone] ON [dbo].[WhatsAppMessages]([TenantId], [ContactPhone], [SentAt]);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_WhatsAppMessages_WaMessageId')
    CREATE INDEX [IX_WhatsAppMessages_WaMessageId] ON [dbo].[WhatsAppMessages]([WaMessageId]);
GO
