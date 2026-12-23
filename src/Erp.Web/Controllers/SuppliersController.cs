using Erp.Web.Data;
using Erp.Web.Domain;
using Erp.Web.Models;
using Erp.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Erp.Web.Controllers;

[Authorize(Roles = Roles.CanHandleStock)]
public class SuppliersController(ErpDbContext db) : ErpController(db)
{
    public async Task<IActionResult> Index(string? q, bool inactive = false, int page = 1) =>
        View(await Db.Suppliers.AsNoTracking().Search(q?.Trim()).Where(s => s.IsActive != inactive).OrderBy(s => s.Name).ToPagedListAsync(page));

    public async Task<IActionResult> Details(int id)
    {
        if (await Db.Suppliers.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id) is not { } supplier) return NotFound();
        return View(new SupplierDetails(supplier,
            await Db.PurchaseOrders.AsNoTracking().Where(o => o.SupplierId == id).OrderByDescending(o => o.Id).Take(10).ToListAsync(),
            await Db.Products.AsNoTracking().Where(p => p.PreferredSupplierId == id && p.IsActive).OrderBy(p => p.Name).ToListAsync()));
    }

    [Authorize(Roles = Roles.ManagerOrAdmin)]
    public IActionResult Create() => View("Form", new SupplierInput());

    [HttpPost, Authorize(Roles = Roles.ManagerOrAdmin)]
    public async Task<IActionResult> Create(SupplierInput input)
    {
        if (!ModelState.IsValid) return View("Form", input);
        var supplier = new Supplier();
        input.ApplyTo(supplier);
        Db.Suppliers.Add(supplier);
        await Db.SaveChangesAsync();
        Flash($"{supplier.Name} was added.");
        return RedirectToAction(nameof(Details), new { supplier.Id });
    }

    [Authorize(Roles = Roles.ManagerOrAdmin)]
    public async Task<IActionResult> Edit(int id) =>
        await Db.Suppliers.FindAsync(id) is { } supplier ? View("Form", SupplierInput.From(supplier)) : NotFound();

    [HttpPost, Authorize(Roles = Roles.ManagerOrAdmin)]
    public async Task<IActionResult> Edit(int id, SupplierInput input)
    {
        if (await Db.Suppliers.FindAsync(id) is not { } supplier) return NotFound();
        input.Id = id;
        if (!ModelState.IsValid) return View("Form", input);
        input.ApplyTo(supplier);
        if (!await TrySaveEditAsync(supplier, input)) return View("Form", input);
        Flash("Changes saved.");
        return RedirectToAction(nameof(Details), new { id });
    }
}
