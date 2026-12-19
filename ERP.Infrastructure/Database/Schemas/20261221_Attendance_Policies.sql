-- Attendance WP 2: attendance policies (scoped rules, grace, half-day, deductions, overtime). Idempotent.
IF OBJECT_ID('dbo.AttendancePolicies') IS NULL
BEGIN
    CREATE TABLE [dbo].[AttendancePolicies] (
        [Id] uniqueidentifier NOT NULL CONSTRAINT [PK_AttendancePolicies] PRIMARY KEY,
        [Name] nvarchar(100) NOT NULL,
        [Code] nvarchar(20) NULL,
        [IsDefault] bit NOT NULL,
        [Description] nvarchar(500) NULL,
        [CompanyId] uniqueidentifier NULL,
        [BranchId] uniqueidentifier NULL,
        [DepartmentId] uniqueidentifier NULL,
        [Designation] nvarchar(100) NULL,
        [EmploymentType] nvarchar(50) NULL,
        [LateGraceMinutes] int NULL,
        [EarlyLeaveGraceMinutes] int NULL,
        [HalfDayIfLateByMinutes] int NULL,
        [MissingCheckOutAsAbsent] bit NOT NULL,
        [LatesPerDeduction] int NOT NULL,
        [LateDeductionDays] decimal(5,2) NOT NULL,
        [EarlyLeavesPerDeduction] int NOT NULL,
        [EarlyDeductionDays] decimal(5,2) NOT NULL,
        [AbsentDeductionDays] decimal(5,2) NOT NULL,
        [HalfDayDeductionDays] decimal(5,2) NOT NULL,
        [DeductLateMinutes] bit NOT NULL,
        [OvertimeAllowed] bit NOT NULL,
        [OvertimeAfterMinutes] int NULL,
        [TenantId] uniqueidentifier NOT NULL,
        [CreatedAt] datetime2 NOT NULL,
        [UpdatedAt] datetime2 NULL,
        [CreatedBy] nvarchar(max) NULL,
        [UpdatedBy] nvarchar(max) NULL,
        [IsActive] bit NOT NULL
    );
    CREATE INDEX [IX_AttendancePolicies_TenantId] ON [dbo].[AttendancePolicies] ([TenantId]);
END
