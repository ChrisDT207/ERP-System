using Erp.Web.Data;
using Erp.Web.Domain;
using Microsoft.EntityFrameworkCore;

namespace Erp.Web.Services;

public record MonthResult(DateOnly Month, decimal Revenue, decimal CostOfGoods, decimal Expenses)
{
    public decimal GrossProfit => Revenue - CostOfGoods;
    public decimal NetProfit => GrossProfit - Expenses;
}

public record RankedRow(int Id, string Name, int Quantity, decimal Revenue, decimal Cost)
{
    public decimal Profit => Revenue - Cost;
    public decimal Margin => Revenue == 0 ? 0 : Profit / Revenue;
}

public record StockValue(string Warehouse, int Units, decimal Value);

/// <summary>What customers owe, by how late it is.</summary>
public record Receivables(decimal NotDue, decimal Late30, decimal Late60, decimal LateMore)
{
    public decimal Overdue => Late30 + Late60 + LateMore;
    public decimal Total => NotDue + Overdue;
}

/// <summary>
/// Figures without tax. Revenue counts on the invoice date; the cost of goods is what they cost at
/// fulfilment. Buying stock is therefore not an expense until it is sold. Void invoices don't count.
/// </summary>
public class ReportService(ErpDbContext db)
{
    private IQueryable<Invoice> InvoicesIn(DateOnly from, DateOnly to) =>
        db.Invoices.Where(i => !i.IsVoid && i.IssueDate >= from && i.IssueDate <= to);

    private IQueryable<SalesOrderLine> LinesIn(DateOnly from, DateOnly to) =>
        db.SalesOrderLines.Where(l => l.SalesOrder.Invoice != null && !l.SalesOrder.Invoice.IsVoid
            && l.SalesOrder.Invoice.IssueDate >= from && l.SalesOrder.Invoice.IssueDate <= to);

    /// <summary>One result per calendar month that the period touches, including months without sales.</summary>
    public async Task<List<MonthResult>> ByMonthAsync(DateOnly from, DateOnly to)
    {
        var revenue = await InvoicesIn(from, to).GroupBy(i => new { i.IssueDate.Year, i.IssueDate.Month })
            .Select(g => new { g.Key, Sum = g.Sum(i => i.Subtotal) }).ToListAsync();
        var cost = await LinesIn(from, to)
            .GroupBy(l => new { l.SalesOrder.Invoice!.IssueDate.Year, l.SalesOrder.Invoice.IssueDate.Month })
            .Select(g => new { g.Key, Sum = g.Sum(l => l.Quantity * l.UnitCost) }).ToListAsync();
        var expenses = await db.Expenses.Where(e => e.Date >= from && e.Date <= to).GroupBy(e => new { e.Date.Year, e.Date.Month })
            .Select(g => new { g.Key, Sum = g.Sum(e => e.Amount) }).ToListAsync();

        var months = new List<MonthResult>();
        for (var month = new DateOnly(from.Year, from.Month, 1); month <= to; month = month.AddMonths(1))
        {
            months.Add(new MonthResult(month,
                revenue.Where(r => r.Key.Year == month.Year && r.Key.Month == month.Month).Sum(r => r.Sum),
                OrderMath.Round(cost.Where(r => r.Key.Year == month.Year && r.Key.Month == month.Month).Sum(r => r.Sum)),
                expenses.Where(r => r.Key.Year == month.Year && r.Key.Month == month.Month).Sum(r => r.Sum)));
        }
        return months;
    }

    public async Task<List<(ExpenseCategory Category, decimal Amount)>> ExpensesByCategoryAsync(DateOnly from, DateOnly to) =>
        (await db.Expenses.Where(e => e.Date >= from && e.Date <= to).GroupBy(e => e.Category)
            .Select(g => new { g.Key, Sum = g.Sum(e => e.Amount) }).ToListAsync())
        .OrderByDescending(e => e.Sum).Select(e => (e.Key, e.Sum)).ToList();

    public async Task<List<RankedRow>> TopProductsAsync(DateOnly from, DateOnly to, int count) =>
        (await LinesIn(from, to).GroupBy(l => new { l.ProductId, l.Product.Name })
            .Select(g => new { g.Key.ProductId, g.Key.Name, Quantity = g.Sum(l => l.Quantity), Net = g.Sum(l => l.Net), Cost = g.Sum(l => l.Quantity * l.UnitCost) })
            .OrderByDescending(r => r.Net).Take(count).ToListAsync())
        .Select(r => new RankedRow(r.ProductId, r.Name, r.Quantity, r.Net, r.Cost)).ToList();

    public async Task<List<RankedRow>> TopCustomersAsync(DateOnly from, DateOnly to, int count) =>
        (await LinesIn(from, to).GroupBy(l => new { l.SalesOrder.CustomerId, l.SalesOrder.Customer.Name })
            .Select(g => new { g.Key.CustomerId, g.Key.Name, Quantity = g.Sum(l => l.Quantity), Net = g.Sum(l => l.Net), Cost = g.Sum(l => l.Quantity * l.UnitCost) })
            .OrderByDescending(r => r.Net).Take(count).ToListAsync())
        .Select(r => new RankedRow(r.CustomerId, r.Name, r.Quantity, r.Net, r.Cost)).ToList();

    /// <summary>Stock on hand at average cost, as it is now.</summary>
    public async Task<List<StockValue>> StockValueAsync() =>
        (await db.StockLevels.GroupBy(l => l.Warehouse.Name)
            .Select(g => new { g.Key, Units = g.Sum(l => l.OnHand), Value = g.Sum(l => l.OnHand * l.Product.AverageCost) }).ToListAsync())
        .OrderBy(s => s.Key).Select(s => new StockValue(s.Key, s.Units, OrderMath.Round(s.Value))).ToList();

    public async Task<Receivables> ReceivablesAsync(DateOnly today)
    {
        var open = await db.Invoices.Where(i => !i.IsVoid && i.AmountPaid < i.Total)
            .GroupBy(i => i.DueDate).Select(g => new { DueDate = g.Key, Sum = g.Sum(i => i.Total - i.AmountPaid) }).ToListAsync();
        decimal Between(int from, int to) =>
            open.Where(o => today.DayNumber - o.DueDate.DayNumber is var late && late >= from && late <= to).Sum(o => o.Sum);
        return new Receivables(Between(int.MinValue, 0), Between(1, 30), Between(31, 60), Between(61, int.MaxValue));
    }
}
