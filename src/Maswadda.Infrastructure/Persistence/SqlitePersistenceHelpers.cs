using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Maswadda.Infrastructure.Persistence;

internal static class SqlitePersistenceHelpers
{
    public static string FormatTimestamp(DateTimeOffset value) =>
        value.ToString("O", CultureInfo.InvariantCulture);

    public static DateTimeOffset ParseTimestamp(string value) =>
        DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

    public static object ToDbValue(string? value) =>
        value is null ? DBNull.Value : value;

    public static object ToDbValue<T>(T? value) where T : struct =>
        value.HasValue ? value.Value : DBNull.Value;

    public static string? ReadNullableString(SqliteDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);

    public static long? ReadNullableInt64(SqliteDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetInt64(ordinal);
}
