using Erp.Web.Domain;

namespace Erp.Web.Services;

/// <summary>One definition of what a text search looks at, shared by the lists and the global search.</summary>
public static class SearchExtensions
{
    public static IQueryable<Product> Search(this IQueryable<Product> products, string? q) =>
        string.IsNullOrWhiteSpace(q) ? products : products.Where(p => p.Sku.Contains(q) || p.Name.Contains(q) || p.Category!.Contains(q));

    public static IQueryable<T> Search<T>(this IQueryable<T> partners, string? q) where T : Partner =>
        string.IsNullOrWhiteSpace(q) ? partners : partners.Where(p =>
            p.Name.Contains(q) || p.ContactName!.Contains(q) || p.Email!.Contains(q) || p.Phone!.Contains(q));

    public static IQueryable<SalesOrder> Search(this IQueryable<SalesOrder> orders, string? q) =>
        string.IsNullOrWhiteSpace(q) ? orders : orders.Where(o =>
            o.Number.Contains(q) || o.Customer.Name.Contains(q) || o.CustomerReference!.Contains(q));

    public static IQueryable<PurchaseOrder> Search(this IQueryable<PurchaseOrder> orders, string? q) =>
        string.IsNullOrWhiteSpace(q) ? orders : orders.Where(o => o.Number.Contains(q) || o.Supplier.Name.Contains(q));

    public static IQueryable<Invoice> Search(this IQueryable<Invoice> invoices, string? q) =>
        string.IsNullOrWhiteSpace(q) ? invoices : invoices.Where(i =>
            i.Number.Contains(q) || i.BillToName.Contains(q) || i.SalesOrder.Number.Contains(q));
}
