using ERP.Infrastructure.Database;
using ERP.Shared.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace ERP.Application.Common;

/// <summary>
/// SAL-006: dispatches and invoices made from a sales order need the order to be approved first.
/// Enforced in the services so the API refuses it whatever the client does.
/// </summary>
public static class SalesOrderGate
{
    /// <summary>Statuses from approval onwards (an order may be dispatched or invoiced in parts).</summary>
    public static readonly string[] ApprovedOrLater = ["Approved", "Shipped", "PartiallyShipped", "Delivered", "Invoiced"];

    public static async Task EnsureApprovedAsync(ERPDbContext db, Guid salesOrderId, Guid tenantId, string document)
    {
        var order = await db.SalesOrders.AsNoTracking()
            .Where(o => o.Id == salesOrderId && o.TenantId == tenantId)
            .Select(o => new { o.OrderNumber, o.Status })
            .FirstOrDefaultAsync()
            ?? throw new ValidationException("The sales order for this " + document + " wasn't found.");

        if (!ApprovedOrLater.Any(s => string.Equals(s, order.Status, StringComparison.OrdinalIgnoreCase)))
            throw new ValidationException(
                $"Sales order {order.OrderNumber} is {order.Status}. It must be approved before you can create {Article(document)} {document} from it.");
    }

    /// <summary>"an invoice", "a dispatch advice".</summary>
    public static string Article(string noun) =>
        !string.IsNullOrEmpty(noun) && "aeiouAEIOU".Contains(noun[0]) ? "an" : "a";
}
