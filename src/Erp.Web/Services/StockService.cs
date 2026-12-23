using Erp.Web.Data;
using Erp.Web.Domain;
using Erp.Web.Models;
using Microsoft.EntityFrameworkCore;

namespace Erp.Web.Services;

/// <summary>
/// The only place that changes stock. Every change of the quantity on hand goes through
/// <see cref="Move"/>, which also writes the movement, so the history always adds up to the stock.
/// </summary>
public class StockService(ErpDbContext db, UnitOfWork work, ICurrentUser user, TimeProvider clock)
{
    /// <summary>The stock of a product in a warehouse. Call only while the product is locked.</summary>
    public async Task<StockLevel> LevelAsync(int productId, int warehouseId)
    {
        var level = db.StockLevels.Local.FirstOrDefault(l => l.ProductId == productId && l.WarehouseId == warehouseId)
            ?? await db.StockLevels.FirstOrDefaultAsync(l => l.ProductId == productId && l.WarehouseId == warehouseId);
        if (level is null)
        {
            level = new StockLevel { ProductId = productId, WarehouseId = warehouseId };
            db.StockLevels.Add(level);
        }
        return level;
    }

    /// <summary>Changes the quantity on hand and records why. The caller saves.</summary>
    public StockMovement Move(StockLevel level, int quantity, MovementType type, decimal unitCost, string? note = null)
    {
        level.OnHand += quantity;
        var movement = new StockMovement
        {
            At = clock.GetUtcNow().UtcDateTime,
            ProductId = level.ProductId,
            WarehouseId = level.WarehouseId,
            Type = type,
            Quantity = quantity,
            BalanceAfter = level.OnHand,
            UnitCost = unitCost,
            Note = note,
            UserName = user.Name,
        };
        db.StockMovements.Add(movement);
        return movement;
    }

    /// <summary>Adds goods at a price and blends that price into the product's average cost.</summary>
    public async Task<StockMovement> ReceiveAsync(Product product, int warehouseId, int quantity, decimal unitCost, MovementType type, string? note = null)
    {
        var before = await db.StockLevels.Where(l => l.ProductId == product.Id).SumAsync(l => l.OnHand);
        product.AverageCost = Math.Round((before * product.AverageCost + quantity * unitCost) / (before + quantity), 4, MidpointRounding.AwayFromZero);
        return Move(await LevelAsync(product.Id, warehouseId), quantity, type, unitCost, note);
    }

    public Task AdjustAsync(StockAdjustmentInput input) => work.RunAsync(async () =>
    {
        await db.LockAsync<Product>(input.ProductId);
        var product = await db.Products.FindAsync(input.ProductId) ?? throw new BusinessRuleException("That product no longer exists.");
        await RequireWarehouseAsync(input.WarehouseId);
        var level = await LevelAsync(input.ProductId, input.WarehouseId);

        var target = input.Mode switch
        {
            AdjustmentMode.Add => level.OnHand + input.Quantity,
            AdjustmentMode.Remove => level.OnHand - input.Quantity,
            _ => input.Quantity,
        };
        if (target == level.OnHand) throw new BusinessRuleException($"There are already {level.OnHand:N0} on hand, so there is nothing to change.");
        if (target < 0) throw new BusinessRuleException($"Only {level.OnHand:N0} are on hand.");
        if (target > MaxQuantity) throw new BusinessRuleException($"A warehouse can hold at most {MaxQuantity:N0} of a product.");
        if (target < level.Reserved)
            throw new BusinessRuleException($"{level.Reserved:N0} are reserved for confirmed orders. Return an order to draft first.");

        Move(level, target - level.OnHand, MovementType.Adjustment, product.AverageCost, input.Reason.Trim());
        await db.SaveChangesAsync();
    });

    public Task TransferAsync(StockTransferInput input) => work.RunAsync(async () =>
    {
        if (input.FromWarehouseId == input.ToWarehouseId) throw new BusinessRuleException("Choose two different warehouses.");
        await db.LockAsync<Product>(input.ProductId);
        var product = await db.Products.FindAsync(input.ProductId) ?? throw new BusinessRuleException("That product no longer exists.");
        var from = await RequireWarehouseAsync(input.FromWarehouseId, mustBeActive: false);
        var to = await RequireWarehouseAsync(input.ToWarehouseId);

        var source = await LevelAsync(input.ProductId, from.Id);
        if (source.Available < input.Quantity) throw new BusinessRuleException($"Only {source.Available:N0} are available in {from.Name}.");
        var target = await LevelAsync(input.ProductId, to.Id);
        if (target.OnHand + input.Quantity > MaxQuantity) throw new BusinessRuleException($"A warehouse can hold at most {MaxQuantity:N0} of a product.");

        Move(source, -input.Quantity, MovementType.TransferOut, product.AverageCost, $"To {to.Name}");
        Move(target, input.Quantity, MovementType.TransferIn, product.AverageCost, $"From {from.Name}");
        await db.SaveChangesAsync();
    });

    /// <summary>Far above anything realistic; keeps typing errors and overflows out.</summary>
    public const int MaxQuantity = 100_000_000;

    public async Task<Warehouse> RequireWarehouseAsync(int id, bool mustBeActive = true)
    {
        var warehouse = await db.Warehouses.FindAsync(id) ?? throw new BusinessRuleException("Choose a warehouse.");
        if (mustBeActive && !warehouse.IsActive) throw new BusinessRuleException($"{warehouse.Name} is no longer in use.");
        return warehouse;
    }
}
