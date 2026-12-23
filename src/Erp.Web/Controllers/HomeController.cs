using Erp.Web.Data;
using Erp.Web.Domain;
using Erp.Web.Models;
using Erp.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Erp.Web.Controllers;

public class HomeController(ErpDbContext db, ReportService reports, ReorderService reorder, ICurrentUser user, Display display) : Controller
{
    public async Task<IActionResult> Index()
    {
        var toShip = db.SalesOrders.AsNoTracking().Where(o => o.Status == SalesOrderStatus.Confirmed);
        var toReceive = db.PurchaseOrders.AsNoTracking()
            .Where(o => o.Status == PurchaseOrderStatus.Ordered || o.Status == PurchaseOrderStatus.PartlyReceived);
        var lowStock = await reorder.RowsAsync();

        return View(new Dashboard(
            await toShip.Include(o => o.Customer).Include(o => o.Warehouse)
                .OrderBy(o => o.RequiredDate ?? DateOnly.MaxValue).ThenBy(o => o.Id).Take(6).ToListAsync(),
            await toShip.CountAsync(),
            await toReceive.Include(o => o.Supplier).OrderBy(o => o.ExpectedDate).Take(6).ToListAsync(),
            await toReceive.CountAsync(),
            lowStock.OrderBy(r => r.Incoming > 0).ThenBy(r => (double)r.Available / r.Product.ReorderLevel).Take(6).ToList(),
            lowStock.Count,
            await db.StockMovements.AsNoTracking().Include(m => m.Product).Include(m => m.Warehouse)
                .OrderByDescending(m => m.Id).Take(8).ToListAsync(),
            user.IsManager ? await FiguresAsync() : null));
    }

    private async Task<ManagerFigures> FiguresAsync()
    {
        var today = display.Today;
        var firstOfMonth = new DateOnly(today.Year, today.Month, 1);
        var months = await reports.ByMonthAsync(firstOfMonth.AddMonths(-11), today);
        // The same number of days of last month, so an unfinished month is compared fairly.
        var lastMonth = await reports.ByMonthAsync(firstOfMonth.AddMonths(-1), today.AddMonths(-1));
        return new ManagerFigures(months[^1], lastMonth.Sum(m => m.Revenue), await reports.ReceivablesAsync(today),
            (await reports.StockValueAsync()).Sum(s => s.Value), months);
    }

    public async Task<IActionResult> Search(string? q)
    {
        q = q?.Trim() ?? "";
        if (q.Length < 2) return View(new SearchResults(q, [], [], [], [], [], []));
        const int limit = 20;
        var seesPurchasing = user.CanHandleStock;
        var seesSales = user.CanSell;
        return View(new SearchResults(q,
            await db.Products.Search(q).OrderBy(p => p.Name).Take(limit).ToListAsync(),
            seesSales ? await db.Customers.Search(q).OrderBy(c => c.Name).Take(limit).ToListAsync() : [],
            seesPurchasing ? await db.Suppliers.Search(q).OrderBy(s => s.Name).Take(limit).ToListAsync() : [],
            await db.SalesOrders.Search(q).Include(o => o.Customer).OrderByDescending(o => o.Id).Take(limit).ToListAsync(),
            seesPurchasing ? await db.PurchaseOrders.Search(q).Include(o => o.Supplier).OrderByDescending(o => o.Id).Take(limit).ToListAsync() : [],
            seesSales ? await db.Invoices.Search(q).OrderByDescending(i => i.Id).Take(limit).ToListAsync() : []));
    }

    [AllowAnonymous, IgnoreAntiforgeryToken]
    public IActionResult Error() =>
        View("Message", ("Something went wrong", "The error has been logged. Try again, and tell your administrator if it keeps happening."));

    [AllowAnonymous, IgnoreAntiforgeryToken, ActionName("Status")]
    public IActionResult StatusPage(int id) => View("Message", id switch
    {
        404 => ("Page not found", "It may no longer exist, or the link may be wrong."),
        400 => ("That request could not be processed", "The page may have been open too long. Go back, reload it and try again."),
        _ => ("Something went wrong", $"The server answered with status {id}."),
    });
}
