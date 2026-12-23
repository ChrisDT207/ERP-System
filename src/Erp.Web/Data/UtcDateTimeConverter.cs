using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Erp.Web.Data;

/// <summary>SQL Server's datetime2 has no time zone, so mark every value read back as the UTC it was saved as.</summary>
public class UtcDateTimeConverter() : ValueConverter<DateTime, DateTime>(
    value => value,
    value => DateTime.SpecifyKind(value, DateTimeKind.Utc));
