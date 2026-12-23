using Maswadda.Application.Ai.Personas;
using Microsoft.Data.Sqlite;

namespace Maswadda.Infrastructure.Persistence;

/// <summary>SQLite implementation of <see cref="IAiPersonaRepository"/> over <c>board_ai_settings</c> and <c>ai_personas</c>.</summary>
public sealed class SqliteAiPersonaRepository : IAiPersonaRepository
{
    private readonly SqliteConnectionFactory _connectionFactory;

    public SqliteAiPersonaRepository(SqliteConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory ?? throw new ArgumentNullException(nameof(connectionFactory));
    }

    /// <inheritdoc />
    public async Task<string?> GetBoardPersonaIdAsync(Guid boardId, CancellationToken ct = default)
    {
        await using SqliteConnection connection = await _connectionFactory.CreateOpenConnectionAsync(ct);
        await using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT persona_id FROM board_ai_settings WHERE board_id = @boardId;";
        cmd.Parameters.AddWithValue("@boardId", boardId.ToString("D"));
        object? value = await cmd.ExecuteScalarAsync(ct);
        return value is string s && !string.IsNullOrWhiteSpace(s) ? s : null;
    }

    /// <inheritdoc />
    public async Task SetBoardPersonaIdAsync(Guid boardId, string? personaId, DateTimeOffset now, CancellationToken ct = default)
    {
        await using SqliteConnection connection = await _connectionFactory.CreateOpenConnectionAsync(ct);
        await using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO board_ai_settings (board_id, persona_id, updated_at)
            VALUES (@boardId, @personaId, @updatedAt)
            ON CONFLICT(board_id) DO UPDATE SET
                persona_id = excluded.persona_id,
                updated_at = excluded.updated_at;
            """;
        cmd.Parameters.AddWithValue("@boardId", boardId.ToString("D"));
        cmd.Parameters.AddWithValue("@personaId", SqlitePersistenceHelpers.ToDbValue(personaId));
        cmd.Parameters.AddWithValue("@updatedAt", SqlitePersistenceHelpers.FormatTimestamp(now));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<AiPersona>> GetCustomPersonasAsync(CancellationToken ct = default)
    {
        await using SqliteConnection connection = await _connectionFactory.CreateOpenConnectionAsync(ct);
        await using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT id, name, instructions, tone, language, output_format FROM ai_personas ORDER BY name COLLATE NOCASE;";

        List<AiPersona> results = [];
        await using SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            int language = reader.GetInt32(4);
            results.Add(new AiPersona
            {
                Id = reader.GetString(0),
                Name = reader.GetString(1),
                Instructions = reader.GetString(2),
                Tone = SqlitePersistenceHelpers.ReadNullableString(reader, 3),
                Language = Enum.IsDefined(typeof(AiPersonaLanguage), language) ? (AiPersonaLanguage)language : AiPersonaLanguage.MatchInput,
                OutputFormat = SqlitePersistenceHelpers.ReadNullableString(reader, 5),
                IsBuiltIn = false
            });
        }

        return results;
    }

    /// <inheritdoc />
    public async Task SaveCustomPersonaAsync(AiPersona persona, DateTimeOffset now, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(persona);
        if (persona.IsBuiltIn || AiPersonaPresets.IsBuiltInId(persona.Id))
        {
            throw new InvalidOperationException("Built-in personas are not stored.");
        }

        await using SqliteConnection connection = await _connectionFactory.CreateOpenConnectionAsync(ct);
        await using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO ai_personas (id, name, instructions, tone, language, output_format, created_at, updated_at)
            VALUES (@id, @name, @instructions, @tone, @language, @outputFormat, @now, @now)
            ON CONFLICT(id) DO UPDATE SET
                name = excluded.name,
                instructions = excluded.instructions,
                tone = excluded.tone,
                language = excluded.language,
                output_format = excluded.output_format,
                updated_at = excluded.updated_at;
            """;
        cmd.Parameters.AddWithValue("@id", persona.Id);
        cmd.Parameters.AddWithValue("@name", persona.Name);
        cmd.Parameters.AddWithValue("@instructions", persona.Instructions ?? string.Empty);
        cmd.Parameters.AddWithValue("@tone", SqlitePersistenceHelpers.ToDbValue(persona.Tone));
        cmd.Parameters.AddWithValue("@language", (int)persona.Language);
        cmd.Parameters.AddWithValue("@outputFormat", SqlitePersistenceHelpers.ToDbValue(persona.OutputFormat));
        cmd.Parameters.AddWithValue("@now", SqlitePersistenceHelpers.FormatTimestamp(now));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <inheritdoc />
    public async Task DeleteCustomPersonaAsync(string personaId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(personaId);
        await using SqliteConnection connection = await _connectionFactory.CreateOpenConnectionAsync(ct);
        await using SqliteTransaction tx = (SqliteTransaction)await connection.BeginTransactionAsync(ct);
        await using (SqliteCommand cmd = connection.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                UPDATE board_ai_settings SET persona_id = NULL WHERE persona_id = @id;
                DELETE FROM ai_personas WHERE id = @id;
                """;
            cmd.Parameters.AddWithValue("@id", personaId);
            await cmd.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
    }
}
