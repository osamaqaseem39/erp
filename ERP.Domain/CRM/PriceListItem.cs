using ERP.Domain;

namespace ERP.Domain.CRM;

/// <summary>One item's price on a price list.</summary>
public class PriceListItem : BaseEntity
{
    public Guid PriceListId { get; set; }
    public Guid ItemId { get; set; }
    public decimal UnitPrice { get; set; }
    /// <summary>Price applies from this quantity upward (tiered pricing).</summary>
    public decimal MinQuantity { get; set; } = 1;
    public decimal DiscountPercent { get; set; }
    public string? Notes { get; set; }
}
