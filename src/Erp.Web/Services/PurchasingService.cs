using Erp.Web.Data;
using Erp.Web.Domain;
using Erp.Web.Models;
using Microsoft.EntityFrameworkCore;

namespace Erp.Web.Services;

/// <summary>The life of a purchase order: Draft → Ordered → Partly received → Received (or closed short).</summary>
public class PurchasingService(ErpDbContext db, UnitOfWork work, StockService stock, Display display)
{
    public Task<PurchaseOrder> SaveDraftAsync(PurchaseOrderInput input) => work.RunAsync(async () =>
    {
        var lines = OrderMath.Clean(input.Lines);
        PurchaseOrder order;
        if (input.Id == 0)
        {
            order = new PurchaseOrder { OrderDate = display.Today };
            db.PurchaseOrders.Add(order);
        }
        else
        {
            order = await LoadLockedAsync(input.Id);
            Require(order, [PurchaseOrderStatus.Draft], "changed");
            db.Entry(order).Property(o => o.RowVersion).OriginalValue = input.RowVersion ?? [];
            // Also counts as a change of the order when only the lines differ.
            db.Entry(order).Property(o => o.UpdatedAt).IsModified = true;
        }

        var supplier = await db.Suppliers.FindAsync(input.SupplierId) ?? throw new BusinessRuleException("Choose a supplier.");
        if (!supplier.IsActive && order.SupplierId != supplier.Id) throw new BusinessRuleException($"{supplier.Name} is no longer active.");
        await stock.RequireWarehouseAsync(input.WarehouseId);

        order.SupplierId = input.SupplierId;
        order.WarehouseId = input.WarehouseId;
        order.ExpectedDate = input.ExpectedDate;
        order.Notes = input.Notes?.Trim();

        var ids = lines.Select(l => l.ProductId!.Value).ToList();
        if (await db.Products.CountAsync(p => ids.Contains(p.Id)) != ids.Count) throw new BusinessRuleException("A product no longer exists.");
        order.Lines.Clear();
        foreach (var line in lines)
        {
            order.Lines.Add(new PurchaseOrderLine
            {
                ProductId = line.ProductId!.Value, Quantity = line.Quantity!.Value, UnitCost = OrderMath.Round(line.Price!.Value),
            });
        }
        order.Total = order.Lines.Sum(l => l.Quantity * l.UnitCost);
        if (order.Id == 0) order.Number = await db.NextNumberAsync("PO");
        await db.SaveChangesAsync();
        return order;
    });

    /// <summary>Marks the order as sent to the supplier.</summary>
    public Task PlaceAsync(int id) => work.RunAsync(async () =>
    {
        var order = await LoadLockedAsync(id);
        Require(order, [PurchaseOrderStatus.Draft], "placed");
        order.Status = PurchaseOrderStatus.Ordered;
        order.OrderDate = display.Today;
        order.ExpectedDate ??= display.Today.AddDays(order.Supplier.LeadTimeDays);
        await db.SaveChangesAsync();
    });

    /// <summary>Books a delivery, which may be only part of the order: stock, average cost, history and order together.</summary>
    public Task ReceiveAsync(ReceiveInput input) => work.RunAsync(async () =>
    {
        var order = await LoadLockedAsync(input.Id);
        Require(order, [PurchaseOrderStatus.Ordered, PurchaseOrderStatus.PartlyReceived], "received");
        // Stops a delivery from being booked twice by a second click or a colleague.
        if (input.RowVersion is null || !order.RowVersion.SequenceEqual(input.RowVersion))
            throw new BusinessRuleException("Somebody already changed this order while you had it open. Check what is still outstanding and try again.");

        var received = order.Lines.Select(l => (Line: l, Quantity: input.Quantities.GetValueOrDefault(l.Id) ?? 0)).Where(r => r.Quantity != 0).ToList();
        if (received.Count == 0) throw new BusinessRuleException("Enter the quantity that arrived on at least one line.");

        var ids = received.Select(r => r.Line.ProductId).ToList();
        await work.LockProductsAsync(ids);
        await db.Products.Where(p => ids.Contains(p.Id)).LoadAsync();

        foreach (var (line, quantity) in received)
        {
            if (quantity < 0 || quantity > line.Outstanding)
                throw new BusinessRuleException($"{line.Product.Name}: enter between 0 and {line.Outstanding:N0}. If more arrived, add the extra with a stock adjustment.");
            var movement = await stock.ReceiveAsync(line.Product, order.WarehouseId, quantity, line.UnitCost, MovementType.Purchase, input.DeliveryNote?.Trim());
            movement.PurchaseOrderId = order.Id;
            line.ReceivedQuantity += quantity;
        }

        order.Status = order.Lines.All(l => l.Outstanding == 0) ? PurchaseOrderStatus.Received : PurchaseOrderStatus.PartlyReceived;
        // A second partial delivery changes only lines; the order must still get a new version.
        db.Entry(order).Property(o => o.UpdatedAt).IsModified = true;
        await db.SaveChangesAsync();
    });

    /// <summary>Stops an order. What already arrived stays in stock; the rest is no longer expected.</summary>
    public Task CancelAsync(int id) => work.RunAsync(async () =>
    {
        var order = await LoadLockedAsync(id);
        Require(order, [PurchaseOrderStatus.Draft, PurchaseOrderStatus.Ordered, PurchaseOrderStatus.PartlyReceived], "cancelled");
        order.Status = order.Status == PurchaseOrderStatus.PartlyReceived ? PurchaseOrderStatus.ClosedShort : PurchaseOrderStatus.Cancelled;
        await db.SaveChangesAsync();
    });

    private async Task<PurchaseOrder> LoadLockedAsync(int id)
    {
        await db.LockAsync<PurchaseOrder>(id);
        return await db.PurchaseOrders.Include(o => o.Lines).Include(o => o.Supplier)
            .FirstOrDefaultAsync(o => o.Id == id) ?? throw new BusinessRuleException("That order no longer exists.");
    }

    private static void Require(PurchaseOrder order, PurchaseOrderStatus[] allowed, string action)
    {
        if (!allowed.Contains(order.Status))
            throw new BusinessRuleException($"{order.Number} is {order.Status.Label().ToLowerInvariant()}, so it cannot be {action}.");
    }
}
