using Erp.Web.Domain;
using Erp.Web.Services;

namespace Erp.Web.Models;

public record ProductRow(Product Product, int OnHand, int Reserved)
{
    public int Available => OnHand - Reserved;
    public bool IsLow => Product.IsActive && Product.ReorderLevel > 0 && Available <= Product.ReorderLevel;
}

public record ProductDetails(Product Product, IReadOnlyList<StockLevel> Levels, int Incoming, IReadOnlyList<StockMovement> Movements);

/// <summary>A product in the line editor's drop-down. <paramref name="Price"/> is the cost on purchase orders.</summary>
public record ProductChoice(int Id, string Text, decimal Price, decimal TaxRate, string StockJson);

public record LineEditor(IReadOnlyList<OrderLineInput> Lines, bool IsPurchase);

public record SalesOrderDetails(SalesOrder Order, IReadOnlyDictionary<int, int> AvailableByProduct, IReadOnlyList<AuditEntry> History);

public record PurchaseOrderDetails(PurchaseOrder Order, IReadOnlyList<StockMovement> Deliveries, IReadOnlyList<AuditEntry> History);

public record CustomerDetails(Customer Customer, decimal CreditUsed, decimal Owed, IReadOnlyList<SalesOrder> Orders, IReadOnlyList<Invoice> Invoices);

public record SupplierDetails(Supplier Supplier, IReadOnlyList<PurchaseOrder> Orders, IReadOnlyList<Product> Products);

public record Dashboard(
    IReadOnlyList<SalesOrder> ToShip, int ToShipCount,
    IReadOnlyList<PurchaseOrder> ToReceive, int ToReceiveCount,
    IReadOnlyList<ReorderRow> LowStock, int LowStockCount,
    IReadOnlyList<StockMovement> Movements,
    ManagerFigures? Figures);

public record ManagerFigures(MonthResult ThisMonth, decimal LastMonthToDate, Receivables Receivables, decimal StockValue, IReadOnlyList<MonthResult> Months);

public record ReportPage(
    DateOnly From, DateOnly To, IReadOnlyList<MonthResult> Months,
    IReadOnlyList<(ExpenseCategory Category, decimal Amount)> Expenses,
    IReadOnlyList<RankedRow> Products, IReadOnlyList<RankedRow> Customers,
    IReadOnlyList<StockValue> Stock, Receivables Receivables)
{
    public MonthResult Total => new(From, Months.Sum(m => m.Revenue), Months.Sum(m => m.CostOfGoods), Months.Sum(m => m.Expenses));
}

public record SearchResults(
    string Query, IReadOnlyList<Product> Products, IReadOnlyList<Customer> Customers, IReadOnlyList<Supplier> Suppliers,
    IReadOnlyList<SalesOrder> Orders, IReadOnlyList<PurchaseOrder> Purchases, IReadOnlyList<Invoice> Invoices)
{
    public bool IsEmpty => Products.Count + Customers.Count + Suppliers.Count + Orders.Count + Purchases.Count + Invoices.Count == 0;
}
