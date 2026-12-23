using System.ComponentModel.DataAnnotations;
using System.Reflection;

namespace Erp.Web.Services;

public static class EnumLabels
{
    /// <summary>The [Display] name of an enum value, or the value's own name.</summary>
    public static string Label(this Enum value) =>
        value.GetType().GetField(value.ToString())?.GetCustomAttribute<DisplayAttribute>()?.Name ?? value.ToString();
}
