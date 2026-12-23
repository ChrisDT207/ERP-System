using System.Globalization;
using Microsoft.Extensions.Options;

namespace Erp.Web.Services;

public class ErpOptions
{
    // Shown at the top of invoices.
    public string CompanyName { get; set; } = "My Company";
    public string CompanyAddress { get; set; } = "";
    public string CompanyTaxNumber { get; set; } = "";

    public string CurrencySymbol { get; set; } = "R";
    public string TaxName { get; set; } = "VAT";

    /// <summary>Suggested for new products, in percent.</summary>
    public decimal DefaultTaxRate { get; set; } = 15;

    /// <summary>IANA or Windows id, e.g. "Europe/London". Empty means the server's own time zone.</summary>
    public string TimeZone { get; set; } = "";

    /// <summary>Creates or updates the database when the app starts. Handy in development; use a deploy step in production.</summary>
    public bool MigrateOnStartup { get; set; }

    /// <summary>Fills an empty database with sample users, products and orders. Never turn this on in production.</summary>
    public bool SeedDemoData { get; set; }
    public BootstrapAdminOptions BootstrapAdmin { get; set; } = new();
}

/// <summary>Creates the first admin on an empty database. Set through user secrets or environment variables.</summary>
public class BootstrapAdminOptions
{
    public string? Email { get; set; }
    public string? Password { get; set; }
}

/// <summary>Formats money and converts between stored UTC and the business's time zone.</summary>
public class Display(IOptions<ErpOptions> options, TimeProvider clock)
{
    private readonly string symbol = options.Value.CurrencySymbol;
    private readonly TimeZoneInfo zone = string.IsNullOrWhiteSpace(options.Value.TimeZone)
        ? TimeZoneInfo.Local
        : TimeZoneInfo.FindSystemTimeZoneById(options.Value.TimeZone);

    public DateTime NowUtc => clock.GetUtcNow().UtcDateTime;
    public DateOnly Today => DateOnly.FromDateTime(ToLocal(NowUtc));

    public DateTime ToLocal(DateTime utc) =>
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), zone);

    public DateTime ToUtc(DateTime local)
    {
        local = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        // A time skipped when the clocks go forward does not exist; move it past the gap.
        if (zone.IsInvalidTime(local)) local = local.AddHours(1);
        return TimeZoneInfo.ConvertTimeToUtc(local, zone);
    }

    /// <summary>The UTC moment at which a local calendar day starts.</summary>
    public DateTime StartOfDayUtc(DateOnly day) => ToUtc(day.ToDateTime(TimeOnly.MinValue));

    public string Money(decimal value) =>
        (value < 0 ? "-" : "") + symbol + Math.Abs(value).ToString(value % 1 == 0 ? "N0" : "N2", CultureInfo.InvariantCulture);

    /// <summary>Short form for tiles and axes: R950, R12.9K, R4.2M.</summary>
    public string MoneyShort(decimal value) => (value < 0 ? "-" : "") + symbol + Math.Abs(value) switch
    {
        >= 999_950 => (Math.Abs(value) / 1_000_000).ToString("0.#", CultureInfo.InvariantCulture) + "M",
        >= 1_000 => (Math.Abs(value) / 1_000).ToString("0.#", CultureInfo.InvariantCulture) + "K",
        _ => Math.Abs(value).ToString("0", CultureInfo.InvariantCulture),
    };

    /// <summary>With cents always shown, for documents and columns of amounts.</summary>
    public string Amount(decimal value) =>
        (value < 0 ? "-" : "") + symbol + Math.Abs(value).ToString("N2", CultureInfo.InvariantCulture);

    public string TaxName => options.Value.TaxName;

    public string Date(DateOnly? date) => date?.ToString("d MMM yyyy", CultureInfo.InvariantCulture) ?? "–";
    public string Date(DateTime? utc) => utc is { } u ? Date(DateOnly.FromDateTime(ToLocal(u))) : "–";
    public string DateAndTime(DateTime? utc) =>
        utc is { } u ? ToLocal(u).ToString("d MMM yyyy, HH:mm", CultureInfo.InvariantCulture) : "–";
}
