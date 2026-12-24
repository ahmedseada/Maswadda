using Maswadda.Ai.Idrak;
using Maswadda.Application.Ai.Commands;
using Maswadda.Application.Ai.Personas;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Maswadda.Domain.Enums;
using Maswadda.Infrastructure;
using Maswadda.Infrastructure.Configuration;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.Ai;

/// <summary>
/// Runs the persona and Ask Maswadda planner against a REAL tiny chat model. Opt-in: set MASWADDA_LIVE_MODEL_DIR to a
/// folder holding a tiny chat model (e.g. Qwen3-0.6B); without it the test only checks the can't-run path.
/// </summary>
[Trait("Category", "AiLive")]
public sealed class LiveTinyModelPersonaAndCommandTests : IDisposable
{
    private readonly ITestOutputHelper _output;
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"MaswaddaLiveModel_{Guid.NewGuid():N}");

    public LiveTinyModelPersonaAndCommandTests(ITestOutputHelper output)
    {
        _output = output;
    }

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
    public async Task PersonaAndPlanner_WorkWithTheTinyModel_OrFallBackWithAClearNote()
    {
        string? modelsDir = Environment.GetEnvironmentVariable("MASWADDA_LIVE_MODEL_DIR");
        string effectiveModels = string.IsNullOrWhiteSpace(modelsDir) ? Path.Combine(_tempRoot, "NoModels") : modelsDir;
        Directory.CreateDirectory(Path.Combine(_tempRoot, "NoModels"));

        ServiceCollection services = new();
        services.AddMaswaddaInfrastructure(new MaswaddaStorageOptions { DataDirectory = Path.Combine(_tempRoot, "Data") });
        services.TryAddSingleton<IOperationTracker, OperationTracker>();
        services.AddMaswaddaIdrakAi(o => o.SearchIdrakCaches = false); // only the folder given above
        await using ServiceProvider sp = services.BuildServiceProvider();
        await sp.InitializeMaswaddaStorageAsync();
        await sp.GetRequiredService<ISettingsService>().SaveAsync(AppSettings.Default with
        {
            EnableAiFeatures = true,
            IdrakModelsDirectory = effectiveModels
        });

        IAiTextAssistant text = sp.GetRequiredService<IAiTextAssistant>();
        Assert.IsType<IdrakTextAssistant>(text);
        BoardCommandPlanner planner = sp.GetRequiredService<BoardCommandPlanner>();
        AiTextModelStatus status = text.GetTextModelStatus();
        _output.WriteLine($"Model status: {status.CanRun} · {status.Message}");

        var board = new BoardCommandBoardState(
            Guid.NewGuid(),
            "Project",
            [
                new BoardCommandItemState(Guid.NewGuid(), CanvasItemType.Text, "Risk: vendor delay", null, 0, 0, 200, 120, 120, false, false, false, false, null, null, null, null),
                new BoardCommandItemState(Guid.NewGuid(), CanvasItemType.Text, "Risk: budget", null, 300, 0, 200, 120, 120, false, false, false, false, null, null, null, null),
                new BoardCommandItemState(Guid.NewGuid(), CanvasItemType.Code, "Parser", "int x;", 0, 300, 200, 120, 120, true, false, false, false, null, null, null, null)
            ],
            [],
            [new BoardCommandPadState(Guid.NewGuid(), "Project", null, true)],
            [],
            400,
            300);

        BoardCommandOutcome outcome = await planner.PlanAsync("paint every card whose title mentions risk in red", board);
        _output.WriteLine($"Planner: {outcome.Kind} · {outcome.Message} · {outcome.Note}");
        if (outcome.Plan is not null)
        {
            foreach (BoardCommandStepPreview step in BoardCommandPreviewBuilder.Build(outcome.Plan, board).Steps)
            {
                _output.WriteLine($"  {step.Summary} | {string.Join(" ; ", step.Operations.Select(o => o.Description))} {step.Problem}");
            }
        }

        if (!status.CanRun)
        {
            Assert.Equal(BoardCommandOutcomeKind.Clarify, outcome.Kind);
            Assert.Contains("built-in grammar", outcome.Note);
            return;
        }

        // A real model may plan or ask, but it can never produce an unvalidated plan.
        Assert.NotEqual(BoardCommandOutcomeKind.Rejected, outcome.Kind);
        Assert.True(outcome.Kind == BoardCommandOutcomeKind.Clarify || outcome.Plan is { Steps.Count: > 0 });

        AiResult<string> arabic = await text.GenerateAsync(new AiTextRequest(
            "Summarize: The team agreed to move the release to Tuesday because the payment tests still fail.")
        {
            SystemPrompt = "Summarize the user's note in one short sentence.",
            Persona = AiPersonaPresets.FormalArabic,
            MaxTokens = 120,
            Temperature = 0.2f
        });
        _output.WriteLine($"Formal Arabic persona reply: {arabic.Status} · {arabic.Value} {arabic.Message}");
        Assert.True(arabic.IsSuccess, arabic.Message);
        Assert.True(ScriptDriftGuard.IsPrimarilyArabic(arabic.Value), arabic.Value);

        // The research answer comes from the sources (this fact is in no model) and long pages leave room for all of them.
        string filler = string.Concat(Enumerable.Repeat("The harbour museum opens in spring and closes in autumn. ", 400));
        AiResult<string> cited = await sp.GetRequiredService<ICitedAnswerPort>().AnswerAsync(
            "Which day was the Zorvex release moved to?",
            [new("Harbour news", filler), new("Zorvex blog", "The Zorvex release was moved to Thursday.")]);
        _output.WriteLine($"Cited answer: {cited.Status} · {cited.Value} {cited.Message}");
        Assert.True(cited.IsSuccess, cited.Message);
        Assert.Contains("Thursday", cited.Value, StringComparison.OrdinalIgnoreCase);
    }
}
