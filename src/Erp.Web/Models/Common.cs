using Microsoft.EntityFrameworkCore;

namespace Erp.Web.Models;

public interface IPaged
{
    int Page { get; }
    int PageCount { get; }
    int Total { get; }
}

public record PagedList<T>(IReadOnlyList<T> Items, int Page, int PageCount, int Total) : IPaged;

public static class Paging
{
    public const int PageSize = 25;

    public static async Task<PagedList<T>> ToPagedListAsync<T>(this IQueryable<T> query, int page)
    {
        var total = await query.CountAsync();
        var pageCount = Math.Max(1, (int)Math.Ceiling(total / (double)PageSize));
        page = Math.Clamp(page, 1, pageCount);
        var items = await query.Skip((page - 1) * PageSize).Take(PageSize).ToListAsync();
        return new PagedList<T>(items, page, pageCount, total);
    }
}

public record Option(string Value, string Text);

/// <summary>One bar or column of a chart. <paramref name="Detail"/> is the tooltip.</summary>
public record ChartPoint(string Label, decimal Value, string ValueText, string Detail);
