using Erp.Web.Data;
using Erp.Web.Domain;
using Erp.Web.Models;
using Erp.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Erp.Web.Controllers;

/// <summary>Managers order; the warehouse sees the orders and books deliveries.</summary>
[Authorize(Roles = Roles.CanHandleStock)]
public class PurchaseOrdersController(ErpDbContext db, PurchasingService purchasing) : ErpController(db)
{
    public async Task<IActionResult> Index(string? q, PurchaseOrderStatus? status, int page = 1)
    {
        var orders = Db.PurchaseOrders.AsNoTracking().Include(o => o.Supplier).Include(o => o.Warehouse).Search(q?.Trim());
        if (status is not null) orders = orders.Where(o => o.Status == status);
        return View(await orders.OrderByDescending(o => o.Id).ToPagedListAsync(page));
    }

    public async Task<IActionResult> Details(int id)
    {
        var order = await Db.PurchaseOrders.AsNoTracking().Include(o => o.Supplier).Include(o => o.Warehouse)
            .Include(o => o.Lines).ThenInclude(l => l.Product).FirstOrDefaultAsync(o => o.Id == id);
        if (order is null) return NotFound();
        return View(new PurchaseOrderDetails(order,
            await Db.StockMovements.AsNoTracking().Include(m => m.Product).Where(m => m.PurchaseOrderId == id).OrderByDescending(m => m.Id).ToListAsync(),
            await HistoryAsync(order)));
    }

    [Authorize(Roles = Roles.ManagerOrAdmin)]
    public Task<IActionResult> Create(int supplier) => FormAsync(new PurchaseOrderInput { SupplierId = supplier, Lines = [new()] });

    [Authorize(Roles = Roles.ManagerOrAdmin)]
    public async Task<IActionResult> Edit(int id)
    {
        var order = await Db.PurchaseOrders.AsNoTracking().Include(o => o.Lines).FirstOrDefaultAsync(o => o.Id == id);
        if (order is null) return NotFound();
        if (order.Status != PurchaseOrderStatus.Draft) return RedirectToAction(nameof(Details), new { id });
        return await FormAsync(new PurchaseOrderInput
        {
            Id = order.Id, RowVersion = order.RowVersion, SupplierId = order.SupplierId, WarehouseId = order.WarehouseId,
            ExpectedDate = order.ExpectedDate, Notes = order.Notes,
            Lines = order.Lines.OrderBy(l => l.Id).Select(l => new OrderLineInput { ProductId = l.ProductId, Quantity = l.Quantity, Price = OrderMath.Round(l.UnitCost) }).ToList(),
        });
    }

    [HttpPost, Authorize(Roles = Roles.ManagerOrAdmin)]
    public async Task<IActionResult> Save(PurchaseOrderInput input)
    {
        PurchaseOrder? order = null;
        if (!await TrySaveAsync(async () => order = await purchasing.SaveDraftAsync(input))) return await FormAsync(input);
        Flash($"{order!.Number} was saved as a draft.");
        return RedirectToAction(nameof(Details), new { order.Id });
    }

    [HttpPost, Authorize(Roles = Roles.ManagerOrAdmin)]
    public Task<IActionResult> Place(int id) =>
        RunAsync(() => purchasing.PlaceAsync(id), "The order is marked as placed. Book the goods here when they arrive.", DetailsUrl(id));

    [HttpPost]
    public Task<IActionResult> Receive(ReceiveInput input) =>
        RunAsync(() => purchasing.ReceiveAsync(input), "The delivery was booked into stock.", DetailsUrl(input.Id));

    [HttpPost, Authorize(Roles = Roles.ManagerOrAdmin)]
    public Task<IActionResult> Cancel(int id) => RunAsync(() => purchasing.CancelAsync(id), "Nothing more is expected on this order.", DetailsUrl(id));

    private string DetailsUrl(int id) => Url.Action(nameof(Details), new { id })!;

    private async Task<IActionResult> FormAsync(PurchaseOrderInput input)
    {
        await LoadSuppliersAsync(input.SupplierId);
        await LoadWarehousesAsync();
        await LoadProductChoicesAsync(input.Lines, isPurchase: true);
        if (input.Lines.Count == 0) input.Lines.Add(new OrderLineInput());
        return View("Form", input);
    }
}
