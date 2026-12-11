-- 20261020_AccountsModule_CoA_CPV added Remarks to only one of Finance/dbo.ChartOfAccounts
-- (it skipped when either had it). EF reads dbo, so patch each table that exists.
IF OBJECT_ID('dbo.ChartOfAccounts', 'U') IS NOT NULL AND COL_LENGTH('dbo.ChartOfAccounts', 'Remarks') IS NULL
    ALTER TABLE dbo.ChartOfAccounts ADD Remarks nvarchar(500) NULL;
GO
IF OBJECT_ID('Finance.ChartOfAccounts', 'U') IS NOT NULL AND COL_LENGTH('Finance.ChartOfAccounts', 'Remarks') IS NULL
    ALTER TABLE Finance.ChartOfAccounts ADD Remarks nvarchar(500) NULL;
GO
