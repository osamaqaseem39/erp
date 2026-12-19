-- Questech HRMS §7: approved incentives are paid through payroll. Idempotent.
IF COL_LENGTH(N'HRM.IncentiveStatements', N'PayrollId') IS NULL
    ALTER TABLE [HRM].[IncentiveStatements] ADD [PayrollId] uniqueidentifier NULL;
IF COL_LENGTH(N'HRM.IncentiveStatements', N'PaidAt') IS NULL
    ALTER TABLE [HRM].[IncentiveStatements] ADD [PaidAt] datetime2 NULL;
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_HRM_IncentiveStatements_PayrollId' AND object_id = OBJECT_ID(N'[HRM].[IncentiveStatements]'))
    CREATE INDEX [IX_HRM_IncentiveStatements_PayrollId] ON [HRM].[IncentiveStatements] ([PayrollId]);
