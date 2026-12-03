-- QA ORG-001: Company.Currency was ignored by EF, so currency changes never saved.
IF COL_LENGTH('Core.Companies', 'Currency') IS NULL
    ALTER TABLE [Core].[Companies] ADD [Currency] nvarchar(3) NOT NULL CONSTRAINT [DF_Companies_Currency] DEFAULT N'USD';
GO
