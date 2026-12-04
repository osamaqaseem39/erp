-- INV-002: a company's default warehouse. The form sent isDefault, but there was no column to store it.
IF OBJECT_ID(N'dbo.Warehouses', N'U') IS NOT NULL AND COL_LENGTH('dbo.Warehouses', 'IsDefault') IS NULL
    ALTER TABLE [dbo].[Warehouses] ADD [IsDefault] bit NOT NULL CONSTRAINT [DF_Warehouses_IsDefault] DEFAULT 0;
GO
