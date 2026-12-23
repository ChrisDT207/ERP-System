using Erp.Web.Domain;
using Erp.Web.Models;
using Erp.Web.Services;
using Microsoft.EntityFrameworkCore;

namespace Erp.Tests;

[Collection(nameof(ErpApp))]
public class StockTests(ErpApp app)
{
    [Fact]
    public async Task A_delivery_in_two_parts_updates_stock_cost_and_order()
    {
        var shop = await app.OpenShopAsync(onHand: 100, cost: 10);
        var order = await shop.PlacedAsync(quantity: 100, cost: 20);

        await app.WithAsync<PurchasingService>(async p => await p.ReceiveAsync(await shop.DeliveryAsync(order.Id, 60)));
        Assert.Equal((160, 0), await shop.StockAsync());
        Assert.Equal(13.75m, (await shop.ProductAsync()).AverageCost); // (100 × 10 + 60 × 20) / 160
        Assert.Equal(PurchaseOrderStatus.PartlyReceived, await StatusAsync(order.Id));

        await app.WithAsync<PurchasingService>(async p => await p.ReceiveAsync(await shop.DeliveryAsync(order.Id, 40)));
        Assert.Equal((200, 0), await shop.StockAsync());
        Assert.Equal(15m, (await shop.ProductAsync()).AverageCost);
        Assert.Equal(PurchaseOrderStatus.Received, await StatusAsync(order.Id));
    }

    [Fact]
    public async Task The_same_delivery_form_cannot_be_booked_twice()
    {
        var shop = await app.OpenShopAsync(onHand: 0);
        var order = await shop.PlacedAsync(100, 20);
        var form = await shop.DeliveryAsync(order.Id, 30);
        await app.WithAsync<PurchasingService>(p => p.ReceiveAsync(form));
        await Assert.ThrowsAsync<BusinessRuleException>(() => app.WithAsync<PurchasingService>(p => p.ReceiveAsync(form)));
        // Still true after a second partial delivery, which leaves the order's own status as it was.
        var second = await shop.DeliveryAsync(order.Id, 30);
        await app.WithAsync<PurchasingService>(p => p.ReceiveAsync(second));
        await Assert.ThrowsAsync<BusinessRuleException>(() => app.WithAsync<PurchasingService>(p => p.ReceiveAsync(second)));
        Assert.Equal((60, 0), await shop.StockAsync());
    }

    [Fact]
    public async Task More_than_was_ordered_cannot_be_received()
    {
        var shop = await app.OpenShopAsync(onHand: 0);
        var order = await shop.PlacedAsync(10, 20);
        await Assert.ThrowsAsync<BusinessRuleException>(() => app.WithAsync<PurchasingService>(async p => await p.ReceiveAsync(await shop.DeliveryAsync(order.Id, 11))));
        Assert.Equal((0, 0), await shop.StockAsync());
    }

    private Task<PurchaseOrderStatus> StatusAsync(int id) =>
        app.WithDbAsync(db => db.PurchaseOrders.Where(o => o.Id == id).Select(o => o.Status).SingleAsync());

    [Theory]
    [InlineData(AdjustmentMode.Count, 80, 80)]
    [InlineData(AdjustmentMode.Add, 5, 105)]
    [InlineData(AdjustmentMode.Remove, 5, 95)]
    public async Task Adjustments_are_recorded_with_their_reason(AdjustmentMode mode, int quantity, int expected)
    {
        var shop = await app.OpenShopAsync();
        await AdjustAsync(shop, mode, quantity);
        Assert.Equal((expected, 0), await shop.StockAsync());
        var movement = (await shop.MovementsAsync())[^1];
        Assert.Equal((expected - 100, "Stock count"), (movement.Quantity, movement.Note));
    }

    [Fact]
    public async Task Reserved_stock_cannot_be_adjusted_or_transferred_away()
    {
        var shop = await app.OpenShopAsync();
        await shop.ConfirmedAsync(90);
        await Assert.ThrowsAsync<BusinessRuleException>(() => AdjustAsync(shop, AdjustmentMode.Count, 89));
        await Assert.ThrowsAsync<BusinessRuleException>(() => TransferAsync(shop, 11));
        await TransferAsync(shop, 10);
        Assert.Equal((90, 90), await shop.StockAsync());
        Assert.Equal((10, 0), await shop.StockAsync(shop.OtherWarehouseId));
    }

    private Task AdjustAsync(Shop shop, AdjustmentMode mode, int quantity) => app.WithAsync<StockService>(s => s.AdjustAsync(new StockAdjustmentInput
    {
        ProductId = shop.ProductId, WarehouseId = shop.WarehouseId, Mode = mode, Quantity = quantity, Reason = "Stock count",
    }));

    private Task TransferAsync(Shop shop, int quantity) => app.WithAsync<StockService>(s => s.TransferAsync(new StockTransferInput
    {
        ProductId = shop.ProductId, FromWarehouseId = shop.WarehouseId, ToWarehouseId = shop.OtherWarehouseId, Quantity = quantity,
    }));

    [Fact]
    public async Task Low_stock_becomes_one_draft_purchase_order_and_not_two()
    {
        var shop = await app.OpenShopAsync(onHand: 25, reorderLevel: 20);
        Assert.Empty(await RowsAsync(shop));
        await shop.ConfirmedAsync(5); // Reserved stock is no longer available, so 20 are left.
        Assert.Equal(50, Assert.Single(await RowsAsync(shop)).Suggested);

        var orders = await CreateDraftsAsync(shop);
        Assert.Equal(shop.SupplierId, Assert.Single(orders).SupplierId);
        Assert.Equal(0, Assert.Single(await RowsAsync(shop)).Suggested);
        await Assert.ThrowsAsync<BusinessRuleException>(() => CreateDraftsAsync(shop));
    }

    private Task<List<ReorderRow>> RowsAsync(Shop shop) => app.WithAsync<ReorderService, List<ReorderRow>>(r => r.RowsAsync([shop.ProductId]));

    private Task<List<PurchaseOrder>> CreateDraftsAsync(Shop shop) =>
        app.WithAsync<ReorderService, List<PurchaseOrder>>(r => r.CreateDraftsAsync([shop.ProductId], shop.WarehouseId));
}
