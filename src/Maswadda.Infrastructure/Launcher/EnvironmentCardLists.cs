using Maswadda.Application.Elements;
using Maswadda.Domain.Enums;
using Maswadda.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;

namespace Maswadda.Infrastructure.Launcher;

/// <summary>
/// Once: an Environment card from before cards had their own lists showed all services, so what was added to a new card appeared
/// on it too. It gets a list of its own with the services it showed, without those that are in the own list of another card.
/// "All services" can still be chosen on a card after this.
/// </summary>
internal static class EnvironmentCardLists
{
    // A set key, not a sequence, like 328.
    public const int MigrationVersion = 331;

    public static async Task ApplyAsync(SqliteConnection connection, CancellationToken ct)
    {
        await using SqliteTransaction tx = (SqliteTransaction)await connection.BeginTransactionAsync(ct);
        List<string[]> cards = await ReadAsync("SELECT id, title, coalesce(text_content, '') FROM canvas_items WHERE item_type = @0 ORDER BY created_at, id;", (int)CanvasItemType.Environment);
        List<string[]> places = await ReadAsync("SELECT environment_id, app_id FROM launcher_environment_apps;");
        List<string> services = [.. (await ReadAsync("SELECT id FROM launcher_apps ORDER BY sort_order, id;")).Select(r => r[0])];
        HashSet<string> names = new((await ReadAsync("SELECT name FROM launcher_environments;")).Select(r => r[0]), StringComparer.OrdinalIgnoreCase);
        int order = int.Parse((await ReadAsync("SELECT coalesce(max(sort_order), -1) FROM launcher_environments;"))[0][0], System.Globalization.CultureInfo.InvariantCulture);

        HashSet<Guid> ownLists = [.. cards.Select(c => EnvironmentElementCore.Load(c[2]).Data).Where(d => d.Own).Select(d => d.EnvironmentId).OfType<Guid>()];
        HashSet<string> ofOthers = new(places.Where(p => Guid.TryParse(p[0], out Guid id) && ownLists.Contains(id)).Select(p => p[1]), StringComparer.OrdinalIgnoreCase);
        List<string> shown = [.. services.Where(s => !ofOthers.Contains(s))];
        if (shown.Count == 0)
        {
            shown = services; // no service is only this card's, and a card that had some must not be empty now
        }

        foreach (string[] card in cards)
        {
            EnvironmentElementCore core = EnvironmentElementCore.Load(card[2]);
            if (core.Data.Own || core.Data.EnvironmentId is not null)
            {
                continue;
            }

            Guid? list = shown.Count == 0 ? null : Guid.NewGuid();
            if (list is { } made)
            {
                string wanted = string.IsNullOrWhiteSpace(card[1]) ? "Environment" : card[1].Trim();
                string name = Enumerable.Range(1, names.Count + 1).Select(n => n == 1 ? wanted : $"{wanted} {n}").First(names.Add);
                await RunAsync("INSERT INTO launcher_environments (id, name, sort_order) VALUES (@0, @1, @2);", made.ToString(), name, ++order);
                for (int i = 0; i < shown.Count; i++)
                {
                    await RunAsync("INSERT INTO launcher_environment_apps (environment_id, app_id, sort_order) VALUES (@0, @1, @2);", made.ToString(), shown[i], i);
                }
            }

            core.SetOwn(list);
            await RunAsync("UPDATE canvas_items SET text_content = @1 WHERE id = @0;", card[0], core.Save());
        }

        await RunAsync(
            "INSERT OR IGNORE INTO schema_migrations (version, applied_at, description) VALUES (@0, @1, 'Give every Environment card a list of its own');",
            MigrationVersion, SqlitePersistenceHelpers.FormatTimestamp(DateTimeOffset.UtcNow));
        await tx.CommitAsync(ct);

        SqliteCommand Command(string sql, object[] values)
        {
            SqliteCommand cmd = connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = sql;
            for (int i = 0; i < values.Length; i++)
            {
                cmd.Parameters.AddWithValue($"@{i}", values[i]);
            }

            return cmd;
        }

        async Task RunAsync(string sql, params object[] values)
        {
            await using SqliteCommand cmd = Command(sql, values);
            await cmd.ExecuteNonQueryAsync(ct);
        }

        async Task<List<string[]>> ReadAsync(string sql, params object[] values)
        {
            await using SqliteCommand cmd = Command(sql, values);
            await using SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct);
            var rows = new List<string[]>();
            while (await reader.ReadAsync(ct))
            {
                rows.Add([.. Enumerable.Range(0, reader.FieldCount).Select(reader.GetString)]);
            }

            return rows;
        }
    }
}
