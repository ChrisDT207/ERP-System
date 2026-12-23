using Erp.Web.Data;
using Erp.Web.Domain;
using Erp.Web.Models;
using Erp.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Erp.Web.Controllers;

[Authorize(Roles = Roles.CanSell)]
public class CustomersController(ErpDbContext db, SalesService sales, ICurrentUser user) : ErpController(db)
{
    public async Task<IActionResult> Index(string? q, bool inactive = false, int page = 1) =>
        View(await Db.Customers.AsNoTracking().Search(q?.Trim()).Where(c => c.IsActive != inactive).OrderBy(c => c.Name).ToPagedListAsync(page));

    public async Task<IActionResult> Details(int id)
    {
        if (await Db.Customers.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id) is not { } customer) return NotFound();
        return View(new CustomerDetails(customer,
            await sales.CreditUsedAsync(id),
            await Db.Invoices.Where(i => i.CustomerId == id && !i.IsVoid).SumAsync(i => i.Total - i.AmountPaid),
            await Db.SalesOrders.AsNoTracking().Where(o => o.CustomerId == id).OrderByDescending(o => o.Id).Take(10).ToListAsync(),
            await Db.Invoices.AsNoTracking().Where(i => i.CustomerId == id).OrderByDescending(i => i.Id).Take(10).ToListAsync()));
    }

    public IActionResult Create() => View("Form", new CustomerInput());

    [HttpPost]
    public async Task<IActionResult> Create(CustomerInput input)
    {
        if (!ModelState.IsValid) return View("Form", input);
        // Sales staff cannot decide how much credit a customer gets, so theirs start without any.
        if (!user.IsManager) (input.CreditLimit, input.PaymentTermsDays) = (0, new CustomerInput().PaymentTermsDays);
        var customer = new Customer();
        input.ApplyTo(customer);
        Db.Customers.Add(customer);
        await Db.SaveChangesAsync();
        Flash($"{customer.Name} was added.");
        return RedirectToAction(nameof(Details), new { customer.Id });
    }

    public async Task<IActionResult> Edit(int id) =>
        await Db.Customers.FindAsync(id) is { } customer ? View("Form", CustomerInput.From(customer)) : NotFound();

    [HttpPost]
    public async Task<IActionResult> Edit(int id, CustomerInput input)
    {
        if (await Db.Customers.FindAsync(id) is not { } customer) return NotFound();
        input.Id = id;
        if (!user.IsManager) (input.CreditLimit, input.PaymentTermsDays) = (customer.CreditLimit, customer.PaymentTermsDays);
        if (!ModelState.IsValid) return View("Form", input);
        input.ApplyTo(customer);
        if (!await TrySaveEditAsync(customer, input)) return View("Form", input);
        Flash("Changes saved.");
        return RedirectToAction(nameof(Details), new { id });
    }
}
