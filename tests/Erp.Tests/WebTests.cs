using System.Net;
using Erp.Web.Data;
using Erp.Web.Domain;
using Microsoft.EntityFrameworkCore;

namespace Erp.Tests;

[Collection(nameof(ErpApp))]
public class WebTests(ErpApp app)
{
    private static void AssertDenied(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("AccessDenied", response.Headers.Location!.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/products")]
    [InlineData("/salesorders")]
    [InlineData("/reports")]
    public async Task Visitors_are_sent_to_sign_in(string url)
    {
        var response = await app.Open().GetAsync(url);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("/Account/Login", response.Headers.Location!.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    private const string Everyone = "admin,manager,sales,warehouse";
    private const string Sellers = "admin,manager,sales";
    private const string StockHandlers = "admin,manager,warehouse";
    private const string Managers = "admin,manager";

    /// <summary>Opens every page as every role: it works for those who may see it and is refused to the others.</summary>
    [Theory]
    [InlineData("/", Everyone)]
    [InlineData("/home/search?q=drill", Everyone)]
    [InlineData("/products", Everyone)]
    [InlineData("/products?sort=-available&show=out", Everyone)]
    [InlineData("/products/details/1", Everyone)]
    [InlineData("/products/create", Managers)]
    [InlineData("/products/edit/1", Managers)]
    [InlineData("/stock/movements?type=Sale&warehouse=1&from=2020-01-01&to=2100-01-01&q=a", Everyone)]
    [InlineData("/stock/adjust?product=1", StockHandlers)]
    [InlineData("/stock/transfer?product=1", StockHandlers)]
    [InlineData("/stock/reorder", StockHandlers)]
    [InlineData("/salesorders?status=Fulfilled&q=SO", Everyone)]
    [InlineData("/salesorders/details/1", Everyone)]
    [InlineData("/salesorders/create", Sellers)]
    [InlineData("/customers", Sellers)]
    [InlineData("/customers/details/1", Sellers)]
    [InlineData("/customers/edit/1", Sellers)]
    [InlineData("/invoices?show=overdue", Sellers)]
    [InlineData("/invoices/details/1", Sellers)]
    [InlineData("/purchaseorders?status=Received", StockHandlers)]
    [InlineData("/purchaseorders/details/1", StockHandlers)]
    [InlineData("/purchaseorders/create", Managers)]
    [InlineData("/suppliers", StockHandlers)]
    [InlineData("/suppliers/details/1", StockHandlers)]
    [InlineData("/suppliers/edit/1", Managers)]
    [InlineData("/warehouses", Managers)]
    [InlineData("/warehouses/edit/1", Managers)]
    [InlineData("/expenses?category=Rent", Managers)]
    [InlineData("/expenses/create", Managers)]
    [InlineData("/expenses/edit/1", Managers)]
    [InlineData("/reports", Managers)]
    [InlineData("/reports?from=2030-01-01&to=2020-01-01", Managers)]
    [InlineData("/users", "admin")]
    [InlineData("/users/create", "admin")]
    [InlineData("/audit?type=SalesOrder", "admin")]
    public async Task Pages_open_for_the_right_roles_only(string url, string allowed)
    {
        foreach (var role in Everyone.Split(','))
        {
            var response = await (await app.SessionAsync(role)).GetAsync(url);
            if (allowed.Split(',').Contains(role)) Assert.True(response.StatusCode == HttpStatusCode.OK, $"{role} got {response.StatusCode} for {url}");
            else AssertDenied(response);
        }
    }

    [Fact]
    public async Task Costs_are_only_shown_to_managers()
    {
        foreach (var (email, visible) in new[] { ("manager@demo.test", true), ("sales@demo.test", false), ("warehouse@demo.test", false) })
        {
            var browser = await app.SignInAsync(email);
            Assert.Equal(visible, (await browser.Http.GetStringAsync("/products/details/1")).Contains("Average cost"));
            Assert.Equal(visible, (await browser.Http.GetStringAsync("/")).Contains("Stock value"));
        }
        var warehouse = await app.SignInAsync("warehouse@demo.test");
        Assert.DoesNotContain("Unit cost", await warehouse.Http.GetStringAsync("/purchaseorders/details/1"));
    }

    [Fact]
    public async Task An_order_goes_from_form_to_invoice_through_the_web_pages()
    {
        var shop = await app.OpenShopAsync();
        var sales = await app.SignInAsync("sales@demo.test");
        var response = await sales.PostAsync("/salesorders/save", new()
        {
            ["Id"] = "0", ["CustomerId"] = $"{shop.CustomerId}", ["WarehouseId"] = $"{shop.WarehouseId}", ["confirm"] = "true",
            // The rows of the line editor keep their own index, so removed rows leave holes; empty rows are ignored.
            ["Lines.Index"] = "3", ["Lines[3].ProductId"] = $"{shop.ProductId}", ["Lines[3].Quantity"] = "4", ["Lines[3].Price"] = "19.95", ["Lines[3].DiscountPercent"] = "",
        }, "/salesorders/create");
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var id = await app.WithDbAsync(db => db.SalesOrders.Where(o => o.CustomerId == shop.CustomerId).Select(o => o.Id).SingleAsync());
        Assert.Equal((100, 4), await shop.StockAsync());

        AssertDenied(await sales.PostAsync($"/salesorders/fulfil/{id}", []));
        var warehouse = await app.SignInAsync("warehouse@demo.test");
        AssertDenied(await warehouse.PostAsync($"/salesorders/cancel/{id}", []));
        await warehouse.PostAsync($"/salesorders/fulfil/{id}", []);

        Assert.Equal((96, 0), await shop.StockAsync());
        var order = await shop.OrderAsync(id);
        Assert.Equal(79.80m, order.Invoice!.Subtotal);
        Assert.Equal("Lerato Botha", (await shop.MovementsAsync())[^1].UserName);
        Assert.Contains(order.Invoice.Number, await sales.Http.GetStringAsync($"/invoices/details/{order.Invoice.Id}"));
        AssertDenied(await sales.PostAsync("/invoices/pay", new() { ["InvoiceId"] = $"{order.Invoice.Id}", ["Amount"] = "1" }));
    }

    [Fact]
    public async Task A_refused_order_form_keeps_what_was_typed()
    {
        var shop = await app.OpenShopAsync();
        var sales = await app.SignInAsync("sales@demo.test");
        var response = await sales.PostAsync("/salesorders/save", new()
        {
            ["Id"] = "0", ["CustomerId"] = $"{shop.CustomerId}", ["WarehouseId"] = $"{shop.WarehouseId}", ["Notes"] = "Keep me",
            ["Lines.Index"] = "0", ["Lines[0].ProductId"] = $"{shop.ProductId}", ["Lines[0].Quantity"] = "", ["Lines[0].Price"] = "5",
        }, "/salesorders/create");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();
        Assert.Contains("Enter a quantity of 1 or more", html);
        Assert.Contains("Keep me", html);
    }

    [Fact]
    public async Task Sales_staff_cannot_give_credit()
    {
        var sales = await app.SignInAsync("sales@demo.test");
        var name = $"New {Guid.NewGuid():N}";
        await sales.PostAsync("/customers/create", new() { ["Name"] = name, ["CreditLimit"] = "999999", ["PaymentTermsDays"] = "300", ["IsActive"] = "true" });
        var customer = await app.WithDbAsync(db => db.Customers.SingleAsync(c => c.Name == name));
        Assert.Equal((0m, 30), (customer.CreditLimit, customer.PaymentTermsDays));
    }

    [Fact]
    public async Task Simultaneous_edits_do_not_overwrite_each_other()
    {
        var shop = await app.OpenShopAsync();
        var url = $"/suppliers/edit/{shop.SupplierId}";
        var manager = await app.SignInAsync("manager@demo.test");
        var version = await manager.RowVersionAsync(url);
        Dictionary<string, string?> Form(string name) => new() { ["Name"] = name, ["RowVersion"] = version, ["PaymentTermsDays"] = "30", ["LeadTimeDays"] = "7", ["IsActive"] = "true" };

        Assert.Equal(HttpStatusCode.Redirect, (await manager.PostAsync(url, Form("First"))).StatusCode);
        var second = await manager.PostAsync(url, Form("Second"));
        Assert.Contains("Somebody else changed this", await second.Content.ReadAsStringAsync());
        Assert.Equal("First", await app.WithDbAsync(db => db.Suppliers.Where(s => s.Id == shop.SupplierId).Select(s => s.Name).SingleAsync()));

        // The same for an order of which only the lines change.
        var order = await shop.DraftAsync(1);
        var stale = shop.SalesInput(2);
        (stale.Id, stale.RowVersion) = (order.Id, order.RowVersion);
        var fresh = shop.SalesInput(1);
        (fresh.Id, fresh.RowVersion) = (order.Id, order.RowVersion);
        await app.WithAsync<Erp.Web.Services.SalesService>(s => s.SaveDraftAsync(fresh));
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => app.WithAsync<Erp.Web.Services.SalesService>(s => s.SaveDraftAsync(stale)));
    }

    [Fact]
    public async Task Changes_are_audited_with_old_and_new_values_and_the_person()
    {
        var shop = await app.OpenShopAsync();
        var manager = await app.SignInAsync("manager@demo.test");
        var url = $"/products/edit/{shop.ProductId}";
        var product = await shop.ProductAsync();
        var response = await manager.PostAsync(url, new()
        {
            ["Name"] = product.Name, ["Sku"] = product.Sku, ["Unit"] = "each", ["SalePrice"] = "30", ["TaxRate"] = "15", ["ReorderLevel"] = "0",
            ["ReorderQuantity"] = "50", ["IsActive"] = "true", ["RowVersion"] = await manager.RowVersionAsync(url),
        });
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var entry = await app.WithDbAsync(db => db.AuditEntries.OrderByDescending(a => a.Id)
            .FirstAsync(a => a.EntityType == "Product" && a.EntityId == shop.ProductId.ToString()));
        Assert.Equal("Thandi Nkosi", entry.UserName);
        Assert.Contains("\"SalePrice\":[\"25.00\",\"30\"]", entry.Changes);
    }

    [Fact]
    public async Task A_new_product_starts_with_its_opening_stock()
    {
        var shop = await app.OpenShopAsync();
        var manager = await app.SignInAsync("manager@demo.test");
        var sku = $"NEW-{Guid.NewGuid():N}"[..20];
        Dictionary<string, string?> Form() => new()
        {
            ["Name"] = "New product", ["Sku"] = sku, ["Unit"] = "box", ["SalePrice"] = "12.50", ["TaxRate"] = "15", ["ReorderLevel"] = "0", ["ReorderQuantity"] = "0",
            ["OpeningQuantity"] = "8", ["OpeningCost"] = "4.25", ["OpeningWarehouseId"] = $"{shop.WarehouseId}", ["IsActive"] = "true",
        };
        Assert.Equal(HttpStatusCode.Redirect, (await manager.PostAsync("/products/create", Form())).StatusCode);
        var product = await app.WithDbAsync(db => db.Products.Include(p => p.StockLevels).SingleAsync(p => p.Sku == sku));
        Assert.Equal((4.25m, 8), (product.AverageCost, product.StockLevels.Single().OnHand));

        var again = await manager.PostAsync("/products/create", Form());
        Assert.Contains("Another product has this SKU", await again.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("invoices", "Invoice,Order,Customer")]
    [InlineData("expenses", "Date,Category")]
    [InlineData("stock", "SKU,Product")]
    public async Task Exports_download(string what, string start)
    {
        var manager = await app.SignInAsync("manager@demo.test");
        var response = await manager.PostAsync("/reports/export", new() { ["what"] = what });
        Assert.Equal("text/csv", response.Content.Headers.ContentType!.MediaType);
        Assert.StartsWith(start, (await response.Content.ReadAsStringAsync()).TrimStart('\uFEFF'));
        AssertDenied(await (await app.SignInAsync("sales@demo.test")).PostAsync("/reports/export", new() { ["what"] = what }));
    }

    [Fact]
    public async Task Deactivated_users_cannot_sign_in_and_new_ones_must_choose_a_password()
    {
        var user = await app.AddUserAsync(mustChangePassword: true);
        var response = await (await app.SignInAsync(user)).GetAsync("/products");
        Assert.Contains("/Account/ChangePassword", response.Headers.Location!.ToString(), StringComparison.OrdinalIgnoreCase);

        await app.WithDbAsync(db => db.Users.Where(u => u.Id == user.Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.IsActive, false)));
        Assert.Equal(HttpStatusCode.OK, (await app.Open().TrySignInAsync(user.Email!, DemoData.Password)).StatusCode);
    }

    [Fact]
    public async Task Forms_without_the_antiforgery_token_are_refused()
    {
        var manager = await app.SignInAsync("manager@demo.test");
        var response = await manager.Http.PostAsync("/salesorders/confirm/1", new FormUrlEncodedContent([]));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
}
