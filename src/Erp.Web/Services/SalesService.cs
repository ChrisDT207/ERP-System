using Erp.Web.Data;
using Erp.Web.Domain;
using Erp.Web.Models;
using Microsoft.EntityFrameworkCore;

namespace Erp.Web.Services;

/// <summary>
/// The life of a sales order: Draft → Confirmed (stock is reserved) → Fulfilled (stock leaves, an invoice appears).
/// </summary>
public class SalesService(ErpDbContext db, UnitOfWork work, StockService stock, ICurrentUser user, Display display)
{
    /// <summary>Creates a draft, or replaces the contents of one.</summary>
    public Task<SalesOrder> SaveDraftAsync(SalesOrderInput input) => work.RunAsync(async () =>
    {
        var lines = OrderMath.Clean(input.Lines);
        SalesOrder order;
        if (input.Id == 0)
        {
            order = new SalesOrder { OrderDate = display.Today };
            db.SalesOrders.Add(order);
        }
        else
        {
            order = await LoadLockedAsync(input.Id);
            Require(order, SalesOrderStatus.Draft, "changed");
            db.Entry(order).Property(o => o.RowVersion).OriginalValue = input.RowVersion ?? [];
            // Also counts as a change of the order when only the lines differ.
            db.Entry(order).Property(o => o.UpdatedAt).IsModified = true;
        }

        var customer = await db.Customers.FindAsync(input.CustomerId) ?? throw new BusinessRuleException("Choose a customer.");
        if (!customer.IsActive && order.CustomerId != customer.Id) throw new BusinessRuleException($"{customer.Name} is no longer active.");
        await stock.RequireWarehouseAsync(input.WarehouseId);

        order.CustomerId = input.CustomerId;
        order.WarehouseId = input.WarehouseId;
        order.RequiredDate = input.RequiredDate;
        order.CustomerReference = input.CustomerReference?.Trim();
        order.Notes = input.Notes?.Trim();

        var ids = lines.Select(l => l.ProductId!.Value).ToList();
        var products = await db.Products.Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id);
        order.Lines.Clear();
        foreach (var line in lines)
        {
            if (!products.TryGetValue(line.ProductId!.Value, out var product)) throw new BusinessRuleException("A product no longer exists.");
            var price = OrderMath.Round(line.Price!.Value);
            var discount = OrderMath.Round(line.DiscountPercent ?? 0);
            var (net, tax) = OrderMath.Line(line.Quantity!.Value, price, discount, product.TaxRate);
            order.Lines.Add(new SalesOrderLine
            {
                ProductId = product.Id, Description = product.Name, Quantity = line.Quantity.Value,
                UnitPrice = price, DiscountPercent = discount, TaxRate = product.TaxRate, Net = net, Tax = tax,
            });
        }
        order.Subtotal = order.Lines.Sum(l => l.Net);
        order.Tax = order.Lines.Sum(l => l.Tax);
        order.Total = order.Subtotal + order.Tax;

        // Last, because every other order that is being created waits for the number.
        if (order.Id == 0) order.Number = await db.NextNumberAsync("SO");
        await db.SaveChangesAsync();
        return order;
    });

    /// <summary>Accepts the order and reserves its stock, so it cannot be promised twice.</summary>
    public Task ConfirmAsync(int id) => work.RunAsync(async () =>
    {
        var order = await LoadLockedAsync(id);
        Require(order, SalesOrderStatus.Draft, "confirmed");
        await db.LockAsync<Customer>(order.CustomerId);
        await RequireCreditAsync(order);
        await stock.RequireWarehouseAsync(order.WarehouseId);
        await LockProductsAsync(order);

        var problems = new List<string>();
        foreach (var line in order.Lines)
        {
            if (!line.Product.IsActive) problems.Add($"{line.Product.Name} is no longer sold");
            var level = await stock.LevelAsync(line.ProductId, order.WarehouseId);
            if (level.Available < line.Quantity)
                problems.Add($"{line.Product.Name}: {line.Quantity:N0} needed, {level.Available:N0} available");
            else
                level.Reserved += line.Quantity;
        }
        if (problems.Count > 0) throw new BusinessRuleException($"{order.Number} cannot be confirmed. {string.Join("; ", problems)}.");

        order.Status = SalesOrderStatus.Confirmed;
        await db.SaveChangesAsync();
    });

    /// <summary>Back to draft, to change a confirmed order. Its stock becomes available again.</summary>
    public Task ReturnToDraftAsync(int id) => work.RunAsync(async () =>
    {
        var order = await LoadLockedAsync(id);
        Require(order, SalesOrderStatus.Confirmed, "returned to draft");
        await ReleaseAsync(order);
        order.Status = SalesOrderStatus.Draft;
        await db.SaveChangesAsync();
    });

    public Task CancelAsync(int id) => work.RunAsync(async () =>
    {
        var order = await LoadLockedAsync(id);
        Require(order, [SalesOrderStatus.Draft, SalesOrderStatus.Confirmed], "cancelled");
        if (order.Status == SalesOrderStatus.Confirmed) await ReleaseAsync(order);
        order.Status = SalesOrderStatus.Cancelled;
        await db.SaveChangesAsync();
    });

    /// <summary>
    /// Ships the order. In one transaction: stock and reservation go down, each movement is recorded,
    /// the cost of the goods is fixed on the lines, the invoice is created, and the order is closed.
    /// If any step fails, none of it happened.
    /// </summary>
    public Task<Invoice> FulfilAsync(int id) => work.RunAsync(async () =>
    {
        var order = await LoadLockedAsync(id);
        Require(order, SalesOrderStatus.Confirmed, "fulfilled");
        await LockProductsAsync(order);

        foreach (var line in order.Lines)
        {
            var level = await stock.LevelAsync(line.ProductId, order.WarehouseId);
            if (level.Reserved < line.Quantity || level.OnHand < line.Quantity)
                throw new BusinessRuleException($"There is not enough {line.Product.Name} in {order.Warehouse.Name}.");
            level.Reserved -= line.Quantity;
            line.UnitCost = line.Product.AverageCost;
            stock.Move(level, -line.Quantity, MovementType.Sale, line.UnitCost).SalesOrderId = order.Id;
        }

        order.Status = SalesOrderStatus.Fulfilled;
        order.FulfilledAt = display.NowUtc;
        var customer = order.Customer;
        var invoice = new Invoice
        {
            SalesOrderId = order.Id,
            CustomerId = customer.Id,
            BillToName = customer.Name,
            BillToAddress = customer.Address,
            BillToTaxNumber = customer.TaxNumber,
            IssueDate = display.Today,
            DueDate = display.Today.AddDays(customer.PaymentTermsDays),
            Subtotal = order.Subtotal,
            Tax = order.Tax,
            Total = order.Total,
            Number = await db.NextNumberAsync("INV"),
        };
        db.Invoices.Add(invoice);
        await db.SaveChangesAsync();
        return invoice;
    });

    /// <summary>Undoes a fulfilment, for goods that came back: stock returns, the invoice becomes void, the order is cancelled.</summary>
    public Task ReverseAsync(int id) => work.RunAsync(async () =>
    {
        var order = await LoadLockedAsync(id);
        Require(order, SalesOrderStatus.Fulfilled, "reversed");
        await LockProductsAsync(order);
        var invoiceId = await db.Invoices.Where(i => i.SalesOrderId == id).Select(i => i.Id).SingleAsync();
        await db.LockAsync<Invoice>(invoiceId);
        var invoice = await db.Invoices.SingleAsync(i => i.Id == invoiceId);
        if (invoice.AmountPaid > 0)
            throw new BusinessRuleException($"{invoice.Number} has payments. Remove them first, after refunding the customer.");

        foreach (var line in order.Lines)
        {
            // The goods return at the cost they left with.
            var movement = await stock.ReceiveAsync(line.Product, order.WarehouseId, line.Quantity, line.UnitCost, MovementType.SaleReversed);
            movement.SalesOrderId = order.Id;
        }
        invoice.IsVoid = true;
        order.Status = SalesOrderStatus.Cancelled;
        await db.SaveChangesAsync();
    });

    /// <summary>What the customer owes on invoices, plus confirmed orders that are not invoiced yet.</summary>
    public async Task<decimal> CreditUsedAsync(int customerId) =>
        await db.Invoices.Where(i => i.CustomerId == customerId && !i.IsVoid).SumAsync(i => i.Total - i.AmountPaid)
        + await db.SalesOrders.Where(o => o.CustomerId == customerId && o.Status == SalesOrderStatus.Confirmed).SumAsync(o => o.Total);

    private async Task RequireCreditAsync(SalesOrder order)
    {
        // A manager's confirmation counts as approval.
        if (user.IsManager) return;
        await db.Entry(order.Customer).ReloadAsync();
        if (order.Customer.CreditLimit is not { } limit) return;
        var used = await CreditUsedAsync(order.CustomerId);
        if (used + order.Total > limit)
            throw new BusinessRuleException(
                $"{order.Customer.Name} would owe {display.Money(used + order.Total)}, over the credit limit of {display.Money(limit)}. A manager can confirm this order.");
    }

    private async Task ReleaseAsync(SalesOrder order)
    {
        await LockProductsAsync(order);
        foreach (var line in order.Lines) (await stock.LevelAsync(line.ProductId, order.WarehouseId)).Reserved -= line.Quantity;
    }

    private async Task<SalesOrder> LoadLockedAsync(int id)
    {
        await db.LockAsync<SalesOrder>(id);
        return await db.SalesOrders.Include(o => o.Lines).Include(o => o.Customer).Include(o => o.Warehouse)
            .FirstOrDefaultAsync(o => o.Id == id) ?? throw new BusinessRuleException("That order no longer exists.");
    }

    /// <summary>Locks the products first and reads them afterwards, so costs are current.</summary>
    private async Task LockProductsAsync(SalesOrder order)
    {
        var ids = order.Lines.Select(l => l.ProductId).ToList();
        await work.LockProductsAsync(ids);
        await db.Products.Where(p => ids.Contains(p.Id)).LoadAsync();
    }

    private static void Require(SalesOrder order, SalesOrderStatus needed, string action) => Require(order, [needed], action);

    private static void Require(SalesOrder order, SalesOrderStatus[] allowed, string action)
    {
        if (!allowed.Contains(order.Status))
            throw new BusinessRuleException($"{order.Number} is {order.Status.Label().ToLowerInvariant()}, so it cannot be {action}.");
    }
}
