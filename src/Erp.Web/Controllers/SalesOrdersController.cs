using Erp.Web.Data;
using Erp.Web.Domain;
using Erp.Web.Models;
using Erp.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Erp.Web.Controllers;

public class SalesOrdersController(ErpDbContext db, SalesService sales) : ErpController(db)
{
    public async Task<IActionResult> Index(string? q, SalesOrderStatus? status, int page = 1)
    {
        var orders = Db.SalesOrders.AsNoTracking().Include(o => o.Customer).Include(o => o.Warehouse).Search(q?.Trim());
        if (status is not null) orders = orders.Where(o => o.Status == status);
        return View(await orders.OrderByDescending(o => o.Id).ToPagedListAsync(page));
    }

    public async Task<IActionResult> Details(int id)
    {
        var order = await Db.SalesOrders.AsNoTracking().Include(o => o.Customer).Include(o => o.Warehouse).Include(o => o.Invoice)
            .Include(o => o.Lines).ThenInclude(l => l.Product).FirstOrDefaultAsync(o => o.Id == id);
        if (order is null) return NotFound();
        var ids = order.Lines.Select(l => l.ProductId).ToList();
        var available = await Db.StockLevels.Where(l => l.WarehouseId == order.WarehouseId && ids.Contains(l.ProductId))
            .ToDictionaryAsync(l => l.ProductId, l => l.OnHand - l.Reserved);
        return View(new SalesOrderDetails(order, available, await HistoryAsync(order)));
    }

    [Authorize(Roles = Roles.CanSell)]
    public Task<IActionResult> Create(int customer) => FormAsync(new SalesOrderInput { CustomerId = customer, Lines = [new()] });

    [Authorize(Roles = Roles.CanSell)]
    public async Task<IActionResult> Edit(int id)
    {
        var order = await Db.SalesOrders.AsNoTracking().Include(o => o.Lines).FirstOrDefaultAsync(o => o.Id == id);
        if (order is null) return NotFound();
        if (order.Status != SalesOrderStatus.Draft) return RedirectToAction(nameof(Details), new { id });
        return await FormAsync(new SalesOrderInput
        {
            Id = order.Id, RowVersion = order.RowVersion, CustomerId = order.CustomerId, WarehouseId = order.WarehouseId,
            RequiredDate = order.RequiredDate, CustomerReference = order.CustomerReference, Notes = order.Notes,
            Lines = order.Lines.OrderBy(l => l.Id).Select(l => new OrderLineInput
            {
                ProductId = l.ProductId, Quantity = l.Quantity, Price = l.UnitPrice, DiscountPercent = l.DiscountPercent,
            }).ToList(),
        });
    }

    /// <summary>Saves a new order (id 0) or changes to a draft, and confirms it at once if asked to.</summary>
    [HttpPost, Authorize(Roles = Roles.CanSell)]
    public async Task<IActionResult> Save(SalesOrderInput input, bool confirm)
    {
        SalesOrder? order = null;
        if (!await TrySaveAsync(async () => order = await sales.SaveDraftAsync(input))) return await FormAsync(input);
        var details = Url.Action(nameof(Details), new { order!.Id })!;
        if (confirm) return await RunAsync(() => sales.ConfirmAsync(order.Id), $"{order.Number} is confirmed and its stock is reserved.", details);
        Flash($"{order.Number} was saved as a draft.");
        return Redirect(details);
    }

    [HttpPost, Authorize(Roles = Roles.CanSell)]
    public Task<IActionResult> Confirm(int id) => ActAsync(id, sales.ConfirmAsync, "The order is confirmed and its stock is reserved.");

    [HttpPost, Authorize(Roles = Roles.CanSell)]
    public Task<IActionResult> ReturnToDraft(int id) => ActAsync(id, sales.ReturnToDraftAsync, "The order is a draft again and its stock is available.");

    [HttpPost, Authorize(Roles = Roles.CanSell)]
    public Task<IActionResult> Cancel(int id) => ActAsync(id, sales.CancelAsync, "The order was cancelled.");

    [HttpPost, Authorize(Roles = Roles.CanHandleStock)]
    public Task<IActionResult> Fulfil(int id)
    {
        return ActAsync(id, sales.FulfilAsync, "The order is fulfilled: stock was taken out and the invoice was created.");
    }

    [HttpPost, Authorize(Roles = Roles.ManagerOrAdmin)]
    public Task<IActionResult> Reverse(int id) => ActAsync(id, sales.ReverseAsync, "The goods are back in stock and the invoice is void.");

    private Task<IActionResult> ActAsync(int id, Func<int, Task> action, string success) =>
        RunAsync(() => action(id), success, Url.Action(nameof(Details), new { id })!);

    private async Task<IActionResult> FormAsync(SalesOrderInput input)
    {
        ViewData["Customers"] = await Db.Customers.Where(c => c.IsActive || c.Id == input.CustomerId).OrderBy(c => c.Name)
            .Select(c => new Option(c.Id.ToString(), c.Name)).ToListAsync();
        await LoadWarehousesAsync();
        await LoadProductChoicesAsync(input.Lines, isPurchase: false);
        if (input.Lines.Count == 0) input.Lines.Add(new OrderLineInput());
        return View("Form", input);
    }
}
