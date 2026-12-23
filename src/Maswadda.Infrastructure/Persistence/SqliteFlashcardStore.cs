using System.Globalization;
using Maswadda.Application.Ports;
using Maswadda.Application.Study;
using Microsoft.Data.Sqlite;

namespace Maswadda.Infrastructure.Persistence;

/// <summary>
/// SQLite store of flashcards and their SM-2 state (L4.13), in the main database. The table is created on first use so
/// this branch adds no schema-migration version that could collide with other branches.
/// </summary>
// WAVE2-MERGE: if preferred, move the CREATE TABLE below into SqliteSchemaMigrator as the next migration version.
public sealed class SqliteFlashcardStore : IFlashcardStore
{
    private const string Columns =
        "card_key, board_id, item_id, question, answer, language, origin, source_title, ease, interval_days, repetitions, lapses, due_utc, last_reviewed_utc, last_score";

    private readonly SqliteConnectionFactory _connectionFactory;
    private readonly SemaphoreSlim _schemaGate = new(1, 1);
    private volatile bool _schemaReady;

    public SqliteFlashcardStore(SqliteConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory ?? throw new ArgumentNullException(nameof(connectionFactory));
    }

    public Task<IReadOnlyList<StudyFlashcard>> GetByBoardAsync(Guid boardId, CancellationToken ct = default) =>
        QueryAsync("WHERE board_id = $board ORDER BY created_utc", cmd => cmd.Parameters.AddWithValue("$board", boardId.ToString("D")), ct);

    public async Task<IReadOnlyList<StudyFlashcard>> GetByItemsAsync(IReadOnlyCollection<Guid> itemIds, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(itemIds);
        if (itemIds.Count == 0)
        {
            return [];
        }

        var results = new List<StudyFlashcard>();
        foreach (Guid[] chunk in itemIds.Distinct().Chunk(400))
        {
            string placeholders = string.Join(", ", chunk.Select((_, i) => $"$i{i}"));
            results.AddRange(await QueryAsync(
                $"WHERE item_id IN ({placeholders}) ORDER BY created_utc",
                cmd =>
                {
                    for (int i = 0; i < chunk.Length; i++)
                    {
                        cmd.Parameters.AddWithValue($"$i{i}", chunk[i].ToString("D"));
                    }
                },
                ct).ConfigureAwait(false));
        }

        return results;
    }

    public Task<IReadOnlyList<StudyFlashcard>> GetDueAsync(DateTimeOffset dueBefore, int limit = 200, CancellationToken ct = default) =>
        QueryAsync(
            "WHERE due_utc IS NULL OR due_utc <= $due ORDER BY COALESCE(due_utc, '') LIMIT $limit",
            cmd =>
            {
                cmd.Parameters.AddWithValue("$due", Format(dueBefore));
                cmd.Parameters.AddWithValue("$limit", Math.Max(1, limit));
            },
            ct);

