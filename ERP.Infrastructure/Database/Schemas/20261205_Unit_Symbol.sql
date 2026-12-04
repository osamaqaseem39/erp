-- INV-003: units of measure keep their symbol (pcs, kg). The form sent it, but there was no column to store it.
IF OBJECT_ID(N'dbo.UnitsOfMeasure', N'U') IS NOT NULL AND COL_LENGTH('dbo.UnitsOfMeasure', 'Symbol') IS NULL
    ALTER TABLE [dbo].[UnitsOfMeasure] ADD [Symbol] nvarchar(20) NULL;
GO
IF OBJECT_ID(N'Inventory.UnitsOfMeasure', N'U') IS NOT NULL AND COL_LENGTH('Inventory.UnitsOfMeasure', 'Symbol') IS NULL
    ALTER TABLE [Inventory].[UnitsOfMeasure] ADD [Symbol] nvarchar(20) NULL;
GO
