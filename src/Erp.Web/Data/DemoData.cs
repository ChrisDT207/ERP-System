using Erp.Web.Domain;
using Erp.Web.Models;
using Erp.Web.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Erp.Web.Data;

/// <summary>
/// Plays about six months of an invented distributor's business through the real services, with a clock
/// that starts in the past. So the demo figures follow the same rules as everything entered by hand.
/// </summary>
public class DemoData
{
    public const string Password = "demo-password-1";

    public static readonly (string Name, string Email, string Role)[] Users =
    [
        ("Alex Morgan", "admin@demo.test", Roles.Admin),
        ("Thandi Nkosi", "manager@demo.test", Roles.Manager),
        ("Sam Pillay", "sales@demo.test", Roles.Sales),
        ("Lerato Botha", "warehouse@demo.test", Roles.Warehouse),
    ];

    private const int Days = 182;

    private readonly ErpDbContext db;
    private readonly DemoClock clock = new();
    private readonly DemoUser user = new();
    private readonly Display display;
    private readonly DateOnly today;
    private readonly StockService stock;
    private readonly SalesService sales;
    private readonly PurchasingService purchasing;
    private readonly InvoiceService invoices;
    private readonly ReorderService reorder;

    // A fixed seed, so every fresh database tells the same story.
    private readonly Random random = new(20);

    public DemoData(DbContextOptions<ErpDbContext> dbOptions, IOptions<ErpOptions> options, TimeProvider realClock)
    {
        today = new Display(options, realClock).Today;
        display = new Display(options, clock);
        db = new ErpDbContext(dbOptions, user, clock);
        var work = new UnitOfWork(db);
        stock = new StockService(db, work, user, clock);
        sales = new SalesService(db, work, stock, user, display);
        purchasing = new PurchasingService(db, work, stock, display);
        invoices = new InvoiceService(db, work, display);
        reorder = new ReorderService(db, work, purchasing);
    }

    public async Task SeedAsync()
    {
        await using var _ = db;
        // All or nothing: a start that is interrupted leaves an empty database, not half a demo.
        await using var transaction = await db.Database.BeginTransactionAsync();
        SetTime(today.AddDays(-Days), 8, Users[1].Name);
        var warehouses = await AddMasterDataAsync();

        for (var day = today.AddDays(-Days); day <= today; day = day.AddDays(1))
        {
            await PayExpensesAsync(day);
            if (day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) continue;
            await ReceiveAsync(day);
            if (day.DayOfWeek is DayOfWeek.Monday or DayOfWeek.Thursday && day < today.AddDays(-2)) await ReorderAsync(day, warehouses[0]);
            await ShipAsync(day);
            await SellAsync(day, warehouses);
            await CollectPaymentsAsync(day);
            if (day.DayOfWeek == DayOfWeek.Friday) await BalanceWarehousesAsync(day);
            if (day.Day is >= 15 and <= 17 && day.DayOfWeek != DayOfWeek.Friday) await RemoveDamagedAsync(day);
        }
        await transaction.CommitAsync();
    }

    private void SetTime(DateOnly day, int hour, string who)
    {
        clock.Now = new DateTimeOffset(display.ToUtc(day.ToDateTime(new TimeOnly(hour, random.Next(60)))), TimeSpan.Zero);
        user.Name = who;
    }

