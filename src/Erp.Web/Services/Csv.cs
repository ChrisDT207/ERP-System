using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Erp.Web.Services;

public static partial class Csv
{
    public static byte[] Write(IEnumerable<string> headers, IEnumerable<object?[]> rows)
    {
        var text = new StringBuilder();
        AppendRow(text, headers);
        foreach (var row in rows) AppendRow(text, row);
        // The byte-order mark makes Excel read the file as UTF-8.
        return [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(text.ToString())];
    }

    private static void AppendRow(StringBuilder text, IEnumerable<object?> cells) =>
        text.AppendJoin(',', cells.Select(Cell)).Append("\r\n");

    private static string Cell(object? value)
    {
        var text = value switch
        {
            null => "",
            string s => Defuse(s),
            DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            DateTime d => d.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
            IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString() ?? "",
        };
        return text.AsSpan().IndexOfAny(",\"\r\n") >= 0 ? $"\"{text.Replace("\"", "\"\"")}\"" : text;
    }

    /// <summary>
    /// Excel runs cells that start with these characters as formulas, so customer-supplied text
    /// could execute on the reader's machine. A leading apostrophe keeps it as text.
    /// </summary>
    private static string Defuse(string text) =>
        text.Length > 0 && "=+-@\t\r".Contains(text[0]) && !PhoneNumber().IsMatch(text) ? "'" + text : text;

    [GeneratedRegex(@"^\+[\d ()-]+$")]
    private static partial Regex PhoneNumber();
}