    public async Task UpsertAsync(IReadOnlyList<Flashcard> cards, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(cards);
        if (cards.Count == 0)
        {
            return;
        }

        await EnsureSchemaAsync(ct).ConfigureAwait(false);
        await using SqliteConnection connection = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = (SqliteTransaction)await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        string now = Format(DateTimeOffset.UtcNow);
        foreach (Flashcard card in cards)
        {
            await using SqliteCommand cmd = connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO flashcards (card_key, board_id, item_id, question, answer, language, origin, source_title, ease, interval_days, repetitions, lapses, created_utc)
                VALUES ($key, $board, $item, $q, $a, $lang, $origin, $title, $ease, 0, 0, 0, $now)
                ON CONFLICT(card_key) DO UPDATE SET
                    board_id = excluded.board_id,
                    question = excluded.question,
                    answer = excluded.answer,
                    language = excluded.language,
                    origin = excluded.origin,
                    source_title = excluded.source_title;
                """;
            cmd.Parameters.AddWithValue("$key", card.Key);
            cmd.Parameters.AddWithValue("$board", card.BoardId.ToString("D"));
            cmd.Parameters.AddWithValue("$item", card.ItemId.ToString("D"));
            cmd.Parameters.AddWithValue("$q", card.Question);
            cmd.Parameters.AddWithValue("$a", card.Answer);
            cmd.Parameters.AddWithValue("$lang", card.Language);
            cmd.Parameters.AddWithValue("$origin", (int)card.Origin);
            cmd.Parameters.AddWithValue("$title", (object?)card.SourceTitle ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$ease", SpacedRepetition.InitialEase);
            cmd.Parameters.AddWithValue("$now", now);
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    public async Task DeleteAsync(IReadOnlyCollection<string> keys, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(keys);
        if (keys.Count == 0)
        {
            return;
        }

        await EnsureSchemaAsync(ct).ConfigureAwait(false);
        await using SqliteConnection connection = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        foreach (string[] chunk in keys.Distinct(StringComparer.Ordinal).Chunk(400))
        {
            await using SqliteCommand cmd = connection.CreateCommand();
            cmd.CommandText = $"DELETE FROM flashcards WHERE card_key IN ({string.Join(", ", chunk.Select((_, i) => $"$k{i}"))});";
            for (int i = 0; i < chunk.Length; i++)
            {
                cmd.Parameters.AddWithValue($"$k{i}", chunk[i]);
            }

            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
    }

    public async Task SaveStateAsync(string key, FlashcardReviewState state, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(state);
        await EnsureSchemaAsync(ct).ConfigureAwait(false);
        await using SqliteConnection connection = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            UPDATE flashcards SET ease = $ease, interval_days = $interval, repetitions = $reps, lapses = $lapses,
                due_utc = $due, last_reviewed_utc = $last, last_score = $score
            WHERE card_key = $key;
            """;
        cmd.Parameters.AddWithValue("$ease", state.Ease);
        cmd.Parameters.AddWithValue("$interval", state.IntervalDays);
        cmd.Parameters.AddWithValue("$reps", state.Repetitions);
        cmd.Parameters.AddWithValue("$lapses", state.Lapses);
        cmd.Parameters.AddWithValue("$due", state.DueUtc is { } due ? Format(due) : (object)DBNull.Value);
        cmd.Parameters.AddWithValue("$last", state.LastReviewedUtc is { } last ? Format(last) : (object)DBNull.Value);
        cmd.Parameters.AddWithValue("$score", state.LastScore is { } score ? score : (object)DBNull.Value);
        cmd.Parameters.AddWithValue("$key", key);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<FlashcardReviewState>> GetStatesAsync(Guid? boardId, CancellationToken ct = default)
    {
        IReadOnlyList<StudyFlashcard> cards = boardId is { } board
            ? await GetByBoardAsync(board, ct).ConfigureAwait(false)
            : await QueryAsync(string.Empty, _ => { }, ct).ConfigureAwait(false);
        return cards.Select(c => c.State).ToList();
    }

    private async Task<IReadOnlyList<StudyFlashcard>> QueryAsync(string whereAndOrder, Action<SqliteCommand> bind, CancellationToken ct)
    {
        await EnsureSchemaAsync(ct).ConfigureAwait(false);
        await using SqliteConnection connection = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
        await using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = $"SELECT {Columns} FROM flashcards {whereAndOrder};";
        bind(cmd);
        var results = new List<StudyFlashcard>();
        await using SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            var card = new Flashcard(
                reader.GetString(0),
                Guid.Parse(reader.GetString(1)),
                Guid.Parse(reader.GetString(2)),
                reader.GetString(3),
                reader.GetString(4),
                reader.GetString(5),
                (FlashcardOrigin)reader.GetInt32(6),
                reader.IsDBNull(7) ? null : reader.GetString(7));
            var state = new FlashcardReviewState(
                reader.GetDouble(8),
                reader.GetInt32(9),
                reader.GetInt32(10),
                reader.GetInt32(11),
                reader.IsDBNull(12) ? null : Parse(reader.GetString(12)),
                reader.IsDBNull(13) ? null : Parse(reader.GetString(13)),
                reader.IsDBNull(14) ? null : reader.GetDouble(14));
            results.Add(new StudyFlashcard(card, state));
        }

        return results;
    }

    private async Task EnsureSchemaAsync(CancellationToken ct)
    {
        if (_schemaReady)
        {
            return;
        }

        await _schemaGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_schemaReady)
            {
                return;
            }

            await using SqliteConnection connection = await _connectionFactory.CreateOpenConnectionAsync(ct).ConfigureAwait(false);
            await using SqliteCommand cmd = connection.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE IF NOT EXISTS flashcards (
                    card_key TEXT PRIMARY KEY,
                    board_id TEXT NOT NULL,
                    item_id TEXT NOT NULL,
                    question TEXT NOT NULL,
                    answer TEXT NOT NULL,
                    language TEXT NOT NULL DEFAULT 'en',
                    origin INTEGER NOT NULL DEFAULT 0,
                    source_title TEXT NULL,
                    ease REAL NOT NULL DEFAULT 2.5,
                    interval_days INTEGER NOT NULL DEFAULT 0,
                    repetitions INTEGER NOT NULL DEFAULT 0,
                    lapses INTEGER NOT NULL DEFAULT 0,
                    due_utc TEXT NULL,
                    last_reviewed_utc TEXT NULL,
                    last_score REAL NULL,
                    created_utc TEXT NOT NULL
                );
                CREATE INDEX IF NOT EXISTS ix_flashcards_board ON flashcards(board_id);
                CREATE INDEX IF NOT EXISTS ix_flashcards_item ON flashcards(item_id);
                CREATE INDEX IF NOT EXISTS ix_flashcards_due ON flashcards(due_utc);
                """;
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            _schemaReady = true;
        }
        finally
        {
            _schemaGate.Release();
        }
    }

    private static string Format(DateTimeOffset value) => value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static DateTimeOffset Parse(string value) => DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
}
