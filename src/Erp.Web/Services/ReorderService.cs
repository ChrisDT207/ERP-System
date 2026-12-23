using Erp.Web.Data;
using Erp.Web.Domain;
using Erp.Web.Models;
using Microsoft.EntityFrameworkCore;

namespace Erp.Web.Services;

/// <summary>Low-stock alerts, and turning them into purchase orders.</summary>
public class ReorderService(ErpDbContext db, UnitOfWork work, PurchasingService purchasing)
{
    /// <summary>Active products whose available stock, over all warehouses, is at or below the reorder level.</summary>
    public IQueryable<Product> LowStock() => db.Products
        .Where(p => p.IsActive && p.ReorderLevel > 0 && p.StockLevels.Sum(l => l.OnHand - l.Reserved) <= p.ReorderLevel);

    public async Task<List<ReorderRow>> RowsAsync(IReadOnlyCollection<int>? productIds = null)
    {
        var rows = await LowStock().AsNoTracking()
            .Where(p => productIds == null || productIds.Contains(p.Id))
            .OrderBy(p => p.Name)
            .Select(p => new
            {
                Product = p,
                Supplier = p.PreferredSupplier,
                Available = p.StockLevels.Sum(l => l.OnHand - l.Reserved),
                Incoming = db.PurchaseOrderLines
                    .Where(l => l.ProductId == p.Id && (l.PurchaseOrder.Status == PurchaseOrderStatus.Draft
                        || l.PurchaseOrder.Status == PurchaseOrderStatus.Ordered || l.PurchaseOrder.Status == PurchaseOrderStatus.PartlyReceived))
                    .Sum(l => l.Quantity - l.ReceivedQuantity),
            }).ToListAsync();
        return rows.Select(r => new ReorderRow(r.Product, r.Supplier, r.Available, r.Incoming)).ToList();
    }

    /// <summary>Creates one draft purchase order per supplier for the chosen products.</summary>
    public Task<List<PurchaseOrder>> CreateDraftsAsync(IReadOnlyCollection<int> productIds, int warehouseId) => work.RunAsync(async () =>
    {
        // Locked, so two people pressing the button at once don't order the same goods twice.
        await work.LockProductsAsync(productIds);
        var rows = (await RowsAsync(productIds)).Where(r => r.Suggested > 0 && r.Supplier is { IsActive: true }).ToList();
        if (rows.Count == 0) throw new BusinessRuleException("There is nothing to order: the chosen products are on order already or have no active supplier.");

        var orders = new List<PurchaseOrder>();
        foreach (var group in rows.GroupBy(r => r.Supplier!.Id))
        {
            orders.Add(await purchasing.SaveDraftAsync(new PurchaseOrderInput
            {
                SupplierId = group.Key,
                WarehouseId = warehouseId,
                Notes = "Created from the reorder list.",
                Lines = group.Select(r => new OrderLineInput
                {
                    ProductId = r.Product.Id, Quantity = r.Suggested, Price = OrderMath.Round(r.Product.AverageCost),
                }).ToList(),
            }));
        }
        return orders;
    });
}

public record ReorderRow(Product Product, Supplier? Supplier, int Available, int Incoming)
{
    /// <summary>Nothing while enough is on its way; otherwise the usual quantity, or more when that would not lift stock above the level.</summary>
    public int Suggested => Available + Incoming > Product.ReorderLevel
        ? 0
        : Math.Max(Product.ReorderQuantity, Product.ReorderLevel + 1 - Available - Incoming);
}
