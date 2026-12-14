-- CRM QA re-test 2026-12-14: enquiry/pre-cost line UOM + foil type, enquiry estimated value,
-- campaign owner. Idempotent; patches whichever schema holds the table.
IF OBJECT_ID(N'CRM.SaleEnquiryLines', N'U') IS NOT NULL AND COL_LENGTH(N'CRM.SaleEnquiryLines', N'Uom') IS NULL
    ALTER TABLE CRM.SaleEnquiryLines ADD Uom nvarchar(max) NULL;
IF OBJECT_ID(N'CRM.SaleEnquiryLines', N'U') IS NOT NULL AND COL_LENGTH(N'CRM.SaleEnquiryLines', N'FoilType') IS NULL
    ALTER TABLE CRM.SaleEnquiryLines ADD FoilType nvarchar(max) NULL;
IF OBJECT_ID(N'CRM.SalePreCostLines', N'U') IS NOT NULL AND COL_LENGTH(N'CRM.SalePreCostLines', N'Uom') IS NULL
    ALTER TABLE CRM.SalePreCostLines ADD Uom nvarchar(max) NULL;
IF OBJECT_ID(N'CRM.SalePreCostLines', N'U') IS NOT NULL AND COL_LENGTH(N'CRM.SalePreCostLines', N'FoilType') IS NULL
    ALTER TABLE CRM.SalePreCostLines ADD FoilType nvarchar(max) NULL;
IF OBJECT_ID(N'CRM.SaleEnquiries', N'U') IS NOT NULL AND COL_LENGTH(N'CRM.SaleEnquiries', N'EstimatedValue') IS NULL
    ALTER TABLE CRM.SaleEnquiries ADD EstimatedValue decimal(18,2) NULL;
IF OBJECT_ID(N'dbo.Campaigns', N'U') IS NOT NULL AND COL_LENGTH(N'dbo.Campaigns', N'OwnerUserId') IS NULL
    ALTER TABLE dbo.Campaigns ADD OwnerUserId uniqueidentifier NULL;
IF OBJECT_ID(N'CRM.Campaigns', N'U') IS NOT NULL AND COL_LENGTH(N'CRM.Campaigns', N'OwnerUserId') IS NULL
    ALTER TABLE CRM.Campaigns ADD OwnerUserId uniqueidentifier NULL;
-- Campaign attribution on leads and opportunities (campaign ROI).
IF OBJECT_ID(N'dbo.Leads', N'U') IS NOT NULL AND COL_LENGTH(N'dbo.Leads', N'CampaignId') IS NULL
    ALTER TABLE dbo.Leads ADD CampaignId uniqueidentifier NULL;
IF OBJECT_ID(N'CRM.Leads', N'U') IS NOT NULL AND COL_LENGTH(N'CRM.Leads', N'CampaignId') IS NULL
    ALTER TABLE CRM.Leads ADD CampaignId uniqueidentifier NULL;
IF OBJECT_ID(N'dbo.Opportunities', N'U') IS NOT NULL AND COL_LENGTH(N'dbo.Opportunities', N'CampaignId') IS NULL
    ALTER TABLE dbo.Opportunities ADD CampaignId uniqueidentifier NULL;
IF OBJECT_ID(N'CRM.Opportunities', N'U') IS NOT NULL AND COL_LENGTH(N'CRM.Opportunities', N'CampaignId') IS NULL
    ALTER TABLE CRM.Opportunities ADD CampaignId uniqueidentifier NULL;
