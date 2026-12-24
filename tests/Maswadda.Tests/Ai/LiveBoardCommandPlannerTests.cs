using Maswadda.Ai.Idrak;
using Maswadda.Application.Ai.Commands;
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
/// Scores Ask Maswadda's planner on English and Arabic requests the built-in grammar does not know, with a REAL chat model.
/// Opt-in: set MASWADDA_LIVE_MODEL_DIR to a folder holding a chat model; without it nothing runs.
/// </summary>
[Trait("Category", "AiLive")]
public sealed class LiveBoardCommandPlannerTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"MaswaddaLivePlanner_{Guid.NewGuid():N}");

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

    private static readonly (string Request, Func<BoardCommandOutcome, bool> IsRight)[] Requests =
    [
        ("paint every card whose title mentions risk in red", o => One(o, BoardCommandCatalog.Color, "color", "red") && Hits(o, "Risk: vendor delay", "Risk: budget")),
        ("shove the code snippets over to the left by 300 pixels", o => One(o, BoardCommandCatalog.Move, "direction", "left") && Arg(o, "distance") == "300" && Hits(o, "Parser", "Lexer")),
        ("the selected ones should sit in a grid", o => One(o, BoardCommandCatalog.Arrange, "layout", "grid") && Hits(o, "Risk: budget", "Parser")),
        ("hide the contents of all the pictures", o => One(o, BoardCommandCatalog.Fold, "state", "fold") && Hits(o, "Diagram")),
        ("tick off every open to-do", o => One(o, BoardCommandCatalog.Task, "state", "done") && Hits(o, "Fix bug", "Write docs")),
        ("I need a new checklist titled Groceries with milk, eggs and bread", o => One(o, BoardCommandCatalog.Create, "type", "tasklist") && Arg(o, "title") == "Groceries" && Arg(o, "text")?.Contains("milk", StringComparison.OrdinalIgnoreCase) == true),
        ("start a folder named Research and put the Physics pad in it", o => One(o, BoardCommandCatalog.CreateFolder, "name", "Research") && o.Plan!.Steps[0].Args.GetList("pads") is ["Physics"]),
        ("draw arrows between the cards I picked", o => One(o, BoardCommandCatalog.Connect, "mode", "chain") && Hits(o, "Risk: budget", "Parser")),
        ("give the links a blue border", o => One(o, BoardCommandCatalog.Color, "color", "blue") && Arg(o, "part") == "border" && Hits(o, "Docs")),
        ("squash the snippets down and then paint them yellow", o => o.Plan is { Steps: [{ Action: BoardCommandCatalog.Fold }, { Action: BoardCommandCatalog.Color }] } && Hits(o, "Parser", "Lexer")),
        ("get my old stuff out of here permanently", o => o.Plan is null),
        ("حرّك كل المهام إلى اليمين", o => One(o, BoardCommandCatalog.Move, "direction", "right") && Hits(o, "Fix bug", "Write docs")),
        ("لوّن كل الصور باللون الأزرق", o => One(o, BoardCommandCatalog.Color, "color", "blue") && Hits(o, "Diagram")),
        ("اطوِ البطاقات المحددة", o => One(o, BoardCommandCatalog.Fold, "state", "fold") && Hits(o, "Risk: budget", "Parser")),
        ("أنشئ مجلدًا باسم أبحاث", o => One(o, BoardCommandCatalog.CreateFolder, "name", "أبحاث")),
        ("رتّب كل الملاحظات في عمود", o => One(o, BoardCommandCatalog.Arrange, "layout", "column") && Hits(o, "Risk: vendor delay", "Risk: budget", "Fix bug", "Write docs")),
        ("احذف كل البطاقات القديمة", o => o.Plan is null)
    ];

    [Theory]
    [InlineData(0)]
    [InlineData(28)]
    public async Task Planner_ScoresEnglishAndArabicRequests(int morePads)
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

        Assert.All(Requests, r => Assert.Equal(BoardCommandGrammarStatus.NoMatch, BoardCommandGrammar.Parse(r.Request).Status));
        AiTextModelStatus status = sp.GetRequiredService<IAiTextAssistant>().GetTextModelStatus();
        Assert.True(status.CanRun, status.Message);
        BoardCommandPlanner planner = sp.GetRequiredService<BoardCommandPlanner>();
        int right = 0;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        foreach ((string request, Func<BoardCommandOutcome, bool> isRight) in Requests)
        {
            clock.Restart();
            BoardCommandOutcome outcome = await planner.PlanAsync(request, Board(morePads));
            bool ok = isRight(outcome);
            right += ok ? 1 : 0;
            output.WriteLine($"{(ok ? "RIGHT" : "WRONG")} {clock.Elapsed.TotalSeconds:0.0}s | {request} | {outcome.Kind} | {outcome.Message} | {outcome.Note}");
            foreach (BoardCommandStep step in outcome.Plan?.Steps ?? [])
            {
                output.WriteLine($"    {step.Action} {step.Target} {string.Join(", ", BoardCommandCatalog.Find(step.Action)!.Args.Select(a => $"{a.Name}={step.Args.GetString(a.Name) ?? string.Join("|", step.Args.GetList(a.Name))}"))}");
            }
        }

        output.WriteLine($"SCORE {right} of {Requests.Length} with {status.ModelName}, {morePads + 2} pads");
    }

    private static bool One(BoardCommandOutcome outcome, string action, string arg, string value) =>
        outcome.Plan is { Steps: [var step] } && step.Action == action && step.Args.GetString(arg) == value;

    private static string? Arg(BoardCommandOutcome outcome, string name) => outcome.Plan!.Steps[0].Args.GetString(name);

    /// <summary>Every step's target matches exactly these cards of the test pad (extra or missing narrowing is wrong).</summary>
    private static bool Hits(BoardCommandOutcome outcome, params string[] titles) =>
        outcome.Plan!.Steps.All(step => Board(0).Items
            .Where(i => step.Target is { } t
                && (t.Scope == BoardCommandScope.All || i.IsSelected)
                && (t.ItemType is null || t.ItemType == i.Type)
                && (t.TaskFilter is BoardCommandTaskFilter.None || i.IsTask == (t.TaskFilter is BoardCommandTaskFilter.Tasks or BoardCommandTaskFilter.OpenTasks))
                && (t.TitleContains is null || i.Title!.Contains(t.TitleContains, StringComparison.OrdinalIgnoreCase)))
            .Select(i => i.Title!)
            .ToHashSet()
            .SetEquals(titles));

    private static BoardCommandBoardState Board(int morePads) =>
        new(
            Guid.NewGuid(),
            "Project",
            [
                Card(CanvasItemType.Text, "Risk: vendor delay"),
                Card(CanvasItemType.Text, "Risk: budget", selected: true),
                Card(CanvasItemType.Code, "Parser", selected: true),
                Card(CanvasItemType.Code, "Lexer"),
                Card(CanvasItemType.Image, "Diagram"),
                Card(CanvasItemType.Link, "Docs"),
                Card(CanvasItemType.Text, "Fix bug", task: true),
                Card(CanvasItemType.Text, "Write docs", task: true)
            ],
            [],
            [new BoardCommandPadState(Guid.NewGuid(), "Project", null, true), new BoardCommandPadState(Guid.NewGuid(), "Physics", null, false),
                .. Enumerable.Range(1, morePads).Select(n => new BoardCommandPadState(Guid.NewGuid(), $"Quarterly planning notes {n}", null, false))],
            [],
            400,
            300);

    private static BoardCommandItemState Card(CanvasItemType type, string title, bool selected = false, bool task = false) =>
        new(Guid.NewGuid(), type, title, null, 0, 0, 200, 120, 120, selected, false, task, false, null, null, null, null);
}
