-- Align live schema with the EF model (found by diffing the model against the live DB, 2026-12-03).

-- BankTransactions: ReconciliationId was only ever added to Finance.BankTransactions; EF reads dbo.
IF OBJECT_ID('dbo.BankTransactions', 'U') IS NOT NULL AND COL_LENGTH('dbo.BankTransactions', 'ReconciliationId') IS NULL
    ALTER TABLE dbo.BankTransactions ADD ReconciliationId uniqueidentifier NULL;
GO

-- BudgetLine entity (BudgetId/PeriodStart/PeriodEnd/Amount) next to dbo.Budgets.
-- Finance.BudgetLines is a different legacy design and is left alone.
IF OBJECT_ID('dbo.BudgetLines', 'U') IS NULL AND OBJECT_ID('dbo.Budgets', 'U') IS NOT NULL
BEGIN
    CREATE TABLE dbo.BudgetLines (
        Id uniqueidentifier NOT NULL CONSTRAINT PK_BudgetLines PRIMARY KEY,
        TenantId uniqueidentifier NOT NULL,
        BudgetId uniqueidentifier NOT NULL,
        PeriodStart datetime2 NOT NULL,
        PeriodEnd datetime2 NOT NULL,
        Amount decimal(18,2) NOT NULL,
        IsActive bit NOT NULL CONSTRAINT DF_BudgetLines_IsActive DEFAULT 1,
        CreatedAt datetime2 NOT NULL CONSTRAINT DF_BudgetLines_CreatedAt DEFAULT SYSUTCDATETIME(),
        UpdatedAt datetime2 NULL,
        CreatedBy nvarchar(max) NULL,
        UpdatedBy nvarchar(max) NULL,
        CONSTRAINT FK_BudgetLines_Budgets_BudgetId FOREIGN KEY (BudgetId) REFERENCES dbo.Budgets(Id) ON DELETE CASCADE
    );
    CREATE INDEX IX_BudgetLines_BudgetId ON dbo.BudgetLines(BudgetId);
END
GO