    private async Task<int[]> AddMasterDataAsync()
    {
        var johannesburg = new Warehouse { Code = "JHB", Name = "Johannesburg", Address = "14 Foundry Road, Johannesburg" };
        var capeTown = new Warehouse { Code = "CPT", Name = "Cape Town", Address = "3 Dock Lane, Cape Town" };
        db.AddRange(johannesburg, capeTown);

        Supplier Supplier(string name, string contact, int leadTime) => new()
        {
            Name = name, ContactName = contact, Email = $"orders@{Slug(name)}.example", Phone = $"011 555 01{random.Next(10, 99)}", LeadTimeDays = leadTime,
        };
        var tools = Supplier("Highveld Tools", "Pieter Venter", 7);
        var safety = Supplier("SafeHands Safety", "Naledi Dube", 5);
        var electric = Supplier("Volt & Co", "Imran Patel", 10);
        var packing = Supplier("BoxWorks Packaging", "Karen Smit", 4);

        Customer Customer(string name, string contact, string address, decimal? limit, int terms = 30) => new()
        {
            Name = name, ContactName = contact, Address = address, Email = $"accounts@{Slug(name)}.example",
            Phone = $"021 555 01{random.Next(10, 99)}", CreditLimit = limit, PaymentTermsDays = terms,
        };
        db.AddRange(
            Customer("Baobab Builders", "Sipho Mokoena", "8 Quarry Street, Pretoria", 250_000),
            Customer("Coastal Hardware", "Megan Adams", "21 Harbour View, Gqeberha", 200_000),
            Customer("Fynbos Lodge", "Johan le Roux", "Route 62, Barrydale", 60_000, 14),
            Customer("Jacaranda Schools Trust", "Ayanda Zulu", "5 College Avenue, Pretoria", 120_000),
            Customer("Kestrel Engineering", "Ravi Naidoo", "40 Industrial Crescent, Durban", 300_000, 45),
            Customer("Mzansi Maintenance", "Palesa Molefe", "17 Loop Street, Cape Town", 150_000),
            Customer("Protea Properties", "Chris Jacobs", "2 Garden Square, Stellenbosch", null),
            Customer("Redline Motors", "Fatima Khan", "88 Main Road, Bloemfontein", 100_000, 14));

        // Name, category, supplier, unit, cost, price, reorder level, usual quantity
        (string Name, string Category, Supplier Supplier, string Unit, decimal Cost, decimal Price, int Level, int Quantity)[] products =
        [
            ("Cordless drill 18V", "Power tools", tools, "each", 890, 1399, 15, 40),
            ("Angle grinder 115mm", "Power tools", tools, "each", 540, 849, 12, 30),
            ("Claw hammer 450g", "Hand tools", tools, "each", 92, 165, 30, 80),
            ("Screwdriver set, 12 piece", "Hand tools", tools, "set", 145, 249, 25, 60),
            ("Tape measure 8m", "Hand tools", tools, "each", 58, 109, 40, 100),
            ("Adjustable spanner 250mm", "Hand tools", tools, "each", 112, 199, 20, 60),
            ("Safety helmet", "Safety", safety, "each", 64, 119, 40, 120),
            ("Safety goggles", "Safety", safety, "each", 29, 59, 60, 200),
            ("Leather work gloves", "Safety", safety, "pair", 41, 79, 80, 240),
            ("High-visibility vest", "Safety", safety, "each", 35, 69, 50, 150),
            ("First aid kit", "Safety", safety, "each", 215, 379, 12, 30),
            ("Safety boots", "Safety", safety, "pair", 395, 649, 20, 50),
            ("Extension lead 10m", "Electrical", electric, "each", 118, 209, 25, 70),
            ("LED floodlight 50W", "Electrical", electric, "each", 189, 329, 20, 60),
            ("Cable ties, pack of 100", "Electrical", electric, "pack", 18, 39, 80, 300),
            ("Insulation tape", "Electrical", electric, "roll", 7.50m, 16.90m, 120, 400),
            ("Rechargeable work light", "Electrical", electric, "each", 265, 449, 15, 40),
            ("Double-wall box, medium", "Packaging", packing, "each", 9.80m, 18.50m, 250, 1000),
            ("Packing tape 48mm", "Packaging", packing, "roll", 13.20m, 26, 120, 400),
            ("Bubble wrap 50m", "Packaging", packing, "roll", 168, 289, 15, 40),
            ("Pallet wrap 500mm", "Packaging", packing, "roll", 84, 149, 30, 90),
            ("Padlock 50mm", "Security", tools, "each", 74, 139, 30, 80),
        ];
        var counters = new Dictionary<string, int>();
        foreach (var p in products)
        {
            var prefix = p.Category.Replace(" ", "")[..3].ToUpperInvariant();
            counters[prefix] = counters.GetValueOrDefault(prefix) + 1;
            db.Products.Add(new Product
            {
                Sku = $"{prefix}-{counters[prefix]:000}", Name = p.Name, Category = p.Category, Unit = p.Unit, PreferredSupplier = p.Supplier,
                AverageCost = p.Cost, SalePrice = p.Price, TaxRate = 15, ReorderLevel = p.Level * 3 / 2, ReorderQuantity = p.Quantity,
            });
        }
        await db.SaveChangesAsync();

        foreach (var product in await db.Products.ToListAsync())
        {
            stock.Move(await stock.LevelAsync(product.Id, johannesburg.Id), product.ReorderLevel + product.ReorderQuantity, MovementType.Opening, product.AverageCost);
            stock.Move(await stock.LevelAsync(product.Id, capeTown.Id), product.ReorderQuantity / 2, MovementType.Opening, product.AverageCost);
        }
        await db.SaveChangesAsync();
        return [johannesburg.Id, capeTown.Id];
    }

