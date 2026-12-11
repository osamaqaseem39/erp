using ERP.Shared.DTOs.Finance;
using ERP.Shared.Exceptions;

namespace ERP.Application.Finance;

/// <summary>
/// Journals written by a business document (invoice, bill, payment, dispatch, credit/debit note, transfer)
/// are undone only through that document (void it, or issue a credit/debit note). Reversing or unposting
/// one directly would leave the document open with nothing behind it in the books (FIN-015).
/// </summary>
public static class DocumentJournals
{
    private static readonly HashSet<string> DocumentTables = new(StringComparer.OrdinalIgnoreCase)
    {
        DocumentPostingService.Invoices, DocumentPostingService.Bills, DocumentPostingService.Payments,
        DocumentPostingService.DispatchAdvices, DocumentPostingService.StockAdjustments, "CreditMemos", "DebitMemos",
        "SalesCreditNotes", "PurchaseDebitNotes", "FundTransfers",
    };


    public static bool IsDocumentJournal(string? table) => !string.IsNullOrWhiteSpace(table) && DocumentTables.Contains(table);

    public static void EnsureManualUndoAllowed(JournalDto? journal, string action)
    {
        if (journal == null || !IsDocumentJournal(journal.EntityReferenceTable)) return;
        var number = string.IsNullOrWhiteSpace(journal.JournalNumber) ? "This journal" : $"Journal {journal.JournalNumber}";
        throw new ValidationException(
            $"{number} was created by a document ({journal.EntityReferenceTable}), so it can't be {action} here. " +
            "Void the document or issue a credit/debit note instead.");
    }
}
