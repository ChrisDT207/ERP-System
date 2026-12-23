using Erp.Web.Data;
using Erp.Web.Domain;
using Erp.Web.Models;
using Erp.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Erp.Web.Controllers;

public class ProductsController(ErpDbContext db, UnitOfWork work, StockService stock, IOptions<ErpOptions> options) : ErpController(db)
{
    public async Task<IActionResult> Index(string? q, string? category, string? show, string? sort, int page = 1)
    {
        var products = Db.Products.AsNoTracking().Search(q?.Trim());
        if (!string.IsNullOrEmpty(category)) products = products.Where(p => p.Category == category);
        products = show switch
        {
            "inactive" => products.Where(p => !p.IsActive),
            "out" => products.Where(p => p.IsActive && p.StockLevels.Sum(l => l.OnHand - l.Reserved) <= 0),
            _ => products.Where(p => p.IsActive),
        };
        products = sort switch
        {
            "-name" => products.OrderByDescending(p => p.Name),
            "sku" => products.OrderBy(p => p.Sku),
            "-sku" => products.OrderByDescending(p => p.Sku),
            "price" => products.OrderBy(p => p.SalePrice).ThenBy(p => p.Name),
            "-price" => products.OrderByDescending(p => p.SalePrice).ThenBy(p => p.Name),
            "available" => products.OrderBy(p => p.StockLevels.Sum(l => l.OnHand - l.Reserved)).ThenBy(p => p.Name),
            "-available" => products.OrderByDescending(p => p.StockLevels.Sum(l => l.OnHand - l.Reserved)).ThenBy(p => p.Name),
            _ => products.OrderBy(p => p.Name),
        };
        await LoadCategoriesAsync();
        return View(await products
            .Select(p => new ProductRow(p, p.StockLevels.Sum(l => l.OnHand), p.StockLevels.Sum(l => l.Reserved))).ToPagedListAsync(page));
    }

    public async Task<IActionResult> Details(int id)
    {
        var product = await Db.Products.AsNoTracking().Include(p => p.PreferredSupplier).FirstOrDefaultAsync(p => p.Id == id);
        if (product is null) return NotFound();
        return View(new ProductDetails(product,
            await Db.StockLevels.AsNoTracking().Include(l => l.Warehouse).Where(l => l.ProductId == id).OrderBy(l => l.Warehouse.Name).ToListAsync(),
            await Db.PurchaseOrderLines.Where(l => l.ProductId == id
                    && (l.PurchaseOrder.Status == PurchaseOrderStatus.Ordered || l.PurchaseOrder.Status == PurchaseOrderStatus.PartlyReceived))
                .SumAsync(l => l.Quantity - l.ReceivedQuantity),
            await Db.StockMovements.AsNoTracking().Include(m => m.Product).Include(m => m.Warehouse).Include(m => m.SalesOrder).Include(m => m.PurchaseOrder)
                .Where(m => m.ProductId == id).OrderByDescending(m => m.Id).Take(15).ToListAsync()));
    }

    [Authorize(Roles = Roles.ManagerOrAdmin)]
    public Task<IActionResult> Create() => FormAsync(new ProductInput { TaxRate = options.Value.DefaultTaxRate });

    [HttpPost, Authorize(Roles = Roles.ManagerOrAdmin)]
    public async Task<IActionResult> Create(ProductInput input)
    {
        input.Id = 0;
        await ValidateAsync(input);
        if (input.OpeningQuantity > 0 && input.OpeningWarehouseId is null)
            ModelState.AddModelError(nameof(input.OpeningWarehouseId), "Choose where the opening stock is.");

        var product = new Product();
        var saved = await TrySaveAsync(() => work.RunAsync(async () =>
        {
            Apply(input, product);
            // Known before the first delivery, so purchase orders can suggest it.
            product.AverageCost = input.OpeningCost;
            Db.Products.Add(product);
            await Db.SaveChangesAsync();
            if (input.OpeningQuantity > 0)
            {
                var warehouse = await stock.RequireWarehouseAsync(input.OpeningWarehouseId!.Value);
                stock.Move(await stock.LevelAsync(product.Id, warehouse.Id), input.OpeningQuantity, MovementType.Opening, input.OpeningCost);
                await Db.SaveChangesAsync();
            }
        }));
        if (!saved) return await FormAsync(input);
        Flash($"{product.Name} was added.");
        return RedirectToAction(nameof(Details), new { product.Id });
    }

    [Authorize(Roles = Roles.ManagerOrAdmin)]
    public async Task<IActionResult> Edit(int id)
    {
        if (await Db.Products.FindAsync(id) is not { } p) return NotFound();
        return await FormAsync(new ProductInput
        {
            Id = p.Id, RowVersion = p.RowVersion, Sku = p.Sku, Name = p.Name, Category = p.Category, Unit = p.Unit, Description = p.Description,
            SalePrice = p.SalePrice, TaxRate = p.TaxRate, ReorderLevel = p.ReorderLevel, ReorderQuantity = p.ReorderQuantity,
            PreferredSupplierId = p.PreferredSupplierId, IsActive = p.IsActive,
        });
    }

    [HttpPost, Authorize(Roles = Roles.ManagerOrAdmin)]
    public async Task<IActionResult> Edit(int id, ProductInput input)
    {
        if (await Db.Products.FindAsync(id) is not { } product) return NotFound();
        input.Id = id;
        await ValidateAsync(input);
        Apply(input, product);
        if (!await TrySaveEditAsync(product, input)) return await FormAsync(input);
        Flash("Changes saved.");
        return RedirectToAction(nameof(Details), new { id });
    }

    private async Task ValidateAsync(ProductInput input)
    {
        var sku = input.Sku?.Trim();
        if (await Db.Products.AnyAsync(p => p.Sku == sku && p.Id != input.Id))
            ModelState.AddModelError(nameof(input.Sku), "Another product has this SKU.");
        if (input.PreferredSupplierId is { } supplier && !await Db.Suppliers.AnyAsync(s => s.Id == supplier))
            ModelState.AddModelError(nameof(input.PreferredSupplierId), "Choose a supplier from the list.");
    }

    private static void Apply(ProductInput input, Product product)
    {
        // The setters run even when validation failed, in which case nothing is saved.
        product.Sku = input.Sku?.Trim() ?? "";
        product.Name = input.Name?.Trim() ?? "";
        product.Category = input.Category?.Trim();
        product.Unit = input.Unit?.Trim() ?? "";
        product.Description = input.Description?.Trim();
        product.SalePrice = OrderMath.Round(input.SalePrice);
        product.TaxRate = OrderMath.Round(input.TaxRate);
        product.ReorderLevel = input.ReorderLevel;
        product.ReorderQuantity = input.ReorderQuantity;
        product.PreferredSupplierId = input.PreferredSupplierId;
        product.IsActive = input.IsActive;
    }

    private async Task<IActionResult> FormAsync(ProductInput input)
    {
        await LoadCategoriesAsync();
        await LoadSuppliersAsync(input.PreferredSupplierId);
        await LoadWarehousesAsync();
        return View("Form", input);
    }

    private async Task LoadCategoriesAsync() =>
        ViewData["Categories"] = await Db.Products.Where(p => p.Category != null).Select(p => p.Category!).Distinct().OrderBy(c => c).ToListAsync();
}
