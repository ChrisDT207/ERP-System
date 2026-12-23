using Erp.Web.Data;
using Erp.Web.Domain;
using Erp.Web.Models;
using Erp.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Erp.Web.Controllers;

[Authorize(Roles = Roles.CanSell)]
public class InvoicesController(ErpDbContext db, InvoiceService invoices, Display display) : ErpController(db)
{
    public async Task<IActionResult> Index(string? q, string? show, int page = 1)
    {
        var query = Db.Invoices.AsNoTracking().Include(i => i.SalesOrder).Search(q?.Trim());
        var today = display.Today;
        query = show switch
        {
            "open" => query.Where(i => !i.IsVoid && i.AmountPaid < i.Total),
            "overdue" => query.Where(i => !i.IsVoid && i.AmountPaid < i.Total && i.DueDate < today),
            "paid" => query.Where(i => !i.IsVoid && i.AmountPaid >= i.Total),
            "void" => query.Where(i => i.IsVoid),
            _ => query,
        };
        return View(await query.OrderByDescending(i => i.Id).ToPagedListAsync(page));
    }

    public async Task<IActionResult> Details(int id)
    {
        var invoice = await Db.Invoices.AsNoTracking().Include(i => i.Payments).Include(i => i.SalesOrder).ThenInclude(o => o.Lines).ThenInclude(l => l.Product)
            .FirstOrDefaultAsync(i => i.Id == id);
        return invoice is null ? NotFound() : View(invoice);
    }

    [HttpPost, Authorize(Roles = Roles.ManagerOrAdmin)]
    public Task<IActionResult> Pay(PaymentInput input) =>
        RunAsync(() => invoices.AddPaymentAsync(input), "The payment was recorded.", Url.Action(nameof(Details), new { id = input.InvoiceId })!);

    [HttpPost, Authorize(Roles = Roles.ManagerOrAdmin)]
    public Task<IActionResult> RemovePayment(int id, int invoiceId) =>
        RunAsync(() => invoices.RemovePaymentAsync(id), "The payment was removed.", Url.Action(nameof(Details), new { id = invoiceId })!);
}

[Authorize(Roles = Roles.ManagerOrAdmin)]
public class ExpensesController(ErpDbContext db, Display display) : ErpController(db)
{
    public async Task<IActionResult> Index(string? q, ExpenseCategory? category, DateOnly? from, DateOnly? to, int page = 1)
    {
        q = q?.Trim();
        var expenses = Db.Expenses.AsNoTracking();
        if (!string.IsNullOrEmpty(q)) expenses = expenses.Where(e => e.Description.Contains(q) || e.Reference!.Contains(q));
        if (category is not null) expenses = expenses.Where(e => e.Category == category);
        if (from is not null) expenses = expenses.Where(e => e.Date >= from);
        if (to is not null) expenses = expenses.Where(e => e.Date <= to);
        ViewData["Sum"] = await expenses.SumAsync(e => e.Amount);
        return View(await expenses.OrderByDescending(e => e.Date).ThenByDescending(e => e.Id).ToPagedListAsync(page));
    }

    public IActionResult Create() => View("Form", new ExpenseInput { Date = display.Today });

    [HttpPost]
    public async Task<IActionResult> Create(ExpenseInput input)
    {
        if (!ModelState.IsValid) return View("Form", input);
        var expense = new Expense();
        Apply(input, expense);
        Db.Expenses.Add(expense);
        await Db.SaveChangesAsync();
        Flash("The expense was added.");
        return RedirectToAction(nameof(Index));
    }

    public async Task<IActionResult> Edit(int id) =>
        await Db.Expenses.FindAsync(id) is { } e
            ? View("Form", new ExpenseInput
            {
                Id = e.Id, RowVersion = e.RowVersion, Date = e.Date, Category = e.Category, Description = e.Description,
                Amount = e.Amount, Method = e.Method, Reference = e.Reference,
            })
            : NotFound();

