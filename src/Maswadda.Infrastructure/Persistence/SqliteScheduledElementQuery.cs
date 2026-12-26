using Maswadda.Application.Elements;
using Maswadda.Domain.Enums;
using Microsoft.Data.Sqlite;

namespace Maswadda.Infrastructure.Persistence;

/// <summary>SQLite query for every Timer, Reminder, Calendar and Agenda card on every pad (used by the alert scheduler).</summary>
public sealed class SqliteScheduledElementQuery : IScheduledElementQuery
{
    private readonly SqliteConnectionFactory _connectionFactory;

    public SqliteScheduledElementQuery(SqliteConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory ?? throw new ArgumentNullException(nameof(connectionFactory));
    }

    public async Task<IReadOnlyList<ScheduledElementRecord>> GetScheduledElementsAsync(CancellationToken ct = default)
    {
        await using SqliteConnection connection = await _connectionFactory.CreateOpenConnectionAsync(ct);
        await using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT id, board_id, item_type, title, text_content, metadata FROM canvas_items WHERE item_type IN (@timer, @reminder, @calendar, @agenda);";
        cmd.Parameters.AddWithValue("@timer", (int)CanvasItemType.Timer);
        cmd.Parameters.AddWithValue("@reminder", (int)CanvasItemType.Reminder);
        cmd.Parameters.AddWithValue("@calendar", (int)CanvasItemType.Calendar);
        cmd.Parameters.AddWithValue("@agenda", (int)CanvasItemType.Agenda);

        List<ScheduledElementRecord> records = [];
        await using SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            records.Add(new ScheduledElementRecord(
                Guid.Parse(reader.GetString(0)),
                Guid.Parse(reader.GetString(1)),
                (CanvasItemType)reader.GetInt32(2),
                reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetString(5)));
        }

        return records;
    }
}
