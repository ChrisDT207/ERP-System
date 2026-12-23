using Erp.Web.Data;
using Erp.Web.Domain;
using Erp.Web.Models;
using Erp.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Erp.Web.Controllers;

public class StockController(ErpDbContext db, StockService stock, ReorderService reorder, Display display) : ErpController(db)
{
    public async Task<IActionResult> Movements(string? q, MovementType? type, int? warehouse, DateOnly? from, DateOnly? to, int page = 1)
    {
        await LoadWarehousesAsync(all: true);
        return View(await Filter(q, type, warehouse, from, to).ToPagedListAsync(page));
    }

    [HttpPost, Authorize(Roles = Roles.ManagerOrAdmin)]
    public async Task<IActionResult> ExportMovements(string? q, MovementType? type, int? warehouse, DateOnly? from, DateOnly? to)
    {
        var rows = await Filter(q, type, warehouse, from, to).ToListAsync();
        Db.AddAuditEvent("Exported", "Export", $"Stock movements ({rows.Count} rows)");
        await Db.SaveChangesAsync();
        return File(Csv.Write(
            ["Date", "SKU", "Product", "Warehouse", "Type", "Quantity", "Balance after", "Unit cost", "Order", "Note", "User"],
            rows.Select(m => new object?[]
            {
                display.ToLocal(m.At), m.Product.Sku, m.Product.Name, m.Warehouse.Name, m.Type.Label(), m.Quantity, m.BalanceAfter,
                m.UnitCost, m.SalesOrder?.Number ?? m.PurchaseOrder?.Number, m.Note, m.UserName,
            })), "text/csv", $"stock-movements-{display.Today:yyyy-MM-dd}.csv");
    }

    private IQueryable<StockMovement> Filter(string? q, MovementType? type, int? warehouse, DateOnly? from, DateOnly? to)
    {
        q = q?.Trim();
        var movements = Db.StockMovements.AsNoTracking()
            .Include(m => m.Product).Include(m => m.Warehouse).Include(m => m.SalesOrder).Include(m => m.PurchaseOrder).AsQueryable();
        if (!string.IsNullOrEmpty(q))
        {
            movements = movements.Where(m => m.Product.Sku.Contains(q) || m.Product.Name.Contains(q) || m.Note!.Contains(q)
                || m.SalesOrder!.Number.Contains(q) || m.PurchaseOrder!.Number.Contains(q));
        }
        if (type is not null) movements = movements.Where(m => m.Type == type);
        if (warehouse is not null) movements = movements.Where(m => m.WarehouseId == warehouse);
        if (from is { } start)
        {
            var utc = display.StartOfDayUtc(start);
            movements = movements.Where(m => m.At >= utc);
        }
        if (to is { } end && end < DateOnly.MaxValue)
        {
            var utc = display.StartOfDayUtc(end.AddDays(1));
            movements = movements.Where(m => m.At < utc);
        }
        return movements.OrderByDescending(m => m.Id);
    }

    [Authorize(Roles = Roles.CanHandleStock)]
    public Task<IActionResult> Adjust(int product, int warehouse) =>
        AdjustFormAsync(new StockAdjustmentInput { ProductId = product, WarehouseId = warehouse });

    [HttpPost, Authorize(Roles = Roles.CanHandleStock)]
    public async Task<IActionResult> Adjust(StockAdjustmentInput input)
    {
        if (!await TrySaveAsync(() => stock.AdjustAsync(input))) return await AdjustFormAsync(input);
        Flash("The stock was adjusted.");
        return RedirectToAction("Details", "Products", new { id = input.ProductId });
    }

    private async Task<IActionResult> AdjustFormAsync(StockAdjustmentInput input)
    {
        await LoadProductsAsync();
        await LoadWarehousesAsync();
        return View("Adjust", input);
    }

    [Authorize(Roles = Roles.CanHandleStock)]
    public Task<IActionResult> Transfer(int product, int from) =>
        TransferFormAsync(new StockTransferInput { ProductId = product, FromWarehouseId = from });

    [HttpPost, Authorize(Roles = Roles.CanHandleStock)]
    public async Task<IActionResult> Transfer(StockTransferInput input)
    {
        if (!await TrySaveAsync(() => stock.TransferAsync(input))) return await TransferFormAsync(input);
        Flash("The stock was transferred.");
        return RedirectToAction("Details", "Products", new { id = input.ProductId });
    }

    private async Task<IActionResult> TransferFormAsync(StockTransferInput input)
    {
        await LoadProductsAsync();
        await LoadWarehousesAsync(all: true);
        return View("Transfer", input);
    }

    [Authorize(Roles = Roles.CanHandleStock)]
    public async Task<IActionResult> Reorder()
    {
        await LoadWarehousesAsync();
        ViewData["UsualWarehouse"] = await Db.PurchaseOrders.OrderByDescending(o => o.Id).Select(o => (int?)o.WarehouseId).FirstOrDefaultAsync();
        return View(await reorder.RowsAsync());
    }

    [HttpPost, Authorize(Roles = Roles.ManagerOrAdmin)]
    public async Task<IActionResult> Reorder(int[] products, int warehouse)
    {
        var orders = new List<PurchaseOrder>();
        await RunAsync(async () => orders = await reorder.CreateDraftsAsync(products, warehouse), "", "/");
        if (orders.Count == 0) return RedirectToAction(nameof(Reorder));
        Flash($"Created {string.Join(", ", orders.Select(o => o.Number))}. Check the drafts, then place them.");
        return RedirectToAction("Index", "PurchaseOrders", new { status = PurchaseOrderStatus.Draft });
    }
}
