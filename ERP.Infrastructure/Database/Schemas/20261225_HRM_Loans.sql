-- Questech HRMS §4: employee loans with instalment schedule (approved through QAAE, recovered via payroll). Idempotent.
IF SCHEMA_ID(N'HRM') IS NULL EXEC(N'CREATE SCHEMA [HRM]');

IF OBJECT_ID(N'[HRM].[EmployeeLoans]', N'U') IS NULL
BEGIN
    CREATE TABLE [HRM].[EmployeeLoans] (
        [Id] uniqueidentifier NOT NULL CONSTRAINT [PK_HRM_EmployeeLoans] PRIMARY KEY,
        [TenantId] uniqueidentifier NOT NULL,
        [EmployeeId] uniqueidentifier NOT NULL,
        [LoanNumber] nvarchar(40) NOT NULL,
        [LoanType] nvarchar(30) NOT NULL,
        [LoanDate] datetime2 NOT NULL,
        [Principal] decimal(18,2) NOT NULL,
        [InterestRatePercent] decimal(9,4) NOT NULL CONSTRAINT [DF_HRM_EmployeeLoans_Rate] DEFAULT 0,
        [Installments] int NOT NULL,
        [TotalRepayable] decimal(18,2) NOT NULL,
        [InstallmentAmount] decimal(18,2) NOT NULL,
        [FirstDeductionMonth] datetime2 NOT NULL,
        [RecoveredAmount] decimal(18,2) NOT NULL CONSTRAINT [DF_HRM_EmployeeLoans_Recovered] DEFAULT 0,
        [Status] nvarchar(30) NOT NULL,
        [Purpose] nvarchar(500) NULL,
        [Notes] nvarchar(2000) NULL,
        [ApprovedAt] datetime2 NULL,
        [ApprovedBy] nvarchar(100) NULL,
        [IsActive] bit NOT NULL CONSTRAINT [DF_HRM_EmployeeLoans_IsActive] DEFAULT 1,
        [CreatedAt] datetime2 NOT NULL CONSTRAINT [DF_HRM_EmployeeLoans_CreatedAt] DEFAULT SYSUTCDATETIME(),
        [UpdatedAt] datetime2 NULL,
        [CreatedBy] nvarchar(max) NULL,
        [UpdatedBy] nvarchar(max) NULL,
        CONSTRAINT [FK_HRM_EmployeeLoans_Employees] FOREIGN KEY ([EmployeeId]) REFERENCES [dbo].[Employees]([Id])
    );
    CREATE UNIQUE INDEX [UX_HRM_EmployeeLoans_Tenant_Number] ON [HRM].[EmployeeLoans]([TenantId], [LoanNumber]);
    CREATE INDEX [IX_HRM_EmployeeLoans_Tenant_Employee] ON [HRM].[EmployeeLoans]([TenantId], [EmployeeId]);
END

IF OBJECT_ID(N'[HRM].[EmployeeLoanInstallments]', N'U') IS NULL
BEGIN
    CREATE TABLE [HRM].[EmployeeLoanInstallments] (
        [Id] uniqueidentifier NOT NULL CONSTRAINT [PK_HRM_EmployeeLoanInstallments] PRIMARY KEY,
        [TenantId] uniqueidentifier NOT NULL,
        [LoanId] uniqueidentifier NOT NULL,
        [Sequence] int NOT NULL,
        [DueMonth] datetime2 NOT NULL,
        [Amount] decimal(18,2) NOT NULL,
        [PaidAmount] decimal(18,2) NOT NULL CONSTRAINT [DF_HRM_LoanInst_Paid] DEFAULT 0,
        [Status] nvarchar(20) NOT NULL,
        [PayrollId] uniqueidentifier NULL,
        [PaidAt] datetime2 NULL,
        [IsActive] bit NOT NULL CONSTRAINT [DF_HRM_LoanInst_IsActive] DEFAULT 1,
        [CreatedAt] datetime2 NOT NULL CONSTRAINT [DF_HRM_LoanInst_CreatedAt] DEFAULT SYSUTCDATETIME(),
        [UpdatedAt] datetime2 NULL,
        [CreatedBy] nvarchar(max) NULL,
        [UpdatedBy] nvarchar(max) NULL,
        CONSTRAINT [FK_HRM_LoanInst_Loans] FOREIGN KEY ([LoanId]) REFERENCES [HRM].[EmployeeLoans]([Id]) ON DELETE CASCADE
    );
    CREATE UNIQUE INDEX [UX_HRM_LoanInst_Tenant_Loan_Seq] ON [HRM].[EmployeeLoanInstallments]([TenantId], [LoanId], [Sequence]);
    CREATE INDEX [IX_HRM_LoanInst_Payroll] ON [HRM].[EmployeeLoanInstallments]([PayrollId]);
END
