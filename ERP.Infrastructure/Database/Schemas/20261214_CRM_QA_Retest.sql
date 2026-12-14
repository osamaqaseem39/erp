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