    private static string Slug(string name) => new([.. name.ToLowerInvariant().Where(char.IsAsciiLetter)]);

    private async Task SellAsync(DateOnly day, int[] warehouses)
    {
        SetTime(day, 10, Users[2].Name);
        // Business grows a little over the half year.
        var progress = 1 - (today.DayNumber - day.DayNumber) / (double)Days;
        var count = random.NextDouble() < 0.35 + 0.35 * progress ? 2 : 1;
        var customers = await db.Customers.OrderBy(c => c.Id).Select(c => c.Id).ToListAsync();
        var products = await db.Products.AsNoTracking().OrderBy(p => p.Id).ToListAsync();

        for (var i = 0; i < count; i++)
        {
            var warehouse = warehouses[random.Next(4) == 0 ? 1 : 0];
            var available = await db.StockLevels.AsNoTracking().Where(l => l.WarehouseId == warehouse).ToDictionaryAsync(l => l.ProductId, l => l.OnHand - l.Reserved);
            var lines = random.GetItems(products.ToArray(), random.Next(2, 6)).DistinctBy(p => p.Id).Select(p => new OrderLineInput
            {
                ProductId = p.Id,
                // The rep offers what is there, except on the last days, which leaves a few orders waiting for stock.
                Quantity = Math.Min(Math.Max(1, p.ReorderQuantity * random.Next(8, 30) / 100), day < today.AddDays(-3) ? available[p.Id] : int.MaxValue),
                Price = p.SalePrice,
                DiscountPercent = random.Next(5) == 0 ? 5 : 0,
            }).Where(l => l.Quantity > 0).ToList();
            if (lines.Count == 0) continue;
            var order = await sales.SaveDraftAsync(new SalesOrderInput
            {
                CustomerId = customers[random.Next(customers.Count)],
                WarehouseId = warehouse,
                RequiredDate = day.AddDays(random.Next(2, 8)),
                CustomerReference = random.Next(3) == 0 ? $"PO {random.Next(1000, 9999)}" : null,
                Lines = lines,
            });
            if (day == today) continue; // Today's orders are still drafts.
            try
            {
                await sales.ConfirmAsync(order.Id);
            }
            catch (BusinessRuleException) when (day < today.AddDays(-7))
            {
                await sales.CancelAsync(order.Id);
            }
            catch (BusinessRuleException)
            {
                // A recent order that waits for stock or approval stays a draft.
            }
        }
    }

    private async Task ShipAsync(DateOnly day)
    {
        SetTime(day, 9, Users[3].Name);
        var due = day.AddDays(-1);
        var ready = await db.SalesOrders.Where(o => o.Status == SalesOrderStatus.Confirmed && o.OrderDate <= due).OrderBy(o => o.Id).Select(o => o.Id).ToListAsync();
        // The latest ones are left for the visitor to try.
        if (day >= today.AddDays(-1)) ready = [];
        foreach (var id in ready) await sales.FulfilAsync(id);
    }

    private async Task ReorderAsync(DateOnly day, int warehouse)
    {
        SetTime(day, 14, Users[1].Name);
        var products = (await reorder.RowsAsync()).Where(r => r.Suggested > 0).Select(r => r.Product.Id).ToList();
        if (products.Count == 0) return;
        foreach (var order in await reorder.CreateDraftsAsync(products, warehouse)) await purchasing.PlaceAsync(order.Id);
    }

    private async Task ReceiveAsync(DateOnly day)
    {
        SetTime(day, 8, Users[3].Name);
        var due = await db.PurchaseOrders.AsNoTracking().Include(o => o.Lines)
            .Where(o => (o.Status == PurchaseOrderStatus.Ordered || o.Status == PurchaseOrderStatus.PartlyReceived) && o.ExpectedDate <= day)
            .OrderBy(o => o.Id).ToListAsync();
        foreach (var order in due)
        {
            // Now and then a delivery comes in two parts.
            var partly = order.Status == PurchaseOrderStatus.Ordered && random.Next(5) == 0;
            await purchasing.ReceiveAsync(new ReceiveInput
            {
                Id = order.Id, RowVersion = order.RowVersion, DeliveryNote = $"DN {random.Next(10_000, 99_999)}",
                Quantities = order.Lines.ToDictionary(l => l.Id, l => (int?)(partly ? (l.Outstanding + 1) / 2 : l.Outstanding)),
            });
        }
    }

