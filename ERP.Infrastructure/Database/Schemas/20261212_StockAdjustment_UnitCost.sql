-- INV-004: stock adjustment lines carry the unit cost of stock added (Increase, or a Count surplus),
-- so the stock ledger and the Inventory journal are valued at what the stock cost. Idempotent.
IF OBJECT_ID(N'dbo.StockAdjustmentLines', N'U') IS NOT NULL AND COL_LENGTH(N'dbo.StockAdjustmentLines', N'UnitCost') IS NULL
    ALTER TABLE dbo.StockAdjustmentLines ADD UnitCost decimal(18,4) NOT NULL CONSTRAINT DF_StockAdjustmentLines_UnitCost DEFAULT (0);
