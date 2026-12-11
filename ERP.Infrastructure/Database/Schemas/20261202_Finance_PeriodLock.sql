-- Period lock: reason recorded when a month is closed. Idempotent; handles dbo or Finance.
SET QUOTED_IDENTIFIER ON;
IF OBJECT_ID('Finance.AccountingPeriods') IS NOT NULL AND COL_LENGTH('Finance.AccountingPeriods', 'CloseReason') IS NULL
    ALTER TABLE Finance.AccountingPeriods ADD CloseReason nvarchar(512) NULL;
IF OBJECT_ID('dbo.AccountingPeriods') IS NOT NULL AND COL_LENGTH('dbo.AccountingPeriods', 'CloseReason') IS NULL
    ALTER TABLE dbo.AccountingPeriods ADD CloseReason nvarchar(512) NULL;
