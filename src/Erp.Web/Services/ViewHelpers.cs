using Erp.Web.Domain;
using Erp.Web.Models;
using Microsoft.AspNetCore.Html;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;

namespace Erp.Web.Services;

public static class ViewHelpers
{
    /// <summary>The current address with one query value replaced, for paging and sorting links.</summary>
    public static string With(this HttpRequest request, string key, string value)
    {
        var query = request.Query.Where(q => !string.Equals(q.Key, key, StringComparison.OrdinalIgnoreCase))
            .ToDictionary(q => q.Key, q => (string?)q.Value.ToString());
        query[key] = value;
        return QueryHelpers.AddQueryString(request.PathBase + request.Path, query);
    }

    /// <summary>A column heading that sorts, and reverses the order when clicked again.</summary>
    public static IHtmlContent SortLink(this IHtmlHelper html, string text, string key, string defaultSort)
    {
        var request = html.ViewContext.HttpContext.Request;
        var current = request.Query["sort"].FirstOrDefault() is { Length: > 0 } s ? s : defaultSort;
        var link = new TagBuilder("a");
        link.Attributes["href"] = request.With("sort", current == key ? "-" + key : key);
        link.InnerHtml.Append(text + (current == key ? " ↑" : current == "-" + key ? " ↓" : ""));
        return link;
    }

    public static SelectList Options(this ViewDataDictionary viewData, string key) =>
        new((IEnumerable<Option>)viewData[key]!, nameof(Option.Value), nameof(Option.Text));

    /// <summary>A round number at or above the largest value, for the top of a chart axis.</summary>
    public static decimal AxisTop(decimal max)
    {
        if (max <= 0) return 1;
        var magnitude = (decimal)Math.Pow(10, Math.Floor(Math.Log10((double)max)));
        foreach (var step in new[] { 1m, 1.2m, 1.6m, 2m, 3m, 4m, 5m, 6m, 8m })
            if (max <= step * magnitude) return step * magnitude;
        return 10 * magnitude;
    }

    public static string BadgeClass(this Enum status) => status switch
    {
        SalesOrderStatus.Fulfilled or PurchaseOrderStatus.Received or InvoiceStatus.Paid => "badge good",
        SalesOrderStatus.Draft or SalesOrderStatus.Cancelled or PurchaseOrderStatus.Draft or PurchaseOrderStatus.Cancelled
            or InvoiceStatus.Void => "badge quiet",
        PurchaseOrderStatus.PartlyReceived or PurchaseOrderStatus.ClosedShort or InvoiceStatus.PartlyPaid => "badge warn",
        _ => "badge",
    };
}

/// <summary>The number of products to reorder, next to "Reorder" in the menu.</summary>
public class LowStockBadge(ReorderService reorder) : ViewComponent
{
    public async Task<IViewComponentResult> InvokeAsync() => View(await reorder.LowStock().CountAsync());
}
