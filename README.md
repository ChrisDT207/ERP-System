# ERP: Enterprise Resource Planning System

Stock, purchasing, sales and finance in one web app, made for a small distributor or retailer.
Built with C#, ASP.NET Core MVC (.NET 10), Entity Framework Core and SQL Server, with hand-written HTML, CSS and JavaScript.

**What makes it an ERP:** fulfilling a sales order is a single database transaction. Stock goes down, the reservation ends, every movement is recorded, the cost of the goods is fixed for the profit report, and the invoice is created. If any step fails, none of it happened.

## Features

- **Inventory** in several warehouses: on hand, reserved and available, with adjustments and transfers.
- **Stock history** that is never edited. It always adds up to the stock on hand.
- **Low-stock alerts** and a reorder list that turns into draft purchase orders, one per supplier.
- **Purchase orders** with partial deliveries, which update the moving average cost.
- **Sales orders**: Draft → Confirmed (stock is reserved) → Fulfilled (stock leaves, the invoice appears). Managers can reverse a fulfilment when goods come back.
- **Customers** with payment terms and credit limits. **Invoices** with part payments, overdue status and a print layout.
- **Expenses and reports**: profit and loss per month, best sellers, biggest customers, what customers owe, stock value, CSV export.
- **Roles and an audit log** with who changed what, from which value to which.

## Run it

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download) and SQL Server LocalDB, which comes with Visual Studio.

```
dotnet run --project src/Erp.Web
```

Open <http://localhost:5180>. On Windows you can instead run `build-exe.cmd` once and then double-click `ERP.exe`, which starts the app and opens the browser. What it creates (`ERP.exe` and the `app` folder) stays out of Git; build them again after changing the code.

The first start takes about half a minute: it creates the database and plays half a year of an invented business into it.

| Email | Role |
|---|---|
| `admin@demo.test` | Admin |
| `manager@demo.test` | Manager |
| `sales@demo.test` | Sales |
| `warehouse@demo.test` | Warehouse |

The password for each is `demo-password-1`. To start again with fresh data:

```
dotnet tool restore
dotnet ef database drop --project src/Erp.Web
```

## Who can do what

| | Sales | Warehouse | Manager | Admin |
|---|:-:|:-:|:-:|:-:|
| See products, stock history and sales orders | ✓ | ✓ | ✓ | ✓ |
| Customers, invoices; create, confirm and cancel sales orders | ✓ | | ✓ | ✓ |
| Fulfil orders, receive deliveries, adjust and transfer stock | | ✓ | ✓ | ✓ |
| Products, suppliers, purchase orders, payments, credit limits | | | ✓ | ✓ |
| Costs, profit, expenses, reports, export | | | ✓ | ✓ |
| Users and audit log | | | | ✓ |

## How it stays consistent

- **One transaction per operation.** `UnitOfWork` wraps every business operation; the audit rows are saved in the same transaction.
- **Locks in a fixed order.** An operation locks the order, then the customer, products, invoice and number sequence. Two people can't promise or ship the same stock, and operations wait for each other instead of deadlocking.
- **Rules live in the services**, and the database repeats the vital ones as constraints: reserved stock can't exceed stock on hand, and an invoice can't be overpaid.
- **Double clicks and stale pages are caught.** Deliveries, payments and edits carry the version of the record they were opened with.
- **Invoice numbers have no gaps**, because a rollback also returns the number.
- **Profit uses the cost at the time of sale**, so a later purchase at another price doesn't change past months.

## Tests

```
dotnet test
```

The tests run the real app against a temporary SQL Server database, which they delete afterwards. They cover simultaneous fulfilment and reservation, rollback after a failure halfway, average cost, credit limits, report figures, and every page for every role. To use another server than LocalDB, set `ERP_TEST_SERVER` to its connection string.

## How it is organised

```
src/Erp.Web
  Domain/       Entities, enums and roles
  Data/         DbContext (with the audit log and locking), migrations, demo data
  Services/     Business rules: stock, sales, purchasing, invoices, reorder, reports
  Controllers/  One per area
  Models/       Form input and view models
  Views/        Razor pages
  wwwroot/      CSS and JavaScript, no frameworks
src/Erp.Launcher  The double-click starter, ERP.exe
tests/Erp.Tests
```

## Settings

In `appsettings.json`, or as environment variables such as `Erp__CurrencySymbol`.

| Setting | Meaning |
|---|---|
| `ConnectionStrings:Erp` | The SQL Server database |
| `Erp:CompanyName`, `CompanyAddress`, `CompanyTaxNumber` | Shown on invoices |
| `Erp:CurrencySymbol`, `TaxName`, `DefaultTaxRate` | `R`, `VAT` and 15 by default |
| `Erp:TimeZone` | For example `Africa/Johannesburg`; empty uses the server's |
| `Erp:MigrateOnStartup` | Update the database at startup; on in development |
| `Erp:SeedDemoData` | Demo users and business; on in development, refused in production |
| `Erp:BootstrapAdmin:Email` and `:Password` | Creates the first admin when there are no users |

For production, set the connection string and the bootstrap admin as environment variables (never in a committed file), run `dotnet ef database update --project src/Erp.Web`, and serve the app over HTTPS. The admin must choose a new password at first sign-in.

## Ideas for later

- Ship an order in parts, with back-orders for the rest.
- Return part of an order, with a credit note.
- Reorder levels per warehouse.
- Barcode scanning for receiving and counting.
