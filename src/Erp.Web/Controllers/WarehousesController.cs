using Erp.Web.Data;
using Erp.Web.Domain;
using Erp.Web.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Erp.Web.Controllers;

public record WarehouseRow(Warehouse Warehouse, int Products, int Units);

[Authorize(Roles = Roles.ManagerOrAdmin)]
public class WarehousesController(ErpDbContext db) : ErpController(db)
{
    public async Task<IActionResult> Index() => View(await Db.Warehouses.AsNoTracking().OrderByDescending(w => w.IsActive).ThenBy(w => w.Name)
        .Select(w => new WarehouseRow(w,
            Db.StockLevels.Count(l => l.WarehouseId == w.Id && l.OnHand > 0),
            Db.StockLevels.Where(l => l.WarehouseId == w.Id).Sum(l => l.OnHand))).ToListAsync());

    public IActionResult Create() => View("Form", new WarehouseInput());

    [HttpPost]
    public async Task<IActionResult> Create(WarehouseInput input)
    {
        input.Id = 0;
        await ValidateAsync(input);
        if (!ModelState.IsValid) return View("Form", input);
        var warehouse = new Warehouse();
        Apply(input, warehouse);
        Db.Warehouses.Add(warehouse);
        if (!await TrySaveAsync(() => Db.SaveChangesAsync())) return View("Form", input);
        Flash($"{warehouse.Name} was added.");
        return RedirectToAction(nameof(Index));
    }

    public async Task<IActionResult> Edit(int id) =>
        await Db.Warehouses.FindAsync(id) is { } w
            ? View("Form", new WarehouseInput { Id = w.Id, RowVersion = w.RowVersion, Code = w.Code, Name = w.Name, Address = w.Address, IsActive = w.IsActive })
            : NotFound();

    [HttpPost]
    public async Task<IActionResult> Edit(int id, WarehouseInput input)
    {
        if (await Db.Warehouses.FindAsync(id) is not { } warehouse) return NotFound();
        input.Id = id;
        await ValidateAsync(input);
        if (!input.IsActive && await Db.StockLevels.AnyAsync(l => l.WarehouseId == id && l.OnHand > 0))
            ModelState.AddModelError(nameof(input.IsActive), "Transfer the remaining stock to another warehouse first.");
        if (!ModelState.IsValid) return View("Form", input);
        Apply(input, warehouse);
        if (!await TrySaveEditAsync(warehouse, input)) return View("Form", input);
        Flash("Changes saved.");
        return RedirectToAction(nameof(Index));
    }

    private async Task ValidateAsync(WarehouseInput input)
    {
        var code = input.Code?.Trim();
        if (await Db.Warehouses.AnyAsync(w => w.Code == code && w.Id != input.Id))
            ModelState.AddModelError(nameof(input.Code), "Another warehouse has this code.");
    }

    private static void Apply(WarehouseInput input, Warehouse warehouse) =>
        (warehouse.Code, warehouse.Name, warehouse.Address, warehouse.IsActive) =
        (input.Code.Trim().ToUpperInvariant(), input.Name.Trim(), input.Address?.Trim(), input.IsActive);
}
