using Erp.Web.Data;
using Erp.Web.Domain;
using Erp.Web.Services;
using Microsoft.EntityFrameworkCore;

namespace Erp.Tests;

/// <summary>The heart of the system: orders, stock, history and invoices change together or not at all.</summary>
[Collection(nameof(ErpApp))]
public class FulfilmentTests(ErpApp app)
{
    [Fact]
    public async Task Fulfilling_updates_stock_history_order_and_invoice_together()
    {
        var shop = await app.OpenShopAsync(onHand: 100, cost: 10);
        var order = await shop.ConfirmedAsync(30);
        Assert.Equal((100, 30), await shop.StockAsync());

        var invoice = await app.WithAsync<SalesService, Invoice>(s => s.FulfilAsync(order.Id));

        Assert.Equal((70, 0), await shop.StockAsync());
        var movement = (await shop.MovementsAsync())[^1];
        Assert.Equal((MovementType.Sale, -30, 70, order.Id), (movement.Type, movement.Quantity, movement.BalanceAfter, movement.SalesOrderId));
        var saved = await shop.OrderAsync(order.Id);
        Assert.Equal(SalesOrderStatus.Fulfilled, saved.Status);
        Assert.Equal(10, saved.Lines[0].UnitCost);
        Assert.Equal((750m, 112.50m, 862.50m), (invoice.Subtotal, invoice.Tax, invoice.Total));
        Assert.Equal(invoice.IssueDate.AddDays(14), invoice.DueDate);
        Assert.Equal("1 Test Street", invoice.BillToAddress);
    }

    [Fact]
    public async Task A_failure_halfway_leaves_nothing_behind()
    {
        var shop = await app.OpenShopAsync();
        var order = await shop.ConfirmedAsync(30);
        var nextNumber = await NextInvoiceNumberAsync();
        // The invoice is written after the stock. A colliding invoice number makes exactly that last step fail.
        await app.WithDbAsync(db => db.Database.ExecuteSqlAsync($"UPDATE NumberSequences SET [Next] = 1 WHERE Prefix = 'INV'"));
        try
        {
            await Assert.ThrowsAsync<DbUpdateException>(() => app.WithAsync<SalesService, Invoice>(s => s.FulfilAsync(order.Id)));

            Assert.Equal((100, 30), await shop.StockAsync());
            Assert.Single(await shop.MovementsAsync());
            var saved = await shop.OrderAsync(order.Id);
            Assert.Equal(SalesOrderStatus.Confirmed, saved.Status);
            Assert.Null(saved.Invoice);
            Assert.Equal(1, await NextInvoiceNumberAsync());
        }
        finally
        {
            await app.WithDbAsync(db => db.Database.ExecuteSqlAsync($"UPDATE NumberSequences SET [Next] = {nextNumber} WHERE Prefix = 'INV'"));
        }
    }

    private Task<int> NextInvoiceNumberAsync() =>
        app.WithDbAsync(db => db.NumberSequences.Where(n => n.Prefix == "INV").Select(n => n.Next).SingleAsync());

    [Fact]
    public async Task Clicking_fulfil_many_times_at_once_ships_once()
    {
        var shop = await app.OpenShopAsync();
        var order = await shop.ConfirmedAsync(30);

        var refused = await CountRefusalsAsync(Enumerable.Range(0, 6).Select(_ => app.WithAsync<SalesService>(s => s.FulfilAsync(order.Id))));

        Assert.Equal(5, refused);
        Assert.Equal((70, 0), await shop.StockAsync());
        Assert.Equal(1, await app.WithDbAsync(db => db.Invoices.CountAsync(i => i.SalesOrderId == order.Id)));
    }

    [Fact]
    public async Task Simultaneous_orders_cannot_reserve_the_same_stock()
    {
        var shop = await app.OpenShopAsync(onHand: 100);
        var orders = new List<SalesOrder>();
        for (var i = 0; i < 6; i++) orders.Add(await shop.DraftAsync(30));

        var refused = await CountRefusalsAsync(orders.Select(o => app.WithAsync<SalesService>(s => s.ConfirmAsync(o.Id))));

        Assert.Equal(3, refused); // Three times 30 fit in 100.
        Assert.Equal((100, 90), await shop.StockAsync());
    }

