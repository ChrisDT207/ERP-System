using System.Net;
using System.Text.RegularExpressions;
using Erp.Web.Data;
using Erp.Web.Domain;
using Erp.Web.Models;
using Erp.Web.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Erp.Tests;

[CollectionDefinition(nameof(ErpApp))]
public class ErpAppCollection : ICollectionFixture<ErpApp>;

/// <summary>
/// Runs the real app against a throwaway SQL Server database filled with the demo data.
/// Uses LocalDB unless ERP_TEST_SERVER holds another connection string (without a database name).
/// </summary>
public class ErpApp : WebApplicationFactory<Program>, IAsyncLifetime
{
    private readonly string connection =
        (Environment.GetEnvironmentVariable("ERP_TEST_SERVER") ?? @"Server=(localdb)\MSSQLLocalDB;Trusted_Connection=True;TrustServerCertificate=True")
        .TrimEnd(';') + $";Database=ErpTests_{Guid.NewGuid():N}";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:Erp", connection);
        builder.UseSetting("Erp:MigrateOnStartup", "true");
        builder.UseSetting("Erp:SeedDemoData", "true");
        builder.UseSetting("Erp:TimeZone", "UTC");
    }

    public Task InitializeAsync()
    {
        _ = Server; // Starts the app, which creates the database.
        return Task.CompletedTask;
    }

    async Task IAsyncLifetime.DisposeAsync()
    {
        await WithDbAsync(db => db.Database.EnsureDeletedAsync());
        await DisposeAsync();
    }

    public async Task<T> WithDbAsync<T>(Func<ErpDbContext, Task<T>> work)
    {
        using var scope = Services.CreateScope();
        return await work(scope.ServiceProvider.GetRequiredService<ErpDbContext>());
    }

    public async Task<AppUser> AddUserAsync(string role = Roles.Sales, bool mustChangePassword = false)
    {
        using var scope = Services.CreateScope();
        var name = $"user-{Guid.NewGuid():N}";
        return await scope.ServiceProvider.GetRequiredService<DatabaseSetup>()
            .CreateUserAsync(name, $"{name}@demo.test", DemoData.Password, role, mustChangePassword);
    }

    /// <summary>Runs work as the system user, with services that are created fresh like in a web request.</summary>
    public async Task<T> WithAsync<TService, T>(Func<TService, Task<T>> work) where TService : notnull
    {
        using var scope = Services.CreateScope();
        return await work(scope.ServiceProvider.GetRequiredService<TService>());
    }

    public Task WithAsync<TService>(Func<TService, Task> work) where TService : notnull =>
        WithAsync<TService, bool>(async service =>
        {
            await work(service);
            return true;
        });

    /// <summary>Two new warehouses, a product with stock in the first one, a customer and a supplier, used by one test only.</summary>
    public async Task<Shop> OpenShopAsync(int onHand = 100, decimal cost = 10, decimal price = 25, decimal? creditLimit = null, int reorderLevel = 0)
    {
        var name = Guid.NewGuid().ToString("N")[..8];
        return await WithDbAsync(async db =>
        {
            var supplier = new Supplier { Name = $"Supplier {name}" };
            var customer = new Customer { Name = $"Customer {name}", CreditLimit = creditLimit, PaymentTermsDays = 14, Address = "1 Test Street" };
            var main = new Warehouse { Code = name, Name = $"Main {name}" };
            var other = new Warehouse { Code = "B" + name, Name = $"Other {name}" };
            var product = new Product
            {
                Sku = $"SKU-{name}", Name = $"Product {name}", SalePrice = price, AverageCost = cost, TaxRate = 15,
                ReorderLevel = reorderLevel, ReorderQuantity = 50, PreferredSupplier = supplier,
            };
            db.AddRange(supplier, customer, main, other, product);
            await db.SaveChangesAsync();
            if (onHand > 0)
            {
                db.StockLevels.Add(new StockLevel { ProductId = product.Id, WarehouseId = main.Id, OnHand = onHand });
                db.StockMovements.Add(new StockMovement
                {
                    ProductId = product.Id, WarehouseId = main.Id, Type = MovementType.Opening, Quantity = onHand, BalanceAfter = onHand, UnitCost = cost,
                });
                await db.SaveChangesAsync();
            }
            return new Shop(this, product.Id, main.Id, other.Id, customer.Id, supplier.Id);
        });
    }

    public Browser Open() => new(CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false }));

    public async Task<Browser> SignInAsync(string email)
    {
        var browser = Open();
        var response = await browser.TrySignInAsync(email, DemoData.Password);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return browser;
    }

    private readonly Dictionary<string, Browser> sessions = [];

    /// <summary>A shared session of a demo user, for tests that only look. Signing in is slow on purpose.</summary>
    public async Task<Browser> SessionAsync(string role) =>
        sessions.TryGetValue(role, out var session) ? session : sessions[role] = await SignInAsync($"{role}@demo.test");

    public Task<Browser> SignInAsync(AppUser user) => SignInAsync(user.Email!);
}

