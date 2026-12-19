-- Client audit (payables): map the new WithholdingTaxPayable purpose to account 2130
-- "Withholding tax payable" for every tenant that has it and no mapping yet. Idempotent.
IF OBJECT_ID('dbo.AccountDefaults', 'U') IS NOT NULL AND OBJECT_ID('dbo.ChartOfAccounts', 'U') IS NOT NULL
BEGIN
    INSERT INTO dbo.AccountDefaults (AccountDefaultId, Id, TenantId, Purpose, AccountId, IsActive, CreatedAt, CreatedBy)
    SELECT x.NewId, x.NewId, x.TenantId, 'WithholdingTaxPayable', x.AccountId, 1, SYSUTCDATETIME(), 'system'
    FROM (
        SELECT NEWID() AS NewId, c.TenantId, c.AccountId,
               ROW_NUMBER() OVER (PARTITION BY c.TenantId ORDER BY c.CreatedAt) AS rn
        FROM dbo.ChartOfAccounts c
        WHERE c.AccountCode = '2130' AND c.IsActive = 1
          AND NOT EXISTS (SELECT 1 FROM dbo.AccountDefaults d WHERE d.TenantId = c.TenantId AND d.Purpose = 'WithholdingTaxPayable')
    ) x
    WHERE x.rn = 1;
END
GO
