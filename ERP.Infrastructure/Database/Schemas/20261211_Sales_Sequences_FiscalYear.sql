-- NUM-001: quote, sales order, dispatch, sales invoice and payment numbers restart each fiscal year
-- (QT-2627-00001). New tenants get this from SequenceCatalog; existing counters still on the old
-- calendar-year default move over. Counters a user set to another policy are left alone. Idempotent.
IF OBJECT_ID(N'Core.DocumentSequences', N'U') IS NOT NULL
BEGIN
    UPDATE Core.DocumentSequences
       SET ResetPolicy = N'FiscalYear'
     WHERE ResetPolicy = N'Yearly'
       AND SequenceKey IN (N'crm.quote', N'crm.salesOrder', N'sales.dispatchAdvice', N'sales.invoice', N'finance.payment');
END
