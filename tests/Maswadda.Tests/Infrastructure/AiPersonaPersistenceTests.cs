using Maswadda.Application.Ai.Personas;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Maswadda.Domain.Entities;
using Maswadda.Infrastructure;
using Maswadda.Infrastructure.Configuration;
using Maswadda.Infrastructure.Persistence;
using Maswadda.Tests.TestDoubles;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Maswadda.Tests.Infrastructure;

[Trait("Category", "Infrastructure")]
public sealed class AiPersonaPersistenceTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"MaswaddaPersonaTests_{Guid.NewGuid():N}");
    private readonly MaswaddaStorageOptions _options;

    public AiPersonaPersistenceTests()
    {
        _options = new MaswaddaStorageOptions { DataDirectory = _tempRoot };
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch (IOException)
        {
            // Temp folder cleanup is best effort.
        }
    }

    [Fact]
    public async Task Migration_CreatesTablesOnce_AndRecordsItsVersion()
    {
        await using (ServiceProvider sp = await BuildAsync())
        {
            await sp.GetRequiredService<SqliteSchemaMigrator>().InitializeAsync();
        }

        await using SqliteConnection connection = new($"Data Source={_options.DatabasePath}");
        await connection.OpenAsync();
        await using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT
                (SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name IN ('board_ai_settings', 'ai_personas')),
                (SELECT COUNT(*) FROM schema_migrations WHERE version = 326);
            """;
        await using SqliteDataReader reader = await cmd.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.Equal(2, reader.GetInt32(0));
        Assert.Equal(1, reader.GetInt32(1));
    }

    [Fact]
    public async Task CustomPresetsAndPadChoice_SurviveRestart_AndDeleteClearsPads()
    {
        Guid boardId;
        string customId;
        await using (ServiceProvider sp = await BuildAsync())
        {
            Board board = await sp.GetRequiredService<BoardWorkspaceService>().CreateBoardAsync("Physics");
            boardId = board.Id;
            BoardAiPersonaService service = sp.GetRequiredService<BoardAiPersonaService>();
            AiPersona custom = await service.SaveCustomPresetAsync(new AiPersona
            {
                Id = string.Empty,
                Name = "Lab partner",
                Instructions = "Explain experiments.",
                Tone = "curious",
                Language = AiPersonaLanguage.Arabic,
                OutputFormat = "steps"
            });
            customId = custom.Id;
            await service.SetBoardPersonaAsync(boardId, customId);
        }

        await using (ServiceProvider sp = await BuildAsync())
        {
            BoardAiPersonaService service = sp.GetRequiredService<BoardAiPersonaService>();
            AiPersona? restored = await service.GetBoardPersonaAsync(boardId);
            Assert.NotNull(restored);
            Assert.Equal(customId, restored.Id);
            Assert.Equal("Lab partner", restored.Name);
            Assert.Equal("curious", restored.Tone);
            Assert.Equal(AiPersonaLanguage.Arabic, restored.Language);
            Assert.Equal("steps", restored.OutputFormat);
            Assert.False(restored.IsBuiltIn);

            await service.SetActiveBoardAsync(boardId);
            Assert.Equal(customId, sp.GetRequiredService<IAiPersonaContext>().ActivePersona?.Id);

            await service.DeleteCustomPresetAsync(customId);
            Assert.Null(await sp.GetRequiredService<IAiPersonaRepository>().GetBoardPersonaIdAsync(boardId));
            Assert.Null(sp.GetRequiredService<IAiPersonaContext>().ActivePersona);
        }
    }

    [Fact]
    public async Task BuiltInChoice_IsStoredById_AndRemovedWithItsPad()
    {
        await using ServiceProvider sp = await BuildAsync();
        BoardWorkspaceService workspace = sp.GetRequiredService<BoardWorkspaceService>();
        IAiPersonaRepository repo = sp.GetRequiredService<IAiPersonaRepository>();
        Board board = await workspace.CreateBoardAsync("Notes");

        await repo.SetBoardPersonaIdAsync(board.Id, AiPersonaPresets.Concise.Id, DateTimeOffset.UtcNow);
        await repo.SetBoardPersonaIdAsync(board.Id, AiPersonaPresets.Teacher.Id, DateTimeOffset.UtcNow);
        Assert.Equal(AiPersonaPresets.Teacher.Id, await repo.GetBoardPersonaIdAsync(board.Id));
        Assert.Empty(await repo.GetCustomPersonasAsync());
        await Assert.ThrowsAsync<InvalidOperationException>(() => repo.SaveCustomPersonaAsync(AiPersonaPresets.Teacher, DateTimeOffset.UtcNow));

        await workspace.DeleteBoardAsync(board.Id);
        Assert.Null(await repo.GetBoardPersonaIdAsync(board.Id));
    }

    private async Task<ServiceProvider> BuildAsync()
    {
        ServiceCollection services = new();
        services.AddMaswaddaInfrastructure(_options);
        services.AddSingleton<IClipboardPort, FakeClipboardPort>();
        ServiceProvider provider = services.BuildServiceProvider();
        await provider.InitializeMaswaddaStorageAsync();
        return provider;
    }
}
