using System.Data.Common;
using Maswadda.Application.Calendar;
using Maswadda.Application.Databases;

namespace Maswadda.Infrastructure.Databases;

/// <summary>Turns rows of (schema,) table, is view, column, type into tables with their columns.</summary>
internal static class TableListReader
{
    private const int MaxName = 200;

    public static async Task<IReadOnlyList<DatabaseTable>> ReadAsync(DbDataReader rows, bool hasSchema, CancellationToken ct)
    {
        await using DbDataReader reader = rows;
        List<DatabaseTable> tables = [];
        List<DatabaseColumn> columns = [];
        int at = hasSchema ? 1 : 0;
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            string schema = hasSchema ? reader.GetString(0) : string.Empty;
            string name = reader.GetString(at);
            if (tables.Count == 0 || tables[^1].Name != name || tables[^1].Schema != schema)
            {
                columns = [];
                tables.Add(new DatabaseTable(schema, name, Convert.ToInt32(reader.GetValue(at + 1), System.Globalization.CultureInfo.InvariantCulture) != 0, columns));
            }

            if (!reader.IsDBNull(at + 2))
            {
                columns.Add(new DatabaseColumn(OutsideText.Clean(reader.GetString(at + 2), MaxName), reader.IsDBNull(at + 3) ? string.Empty : OutsideText.Clean(reader.GetString(at + 3), MaxName)));
            }
        }

        return tables;
    }
}
