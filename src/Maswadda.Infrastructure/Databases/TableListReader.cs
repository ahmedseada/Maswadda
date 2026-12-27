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

    /// <summary>
    /// Adds the keys to the tables: rows of (schema,) table, column, and for a link the table and column it points at, with
    /// the schema first when there are schemas; for a primary key these are null.
    /// </summary>
    public static async Task<IReadOnlyList<DatabaseTable>> WithKeysAsync(IReadOnlyList<DatabaseTable> tables, DbDataReader rows, bool hasSchema, CancellationToken ct)
    {
        await using DbDataReader reader = rows;
        var keys = new Dictionary<(string Schema, string Name), (List<string> Primary, List<DatabaseLink> Links)>();
        int at = hasSchema ? 1 : 0;
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            (string, string) table = (hasSchema ? reader.GetString(0) : string.Empty, reader.GetString(at));
            if (!keys.TryGetValue(table, out (List<string> Primary, List<DatabaseLink> Links) found))
            {
                keys[table] = found = ([], []);
            }

            string column = OutsideText.Clean(reader.GetString(at + 1), MaxName);
            int target = at + 2 + at; // the schema of the target stands before it
            if (reader.IsDBNull(target))
            {
                found.Primary.Add(column);
            }
            else
            {
                found.Links.Add(new DatabaseLink(column, hasSchema ? reader.GetString(at + 2) : string.Empty, reader.GetString(target), reader.IsDBNull(target + 1) ? string.Empty : OutsideText.Clean(reader.GetString(target + 1), MaxName)));
            }
        }

        return [.. tables.Select(t => keys.TryGetValue((t.Schema, t.Name), out (List<string> Primary, List<DatabaseLink> Links) found) ? t with { PrimaryKey = found.Primary, Links = found.Links } : t)];
    }
}
