using ERP.Infrastructure.Database;
using Microsoft.EntityFrameworkCore;

namespace ERP.Application.Common;

/// <summary>
/// Runs a document's status change and its ledger/stock writes as one database transaction:
/// either everything is saved, or (on an exception or a refused result) nothing is.
/// Joins an outer transaction when one is already open. Non-relational providers (unit tests) run the work as is.
/// </summary>
public static class LedgerTransaction
{
    public static async Task<T> RunAsync<T>(ERPDbContext? db, Func<Task<T>> work, Func<T, bool>? succeeded = null)
    {
        if (db == null || !db.Database.IsRelational() || db.Database.CurrentTransaction != null)
            return await work();

        await using var tx = await db.Database.BeginTransactionAsync();
        try
        {
            var result = await work();
            if (succeeded != null && !succeeded(result))
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                return result;
            }
            await tx.CommitAsync();
            return result;
        }
        catch
        {
            await tx.RollbackAsync();
            db.ChangeTracker.Clear();
            throw;
        }
    }
}