    private async Task CollectPaymentsAsync(DateOnly day)
    {
        SetTime(day, 15, Users[1].Name);
        var open = await db.Invoices.AsNoTracking().Where(i => !i.IsVoid && i.AmountPaid < i.Total && i.DueDate <= day.AddDays(3)).OrderBy(i => i.Id).ToListAsync();
        // Most customers pay around the due date, some keep you waiting.
        foreach (var invoice in open.Where(_ => random.Next(100) < 12))
        {
            var partly = invoice.AmountPaid == 0 && random.Next(8) == 0;
            await invoices.AddPaymentAsync(new PaymentInput
            {
                InvoiceId = invoice.Id, RowVersion = invoice.RowVersion, Date = day, Method = PaymentMethod.BankTransfer,
                Amount = partly ? OrderMath.Round(invoice.Total / 2) : invoice.Balance, Reference = invoice.Number,
            });
        }
    }

    private async Task PayExpensesAsync(DateOnly day)
    {
        (int Day, ExpenseCategory Category, string Description, decimal Amount, PaymentMethod Method)[] monthly =
        [
            (1, ExpenseCategory.Rent, "Warehouse rent", 18_500, PaymentMethod.DebitOrder),
            (3, ExpenseCategory.Insurance, "Business insurance", 2_150, PaymentMethod.DebitOrder),
            (5, ExpenseCategory.Software, "Email and accounting software", 1_290, PaymentMethod.Card),
            (12, ExpenseCategory.Utilities, "Electricity and water", 3_900 + random.Next(-400, 900), PaymentMethod.BankTransfer),
            (18, ExpenseCategory.Transport, "Courier account", 6_200 + random.Next(-900, 1_800), PaymentMethod.BankTransfer),
            (25, ExpenseCategory.Salaries, "Salaries", 46_000, PaymentMethod.BankTransfer),
            (28, ExpenseCategory.BankCharges, "Bank charges", 380 + random.Next(120), PaymentMethod.DebitOrder),
        ];
        db.ChangeTracker.Clear();
        SetTime(day, 16, Users[1].Name);
        foreach (var e in monthly.Where(e => e.Day == day.Day))
            db.Expenses.Add(new Expense { Date = day, Category = e.Category, Description = e.Description, Amount = e.Amount, Method = e.Method });
        if (day.Day == 9 && random.Next(2) == 0)
            db.Expenses.Add(new Expense { Date = day, Category = ExpenseCategory.Marketing, Description = "Online advertising", Amount = 2_400, Method = PaymentMethod.Card });
        if (day.Day == 21 && random.Next(3) == 0)
            db.Expenses.Add(new Expense { Date = day, Category = ExpenseCategory.Maintenance, Description = "Forklift service", Amount = 3_150, Method = PaymentMethod.BankTransfer });
        await db.SaveChangesAsync();
    }

    private async Task RemoveDamagedAsync(DateOnly day)
    {
        SetTime(day, 13, Users[3].Name);
        var levels = await db.StockLevels.AsNoTracking().OrderBy(l => l.Id).ToListAsync();
        var damaged = levels.Where(l => l.OnHand - l.Reserved > 5).ElementAt(random.Next(10));
        await stock.AdjustAsync(new StockAdjustmentInput
        {
            ProductId = damaged.ProductId, WarehouseId = damaged.WarehouseId, Mode = AdjustmentMode.Remove, Quantity = random.Next(1, 4), Reason = "Damaged",
        });
    }

    /// <summary>Suppliers deliver to Johannesburg, so a van tops up whichever warehouse runs low from the other one.</summary>
    private async Task BalanceWarehousesAsync(DateOnly day)
    {
        SetTime(day, 13, Users[3].Name);
        var levels = await db.StockLevels.AsNoTracking().Include(l => l.Product).ToListAsync();
        foreach (var pair in levels.GroupBy(l => l.ProductId).OrderBy(g => g.Key))
        {
            var low = pair.MinBy(l => l.Available)!;
            var high = pair.MaxBy(l => l.Available)!;
            var quantity = (high.Available - low.Available) / 2;
            if (low.Available >= low.Product.ReorderQuantity * 3 / 10 || quantity < 3) continue;
            await stock.TransferAsync(new StockTransferInput
            {
                ProductId = pair.Key, FromWarehouseId = high.WarehouseId, ToWarehouseId = low.WarehouseId, Quantity = quantity,
            });
        }
    }

    private class DemoClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; }
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private class DemoUser : ICurrentUser
    {
        public string? Id => null;
        public string Name { get; set; } = "";
        public bool IsManager => false; // Keeps the demo customers within their credit limits.
        public bool CanSell => true;
        public bool CanHandleStock => true;
    }
}