    [HttpPost]
    public async Task<IActionResult> Edit(int id, ExpenseInput input)
    {
        if (await Db.Expenses.FindAsync(id) is not { } expense) return NotFound();
        input.Id = id;
        if (!ModelState.IsValid) return View("Form", input);
        Apply(input, expense);
        if (!await TrySaveEditAsync(expense, input)) return View("Form", input);
        Flash("Changes saved.");
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    public async Task<IActionResult> Delete(int id)
    {
        if (await Db.Expenses.FindAsync(id) is not { } expense) return NotFound();
        Db.Expenses.Remove(expense);
        return await RunAsync(() => Db.SaveChangesAsync(), "The expense was deleted. The audit log keeps its details.", Url.Action(nameof(Index))!);
    }

    private static void Apply(ExpenseInput input, Expense expense) =>
        (expense.Date, expense.Category, expense.Description, expense.Amount, expense.Method, expense.Reference) =
        (input.Date, input.Category, input.Description.Trim(), OrderMath.Round(input.Amount), input.Method, input.Reference?.Trim());
}

[Authorize(Roles = Roles.ManagerOrAdmin)]
public class ReportsController(ErpDbContext db, ReportService reports, Display display) : ErpController(db)
{
    public async Task<IActionResult> Index(DateOnly? from, DateOnly? to)
    {
        var (start, end) = Period(from, to);
        return View(new ReportPage(start, end,
            await reports.ByMonthAsync(start, end), await reports.ExpensesByCategoryAsync(start, end),
            await reports.TopProductsAsync(start, end, 10), await reports.TopCustomersAsync(start, end, 10),
            await reports.StockValueAsync(), await reports.ReceivablesAsync(display.Today)));
    }

    /// <summary>The last six months unless chosen otherwise; at most ten years, in the right order.</summary>
    private (DateOnly From, DateOnly To) Period(DateOnly? from, DateOnly? to)
    {
        var today = display.Today;
        var end = to is { Year: > 2000 and < 2200 } t ? t : today;
        var start = from is { Year: > 2000 and < 2200 } f ? f : new DateOnly(end.Year, end.Month, 1).AddMonths(-5);
        if (start > end) (start, end) = (end, start);
        return (start < end.AddYears(-10) ? end.AddYears(-10) : start, end);
    }

    [HttpPost]
    public async Task<IActionResult> Export(string what, DateOnly? from, DateOnly? to)
    {
        var (start, end) = Period(from, to);
        byte[]? file = what switch
        {
            "stock" => Csv.Write(["SKU", "Product", "Category", "Warehouse", "On hand", "Reserved", "Available", "Average cost", "Value"],
                (await Db.StockLevels.AsNoTracking().Include(l => l.Product).Include(l => l.Warehouse).OrderBy(l => l.Product.Name).ToListAsync())
                .Select(l => new object?[]
                {
                    l.Product.Sku, l.Product.Name, l.Product.Category, l.Warehouse.Name, l.OnHand, l.Reserved, l.Available,
                    l.Product.AverageCost, OrderMath.Round(l.OnHand * l.Product.AverageCost),
                })),
            "invoices" => Csv.Write(["Invoice", "Order", "Customer", "Issued", "Due", "Status", "Subtotal", "Tax", "Total", "Paid", "Balance"],
                (await Db.Invoices.AsNoTracking().Include(i => i.SalesOrder).Where(i => i.IssueDate >= start && i.IssueDate <= end).OrderBy(i => i.Id).ToListAsync())
                .Select(i => new object?[]
                {
                    i.Number, i.SalesOrder.Number, i.BillToName, i.IssueDate, i.DueDate, i.Status.Label(), i.Subtotal, i.Tax, i.Total, i.AmountPaid, i.Balance,
                })),
            "expenses" => Csv.Write(["Date", "Category", "Description", "Amount", "Paid by", "Reference"],
                (await Db.Expenses.AsNoTracking().Where(e => e.Date >= start && e.Date <= end).OrderBy(e => e.Date).ToListAsync())
                .Select(e => new object?[] { e.Date, e.Category.Label(), e.Description, e.Amount, e.Method.Label(), e.Reference })),
            _ => null,
        };
        if (file is null) return NotFound();
        Db.AddAuditEvent("Exported", "Export", $"The {what} list");
        await Db.SaveChangesAsync();
        return File(file, "text/csv", $"{what}-{display.Today:yyyy-MM-dd}.csv");
    }
}