    private static async Task<int> CountRefusalsAsync(IEnumerable<Task> tasks)
    {
        var results = await Task.WhenAll(tasks.Select(async task =>
        {
            try
            {
                await task;
                return 0;
            }
            catch (BusinessRuleException)
            {
                return 1;
            }
        }));
        return results.Sum();
    }

    [Fact]
    public async Task An_order_for_more_than_is_available_is_refused_and_reserves_nothing()
    {
        var shop = await app.OpenShopAsync(onHand: 10);
        var order = await shop.DraftAsync(11);
        var error = await Assert.ThrowsAsync<BusinessRuleException>(() => app.WithAsync<SalesService>(s => s.ConfirmAsync(order.Id)));
        Assert.Contains("11 needed, 10 available", error.Message);
        Assert.Equal((10, 0), await shop.StockAsync());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Cancelling_or_reopening_releases_the_reservation(bool cancel)
    {
        var shop = await app.OpenShopAsync();
        var order = await shop.ConfirmedAsync(30);
        await app.WithAsync<SalesService>(s => cancel ? s.CancelAsync(order.Id) : s.ReturnToDraftAsync(order.Id));
        Assert.Equal((100, 0), await shop.StockAsync());
        Assert.Equal(cancel ? SalesOrderStatus.Cancelled : SalesOrderStatus.Draft, (await shop.OrderAsync(order.Id)).Status);
    }

    [Fact]
    public async Task A_draft_cannot_skip_confirmation()
    {
        var shop = await app.OpenShopAsync();
        var order = await shop.DraftAsync(1);
        await Assert.ThrowsAsync<BusinessRuleException>(() => app.WithAsync<SalesService>(s => s.FulfilAsync(order.Id)));
    }

    [Fact]
    public async Task Reversing_returns_the_stock_and_voids_the_invoice()
    {
        var shop = await app.OpenShopAsync();
        var order = await shop.ConfirmedAsync(30);
        await app.WithAsync<SalesService>(s => s.FulfilAsync(order.Id));
        await app.WithAsync<SalesService>(s => s.ReverseAsync(order.Id));

        Assert.Equal((100, 0), await shop.StockAsync());
        Assert.Equal(10, (await shop.ProductAsync()).AverageCost);
        var saved = await shop.OrderAsync(order.Id);
        Assert.True(saved.Invoice!.IsVoid);
        Assert.Equal(SalesOrderStatus.Cancelled, saved.Status);
        Assert.Equal(MovementType.SaleReversed, (await shop.MovementsAsync())[^1].Type);
    }

    [Fact]
    public async Task Each_line_is_rounded_and_the_totals_add_up()
    {
        var shop = await app.OpenShopAsync();
        var order = await shop.DraftAsync(quantity: 3, price: 9.99m, discount: 12.5m);
        // 29.97 less 12.5% is 26.22375; 15% of 26.22 is 3.933.
        Assert.Equal((26.22m, 3.93m, 30.15m), (order.Subtotal, order.Tax, order.Total));
    }

    [Fact]
    public async Task Stock_history_cannot_be_rewritten()
    {
        var shop = await app.OpenShopAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => app.WithDbAsync(async db =>
        {
            (await db.StockMovements.FirstAsync(m => m.ProductId == shop.ProductId)).Quantity = 5;
            return await db.SaveChangesAsync();
        }));
    }

    [Fact]
    public async Task Everywhere_the_movements_add_up_to_the_stock()
    {
        // Covers the half year of demo business, and whatever the other tests have done.
        var wrong = await app.WithDbAsync(db => db.StockLevels
            .Where(l => l.OnHand != db.StockMovements.Where(m => m.ProductId == l.ProductId && m.WarehouseId == l.WarehouseId).Sum(m => m.Quantity))
            .CountAsync());
        Assert.Equal(0, wrong);
        var reservedWrong = await app.WithDbAsync(db => db.StockLevels
            .Where(l => l.Reserved != db.SalesOrderLines
                .Where(o => o.ProductId == l.ProductId && o.SalesOrder.WarehouseId == l.WarehouseId && o.SalesOrder.Status == SalesOrderStatus.Confirmed)
                .Sum(o => o.Quantity)).CountAsync());
        Assert.Equal(0, reservedWrong);
        var paidWrong = await app.WithDbAsync(db => db.Invoices.Where(i => i.AmountPaid != i.Payments.Sum(p => p.Amount)).CountAsync());
        Assert.Equal(0, paidWrong);
    }
}
