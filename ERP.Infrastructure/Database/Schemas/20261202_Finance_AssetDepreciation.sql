-- Fixed asset depreciation settings: method, life, salvage, rate, start. Idempotent; handles dbo or Finance.
SET QUOTED_IDENTIFIER ON;
IF OBJECT_ID('dbo.FixedAssets') IS NOT NULL AND COL_LENGTH('dbo.FixedAssets', 'DepreciationMethod') IS NULL
    ALTER TABLE dbo.FixedAssets ADD DepreciationMethod nvarchar(30) NULL;
IF OBJECT_ID('dbo.FixedAssets') IS NOT NULL AND COL_LENGTH('dbo.FixedAssets', 'UsefulLifeMonths') IS NULL
    ALTER TABLE dbo.FixedAssets ADD UsefulLifeMonths int NULL;
IF OBJECT_ID('dbo.FixedAssets') IS NOT NULL AND COL_LENGTH('dbo.FixedAssets', 'SalvageValue') IS NULL
    ALTER TABLE dbo.FixedAssets ADD SalvageValue decimal(18,2) NOT NULL CONSTRAINT DF_dbo_FixedAssets_SalvageValue DEFAULT(0);
IF OBJECT_ID('dbo.FixedAssets') IS NOT NULL AND COL_LENGTH('dbo.FixedAssets', 'DepreciationRate') IS NULL
    ALTER TABLE dbo.FixedAssets ADD DepreciationRate decimal(9,4) NULL;
IF OBJECT_ID('dbo.FixedAssets') IS NOT NULL AND COL_LENGTH('dbo.FixedAssets', 'DepreciationStartDate') IS NULL
    ALTER TABLE dbo.FixedAssets ADD DepreciationStartDate datetime2 NULL;
IF OBJECT_ID('Finance.FixedAssets') IS NOT NULL AND COL_LENGTH('Finance.FixedAssets', 'DepreciationMethod') IS NULL
    ALTER TABLE Finance.FixedAssets ADD DepreciationMethod nvarchar(30) NULL;
IF OBJECT_ID('Finance.FixedAssets') IS NOT NULL AND COL_LENGTH('Finance.FixedAssets', 'UsefulLifeMonths') IS NULL
    ALTER TABLE Finance.FixedAssets ADD UsefulLifeMonths int NULL;
IF OBJECT_ID('Finance.FixedAssets') IS NOT NULL AND COL_LENGTH('Finance.FixedAssets', 'SalvageValue') IS NULL
    ALTER TABLE Finance.FixedAssets ADD SalvageValue decimal(18,2) NOT NULL CONSTRAINT DF_Finance_FixedAssets_SalvageValue DEFAULT(0);
IF OBJECT_ID('Finance.FixedAssets') IS NOT NULL AND COL_LENGTH('Finance.FixedAssets', 'DepreciationRate') IS NULL
    ALTER TABLE Finance.FixedAssets ADD DepreciationRate decimal(9,4) NULL;
IF OBJECT_ID('Finance.FixedAssets') IS NOT NULL AND COL_LENGTH('Finance.FixedAssets', 'DepreciationStartDate') IS NULL
    ALTER TABLE Finance.FixedAssets ADD DepreciationStartDate datetime2 NULL;