public record Shop(ErpApp App, int ProductId, int WarehouseId, int OtherWarehouseId, int CustomerId, int SupplierId)
{
    public SalesOrderInput SalesInput(int quantity, decimal price = 25, decimal discount = 0) => new()
    {
        CustomerId = CustomerId, WarehouseId = WarehouseId,
        Lines = [new() { ProductId = ProductId, Quantity = quantity, Price = price, DiscountPercent = discount }],
    };

    public Task<SalesOrder> DraftAsync(int quantity, decimal price = 25, decimal discount = 0) =>
        App.WithAsync<SalesService, SalesOrder>(s => s.SaveDraftAsync(SalesInput(quantity, price, discount)));

    public async Task<SalesOrder> ConfirmedAsync(int quantity)
    {
        var order = await DraftAsync(quantity);
        await App.WithAsync<SalesService>(s => s.ConfirmAsync(order.Id));
        return order;
    }

    public async Task<PurchaseOrder> PlacedAsync(int quantity, decimal cost)
    {
        var order = await App.WithAsync<PurchasingService, PurchaseOrder>(p => p.SaveDraftAsync(new PurchaseOrderInput
        {
            SupplierId = SupplierId, WarehouseId = WarehouseId, Lines = [new() { ProductId = ProductId, Quantity = quantity, Price = cost }],
        }));
        await App.WithAsync<PurchasingService>(p => p.PlaceAsync(order.Id));
        return order;
    }

    public async Task<ReceiveInput> DeliveryAsync(int orderId, int quantity)
    {
        var order = await App.WithDbAsync(db => db.PurchaseOrders.Include(o => o.Lines).SingleAsync(o => o.Id == orderId));
        return new ReceiveInput { Id = orderId, RowVersion = order.RowVersion, Quantities = { [order.Lines[0].Id] = quantity } };
    }

    /// <summary>(on hand, reserved) in the main warehouse.</summary>
    public async Task<(int OnHand, int Reserved)> StockAsync(int? warehouse = null)
    {
        var id = warehouse ?? WarehouseId;
        var level = await App.WithDbAsync(db => db.StockLevels.SingleOrDefaultAsync(l => l.ProductId == ProductId && l.WarehouseId == id));
        return (level?.OnHand ?? 0, level?.Reserved ?? 0);
    }

    public Task<List<StockMovement>> MovementsAsync() =>
        App.WithDbAsync(db => db.StockMovements.Where(m => m.ProductId == ProductId).OrderBy(m => m.Id).ToListAsync());

    public Task<Product> ProductAsync() => App.WithDbAsync(db => db.Products.SingleAsync(p => p.Id == ProductId));

    public Task<SalesOrder> OrderAsync(int id) =>
        App.WithDbAsync(db => db.SalesOrders.Include(o => o.Lines).Include(o => o.Invoice).SingleAsync(o => o.Id == id));
}

/// <summary>An HTTP client that keeps cookies and sends the anti-forgery token like a real form does.</summary>
public partial class Browser(HttpClient http)
{
    public HttpClient Http => http;

    public Task<HttpResponseMessage> GetAsync(string url) => http.GetAsync(url);

    public async Task<HttpResponseMessage> TrySignInAsync(string email, string password) =>
        await PostAsync("/account/login", new() { ["Email"] = email, ["Password"] = password }, "/account/login");

    /// <summary>Loads <paramref name="formUrl"/> for a token, then posts the fields.</summary>
    public async Task<HttpResponseMessage> PostAsync(string url, Dictionary<string, string?> fields, string formUrl = "/account/changepassword")
    {
        var html = await http.GetStringAsync(formUrl);
        fields["__RequestVerificationToken"] = HiddenValue(html, "__RequestVerificationToken");
        return await http.PostAsync(url, new FormUrlEncodedContent(fields!));
    }

    public async Task<string> RowVersionAsync(string editUrl) => HiddenValue(await http.GetStringAsync(editUrl), "RowVersion");

    private static string HiddenValue(string html, string name)
    {
        var input = Regex.Match(html, $"<input[^>]*name=\"{name}\"[^>]*>").Value;
        return WebUtility.HtmlDecode(ValueAttribute().Match(input).Groups[1].Value);
    }

    [GeneratedRegex("value=\"([^\"]*)\"")]
    private static partial Regex ValueAttribute();
}
