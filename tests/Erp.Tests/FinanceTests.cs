using System.Text;
using Erp.Web.Domain;
using Erp.Web.Models;
using Erp.Web.Services;
using Microsoft.EntityFrameworkCore;

namespace Erp.Tests;

[Collection(nameof(ErpApp))]
public class FinanceTests(ErpApp app)
{
    private async Task<Invoice> InvoiceAsync(Shop shop, int quantity = 40)
    {
        var order = await shop.ConfirmedAsync(quantity);
        return await app.WithAsync<SalesService, Invoice>(s => s.FulfilAsync(order.Id));
    }

    private Task<Invoice> ReloadAsync(int id) => app.WithDbAsync(db => db.Invoices.Include(i => i.Payments).SingleAsync(i => i.Id == id));

    private async Task PayAsync(int invoiceId, decimal amount)
    {
        var invoice = await ReloadAsync(invoiceId);
        await app.WithAsync<InvoiceService>(s => s.AddPaymentAsync(new PaymentInput
        {
            InvoiceId = invoiceId, RowVersion = invoice.RowVersion, Date = invoice.IssueDate, Amount = amount,
        }));
    }

    [Fact]
    public async Task Payments_settle_an_invoice_and_can_be_taken_back()
    {
        var shop = await app.OpenShopAsync();
        var id = (await InvoiceAsync(shop)).Id; // 40 × 25 + 15% = 1150
        Assert.Equal(InvoiceStatus.Unpaid, (await ReloadAsync(id)).Status);
        await PayAsync(id, 150);
        Assert.Equal((InvoiceStatus.PartlyPaid, 1000m), ((await ReloadAsync(id)).Status, (await ReloadAsync(id)).Balance));
        await Assert.ThrowsAsync<BusinessRuleException>(() => PayAsync(id, 1000.01m));
        await PayAsync(id, 1000);
        var paid = await ReloadAsync(id);
        Assert.Equal(InvoiceStatus.Paid, paid.Status);

        await app.WithAsync<InvoiceService>(s => s.RemovePaymentAsync(paid.Payments.Single(p => p.Amount == 1000).Id));
        Assert.Equal(1000, (await ReloadAsync(id)).Balance);
    }

    [Fact]
    public async Task A_paid_order_cannot_be_reversed()
    {
        var shop = await app.OpenShopAsync();
        var invoice = await InvoiceAsync(shop);
        await PayAsync(invoice.Id, 1);
        await Assert.ThrowsAsync<BusinessRuleException>(() => app.WithAsync<SalesService>(s => s.ReverseAsync(invoice.SalesOrderId)));
        Assert.Equal((60, 0), await shop.StockAsync());
    }

    [Fact]
    public async Task The_credit_limit_counts_invoices_and_open_orders()
    {
        var shop = await app.OpenShopAsync(creditLimit: 1000);
        await InvoiceAsync(shop, 20); // 575
        await shop.ConfirmedAsync(10); // 287.50
        var order = await shop.DraftAsync(10);
        var error = await Assert.ThrowsAsync<BusinessRuleException>(() => app.WithAsync<SalesService>(s => s.ConfirmAsync(order.Id)));
        Assert.Contains("credit limit", error.Message);

        // A manager may approve it.
        var manager = await app.SignInAsync("manager@demo.test");
        await manager.PostAsync($"/salesorders/confirm/{order.Id}", []);
        Assert.Equal(SalesOrderStatus.Confirmed, (await shop.OrderAsync(order.Id)).Status);
    }

    [Fact]
    public async Task Reports_use_the_cost_at_the_time_of_sale_and_ignore_void_invoices()
    {
        // Far from the demo data, so only this test's figures are in the period.
        var month = new DateOnly(2015, 3, 1);
        var shop = await app.OpenShopAsync(onHand: 100, cost: 10);
        var sold = await InvoiceAsync(shop, 40);
        var returned = await InvoiceAsync(shop, 10);
        await app.WithAsync<SalesService>(s => s.ReverseAsync(returned.SalesOrderId));
        await app.WithDbAsync(async db =>
        {
            db.Expenses.Add(new Expense { Date = month.AddDays(9), Description = "Test", Amount = 100, Category = ExpenseCategory.Rent });
            // A later purchase at another price must not change past profit.
            (await db.Products.SingleAsync(p => p.Id == shop.ProductId)).AverageCost = 99;
            await db.SaveChangesAsync();
            return await db.Invoices.Where(i => i.Id == sold.Id || i.Id == returned.Id).ExecuteUpdateAsync(s => s.SetProperty(i => i.IssueDate, month.AddDays(14)));
        });

        var months = await app.WithAsync<ReportService, List<MonthResult>>(r => r.ByMonthAsync(month, month.AddMonths(2).AddDays(-1)));
        Assert.Equal(2, months.Count);
        Assert.Equal((1000m, 400m, 100m, 600m, 500m), (months[0].Revenue, months[0].CostOfGoods, months[0].Expenses, months[0].GrossProfit, months[0].NetProfit));
        Assert.Equal(0, months[1].Revenue);
        var top = Assert.Single(await app.WithAsync<ReportService, List<RankedRow>>(r => r.TopProductsAsync(month, month.AddDays(30), 5)));
        Assert.Equal((40, 1000m, 0.6m), (top.Quantity, top.Revenue, top.Margin));
    }

    [Fact]
    public void Csv_cells_cannot_become_formulas()
    {
        var text = Encoding.UTF8.GetString(Csv.Write(["Name"], [["=1+1"], ["a,b"], ["+27 11 555 0100"], [-5]]));
        Assert.Contains("'=1+1\r\n\"a,b\"\r\n+27 11 555 0100\r\n-5\r\n", text);
    }
}
