using System.Text.Json;
using Erp.Web.Data;
using Erp.Web.Domain;
using Erp.Web.Models;
using Erp.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Erp.Web.Controllers;

/// <summary>What the controllers share: messages, drop-down contents, and turning refusals into something readable.</summary>
public abstract class ErpController(ErpDbContext db) : Controller
{
    private const string EditConflict =
        "Somebody else changed this while you were working on it. Reload the page to see their version, then make your changes again.";

    protected ErpDbContext Db => db;

    protected void Flash(string message) => TempData["Flash"] = message;
    protected void FlashError(string message) => TempData["FlashError"] = message;

    /// <summary>Runs an action button's operation, then shows the page again with the outcome.</summary>
    protected async Task<IActionResult> RunAsync(Func<Task> operation, string success, string redirectTo)
    {
        if (!ModelState.IsValid)
            FlashError(string.Join(" ", ModelState.Values.SelectMany(v => v.Errors).Select(e => e.ErrorMessage).Distinct()));
        else if (await TryAsync(operation) is { } error) FlashError(error);
        else Flash(success);
        return Redirect(redirectTo);
    }

    /// <summary>Runs a form's save. On refusal the message is on the form and the result is false.</summary>
    protected async Task<bool> TrySaveAsync(Func<Task> operation)
    {
        if (!ModelState.IsValid) return false;
        if (await TryAsync(operation) is not { } error) return true;
        ModelState.AddModelError("", error);
        return false;
    }

    /// <summary>Saves an edit unless somebody else saved the record after the form was opened.</summary>
    protected Task<bool> TrySaveEditAsync(Record record, RecordInput input)
    {
        db.Entry(record).Property(r => r.RowVersion).OriginalValue = input.RowVersion ?? [];
        return TrySaveAsync(() => db.SaveChangesAsync());
    }

    private static async Task<string?> TryAsync(Func<Task> operation)
    {
        try
        {
            await operation();
            return null;
        }
        catch (BusinessRuleException e)
        {
            return e.Message;
        }
        catch (DbUpdateConcurrencyException)
        {
            return EditConflict;
        }
        catch (DbUpdateException e) when (e.InnerException is SqlException { Number: 2601 or 2627 })
        {
            return "That code is already in use.";
        }
    }

    protected async Task LoadWarehousesAsync(bool all = false) =>
        ViewData["Warehouses"] = await db.Warehouses.Where(w => all || w.IsActive).OrderBy(w => w.Name)
            .Select(w => new Option(w.Id.ToString(), w.Name)).ToListAsync();

    protected async Task LoadSuppliersAsync(int? include = null) =>
        ViewData["Suppliers"] = await db.Suppliers.Where(s => s.IsActive || s.Id == include).OrderBy(s => s.Name)
            .Select(s => new Option(s.Id.ToString(), s.Name)).ToListAsync();

    protected async Task LoadProductsAsync() =>
        ViewData["Products"] = await db.Products.Where(p => p.IsActive || p.StockLevels.Any(l => l.OnHand > 0)).OrderBy(p => p.Name)
            .Select(p => new Option(p.Id.ToString(), p.Name + " (" + p.Sku + ")")).ToListAsync();

    /// <summary>Products for the line editor: active ones, plus those that are on the order already.</summary>
    protected async Task LoadProductChoicesAsync(IEnumerable<OrderLineInput> lines, bool isPurchase)
    {
        var used = lines.Where(l => l.ProductId != null).Select(l => l.ProductId!.Value).ToList();
        var products = await db.Products.AsNoTracking().Include(p => p.StockLevels)
            .Where(p => p.IsActive || used.Contains(p.Id)).OrderBy(p => p.Name).ToListAsync();
        ViewData["ProductChoices"] = products.Select(p => new ProductChoice(
            p.Id, $"{p.Name} ({p.Sku})", isPurchase ? OrderMath.Round(p.AverageCost) : p.SalePrice, isPurchase ? 0 : p.TaxRate,
            JsonSerializer.Serialize(p.StockLevels.ToDictionary(l => l.WarehouseId, l => l.Available)))).ToList();
    }

    protected Task<List<AuditEntry>> HistoryAsync(Record record) =>
        db.AuditEntries.AsNoTracking().Where(a => a.EntityType == record.GetType().Name && a.EntityId == record.Id.ToString())
            .OrderByDescending(a => a.Id).Take(50).ToListAsync();
}
