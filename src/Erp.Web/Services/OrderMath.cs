using Erp.Web.Models;

namespace Erp.Web.Services;

public static class OrderMath
{
    public static decimal Round(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);

    /// <summary>Net and tax of one line. Each line is rounded, so the lines on an invoice add up to its total.</summary>
    public static (decimal Net, decimal Tax) Line(int quantity, decimal price, decimal discountPercent, decimal taxRate)
    {
        var net = Round(quantity * price * (1 - discountPercent / 100));
        return (net, Round(net * taxRate / 100));
    }

    /// <summary>Drops the empty rows of the form and checks the rest.</summary>
    public static List<OrderLineInput> Clean(IEnumerable<OrderLineInput> lines)
    {
        var used = lines.Where(l => l.ProductId is > 0).ToList();
        if (used.Count == 0) throw new BusinessRuleException("Add at least one product.");
        if (used.Any(l => l.Quantity is null or < 1)) throw new BusinessRuleException("Enter a quantity of 1 or more on every line.");
        if (used.Any(l => l.Price is null)) throw new BusinessRuleException("Enter a price on every line.");
        if (used.GroupBy(l => l.ProductId).Any(g => g.Count() > 1))
            throw new BusinessRuleException("A product appears twice. Put the whole quantity on one line.");
        return used;
    }
}
