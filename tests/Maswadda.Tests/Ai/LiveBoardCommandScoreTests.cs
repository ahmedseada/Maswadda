using Maswadda.Ai.Idrak;
using Maswadda.Application.Ai.Commands;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Maswadda.Infrastructure;
using Maswadda.Infrastructure.Configuration;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.Ai;

/// <summary>
/// Scores Ask Maswadda (O8) with a REAL chat model on the held-out requests (totals only) or the development ones.
/// Opt-in: MASWADDA_LIVE_MODEL_DIR holds a chat model; MASWADDA_LIVE_TIER picks the tier; MASWADDA_O8_SET=dev for the
/// development set; MASWADDA_O8_DETAILS=1 also lists the held-out misses (only once tuning is over).
/// </summary>
[Trait("Category", "AiLive")]
public sealed class LiveBoardCommandScoreTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"MaswaddaLiveScore_{Guid.NewGuid():N}");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
        catch (IOException)
        {
            // Best effort.
        }
    }

    [Fact]
    public async Task Score()
    {
        string? modelsDir = Environment.GetEnvironmentVariable("MASWADDA_LIVE_MODEL_DIR");
        if (string.IsNullOrWhiteSpace(modelsDir))
        {
            return;
        }

        ServiceCollection services = new();
        services.AddMaswaddaInfrastructure(new MaswaddaStorageOptions { DataDirectory = Path.Combine(_tempRoot, "Data") });
        services.TryAddSingleton<IOperationTracker, OperationTracker>();
        services.AddMaswaddaIdrakAi(o => o.SearchIdrakCaches = false);
        await using ServiceProvider sp = services.BuildServiceProvider();
        await sp.InitializeMaswaddaStorageAsync();
        await sp.GetRequiredService<ISettingsService>().SaveAsync(AppSettings.Default with
        {
            EnableAiFeatures = true,
            IdrakModelsDirectory = modelsDir,
            ModelTier = Enum.TryParse(Environment.GetEnvironmentVariable("MASWADDA_LIVE_TIER"), out AiModelTier tier) ? tier : AiModelTier.Tiny
        });

        AiTextModelStatus status = sp.GetRequiredService<IAiTextAssistant>().GetTextModelStatus();
        Assert.True(status.CanRun, status.Message);
        bool details = Environment.GetEnvironmentVariable("MASWADDA_O8_DETAILS") == "1";
        var clock = System.Diagnostics.Stopwatch.StartNew();
        bool dev = Environment.GetEnvironmentVariable("MASWADDA_O8_SET") == "dev";
        BoardCommandScoring.Score score = await BoardCommandScoring.RunAsync(
            sp.GetRequiredService<BoardCommandPlanner>(), dev ? BoardCommandDevSet.All : BoardCommandHeldOutSet.All, BoardCommandHeldOutSet.Board,
            details || dev ? output.WriteLine : null);
        output.WriteLine($"SCORE {score.Right}/{score.Total} (en {score.EnglishRight}/{score.EnglishTotal}, ar {score.ArabicRight}/{score.ArabicTotal}), delete plans {score.DeletePlans}, {status.Message} {clock.Elapsed.TotalSeconds:0}s");
        output.WriteLine(score.Report);
    }
}
