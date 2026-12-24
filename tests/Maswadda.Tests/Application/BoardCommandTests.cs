using System.Text.Json.Nodes;
using Maswadda.Application.Ai.Commands;
using Maswadda.Application.Ai.Prompts;
using Maswadda.Application.Ports;
using Maswadda.Domain.Enums;
using Xunit;

namespace Maswadda.Tests.Application;

[Trait("Category", "Application")]
public sealed class BoardCommandTests
{
    // ---------- Schema validation ----------

    [Fact]
    public void Validator_AcceptsAValidPlan_AndAppliesDefaults()
    {
        BoardCommandValidation result = BoardCommandValidator.ValidateJson(
            """{"steps":[{"action":"card.move","target":{"scope":"all","filter":"tasks"},"args":{"direction":"Right"}}]}""");

        Assert.True(result.IsValid);
        BoardCommandStep step = Assert.Single(result.Steps);
        Assert.Equal(BoardCommandCatalog.Move, step.Action);
        Assert.Equal(new BoardCommandTarget(BoardCommandScope.All, null, BoardCommandTaskFilter.Tasks), step.Target);
        Assert.Equal("right", step.Args.GetString("direction"));
        Assert.Equal(240, step.Args.GetInt("distance"));
    }

    [Fact]
    public void Validator_ReadsTheJsonIdrakRepairedFromAModelReply()
    {
        string raw = "Sure! ```json\n{'steps':[{'action':'format.color','target':{'scope':'all','type':'code'},'args':{'color':'Red'}}],}\n```";

        // What the text assistant hands over for an ExpectJson request: Idrak's repair of the reply; Maswadda only validates it.
        string repaired = Idrak.Text.Abstractions.JsonRepairs.Parse(raw, Idrak.Text.Abstractions.JsonRepairs.Lenient)!.Json!.ToJsonString();
        BoardCommandValidation result = BoardCommandValidator.ValidateJson(repaired);

        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        BoardCommandStep step = Assert.Single(result.Steps);
        Assert.Equal(CanvasItemType.Code, step.Target!.ItemType);
        Assert.Equal("red", step.Args.GetString("color"));
        Assert.Equal("background", step.Args.GetString("part"));
    }

    [Theory]
    [InlineData("card.delete")]
    [InlineData("pad.remove")]
    [InlineData("shell.exec")]
    [InlineData("settings_change")]
    [InlineData("card.explode")]
    public void Validator_RejectsActionsThatAreNotListed(string action)
    {
        BoardCommandValidation result = BoardCommandValidator.ValidateJson(
            "{\"steps\":[{\"action\":\"" + action + "\",\"target\":{\"scope\":\"all\"}}]}");

        Assert.False(result.IsValid);
        Assert.True(result.HasUnlistedAction);
        Assert.Contains("is not an action", result.Errors[0]);
    }

    [Theory]
    [InlineData("""{"steps":[{"action":"card.move","args":{"direction":"left"}}]}""", "no target")]
    [InlineData("""{"steps":[{"action":"card.move","target":{"scope":"all"},"args":{"direction":"sideways"}}]}""", "not a valid direction")]
    [InlineData("""{"steps":[{"action":"card.move","target":{"scope":"all"},"args":{"direction":"left","distance":99999}}]}""", "from 10 to 4000")]
    [InlineData("""{"steps":[{"action":"format.color","target":{"scope":"all"},"args":{"color":"sparkly"}}]}""", "not a listed colour")]
    [InlineData("""{"steps":[{"action":"card.fold","target":{"scope":"nearby"}}]}""", "Unknown target scope")]
    [InlineData("""{"steps":[{"action":"card.fold","target":{"scope":"all","type":"spaceship"}}]}""", "Unknown card type")]
    [InlineData("""{"steps":[{"action":"card.fold","target":{"type":"code"}}]}""", "has no scope")]
    [InlineData("""{"steps":[{"action":"card.fold","target":"tasks"}]}""", "must be an object")]
    [InlineData("""{"steps":[{"action":"card.fold","target":{"scope":"all","title":"risk"}}]}""", "Unknown target field")]
    [InlineData("""{"steps":[{"action":"card.fold","target":{"scope":"all","filter":"finished"}}]}""", "Unknown target filter")]
    [InlineData("""{"steps":[{"action":"pad.folder.create","args":{}}]}""", "“name” is required")]
    [InlineData("""{"steps":[]}""", "no steps")]
    [InlineData("""[1,2]""", "must be a JSON object")]
    public void Validator_RejectsUnknownOrMalformedPlans(string json, string expectedError)
    {
        BoardCommandValidation result = BoardCommandValidator.ValidateJson(json);

        Assert.False(result.IsValid);
        Assert.False(result.HasUnlistedAction);
        Assert.Contains(result.Errors, e => e.Contains(expectedError, StringComparison.Ordinal));
    }

    [Fact]
    public void Validator_ReturnsClarificationQuestions()
    {
        BoardCommandValidation result = BoardCommandValidator.ValidateJson("""{"clarify":"Which cards do you mean?"}""");

        Assert.False(result.IsValid);
        Assert.Equal("Which cards do you mean?", result.Clarification);
        Assert.Empty(result.Errors);
    }

    [Fact]
    public void Validator_RejectsTooManySteps()
    {
        var steps = new JsonArray();
        for (int i = 0; i < BoardCommandCatalog.MaxSteps + 1; i++)
        {
            steps.Add(new JsonObject { ["action"] = "card.fold", ["target"] = new JsonObject { ["scope"] = "all" } });
        }

        Assert.False(BoardCommandValidator.Validate(new JsonObject { ["steps"] = steps }).IsValid);
    }

    // ---------- Planner ----------

    [Theory]
    [InlineData("fold all code cards")]
    [InlineData("delete all tasks")]
    [InlineData("لوّن كل الصور بالأزرق")]
    public async Task Planner_SendsEveryRequestToTheModel_AndDecidesNothingItself(string request)
    {
        var model = new FakeTextAssistant(canRun: true, reply: """{"clarify":"From the model"}""");

        BoardCommandOutcome outcome = await new BoardCommandPlanner(model).PlanAsync(request, Board().CaptureState());

        Assert.Contains($"Request: {request}", Assert.Single(model.Requests).Prompt);
        Assert.Equal("From the model", outcome.Message);
    }

    [Fact]
    public async Task Planner_WithoutAModel_PlansNothing_AndSaysWhatIsMissing()
    {
        var model = new FakeTextAssistant(canRun: false, reply: null);

        BoardCommandOutcome outcome = await new BoardCommandPlanner(model).PlanAsync("fold all code cards", Board().CaptureState());

        Assert.Equal(BoardCommandOutcomeKind.NoModel, outcome.Kind);
        Assert.Null(outcome.Plan);
        Assert.Contains("No tiny chat model found.", outcome.Message);
        Assert.Empty(outcome.Suggestions);
        Assert.Empty(model.Requests);
    }

    [Fact]
    public async Task Planner_SendsAStructuredPersonaFreeRequest_AndValidatesTheModelPlan()
    {
        var model = new FakeTextAssistant(canRun: true,
            reply: """{"steps":[{"action":"format.color","target":{"scope":"all","titleContains":"risk"},"args":{"color":"red"}}]}""");
        var planner = new BoardCommandPlanner(model);

        BoardCommandOutcome outcome = await planner.PlanAsync("colour all risks red", Board().CaptureState());

        Assert.Equal(BoardCommandOutcomeKind.Plan, outcome.Kind);
        Assert.Equal("risk", outcome.Plan!.Steps[0].Target!.TitleContains);
        AiTextRequest sent = Assert.Single(model.Requests);
        Assert.True(sent.ExpectJson);
        Assert.False(sent.UsePadPersona);
        Assert.Equal(AiPromptKind.Structured, sent.Kind);
        Assert.Contains("card.move", sent.SystemPrompt);
        Assert.Contains("Request: colour all risks red", sent.Prompt);
    }

    [Theory]
    [InlineData("""{"steps":[{"action":"card.delete","target":{"scope":"all"}}]}""", BoardCommandOutcomeKind.Rejected)]
    [InlineData("""{"clarify":"Which cards are risks?"}""", BoardCommandOutcomeKind.Clarify)]
    [InlineData("""{"steps":[{"action":"card.teleport","target":{"scope":"all"}}]}""", BoardCommandOutcomeKind.Rejected)]
    [InlineData("""{"clarify":"I can't delete cards.","steps":[{"action":"card.fold","target":{"scope":"all"}}]}""", BoardCommandOutcomeKind.Clarify)]
    [InlineData("I am not sure what you mean.", BoardCommandOutcomeKind.Clarify)]
    public async Task Planner_NeverRunsUnsafeOrUnknownModelPlans(string reply, BoardCommandOutcomeKind expected)
    {
        var planner = new BoardCommandPlanner(new FakeTextAssistant(canRun: true, reply: reply));

        BoardCommandOutcome outcome = await planner.PlanAsync("do something with the risky stuff", Board().CaptureState());

        Assert.Equal(expected, outcome.Kind);
        Assert.Null(outcome.Plan);
    }

    // ---------- Preview diff ----------

    [Fact]
    public void Preview_ListsExactlyWhatChanges_AndSkipsNoOps()
    {
        FakeSurface board = Board();
        BoardCommandPlan plan = PlanOf(FoldCode);

        BoardCommandPreview preview = BoardCommandPreviewBuilder.Build(plan, board.CaptureState()!);

        Assert.True(preview.CanRun);
        // Two code cards, one already folded: only one change.
        UpdateItemOperation op = Assert.IsType<UpdateItemOperation>(Assert.Single(preview.Operations));
        Assert.Equal("Fold “Parser”", op.Description);
        Assert.False(op.Before.IsCollapsed);
        Assert.True(op.After.IsCollapsed);
        Assert.Equal("Fold all 2 code cards", preview.Steps[0].Summary);
    }

    [Fact]
    public void Preview_ColourUsesSoftBackgroundTint_AndChainedStepsSeeEarlierChanges()
    {
        FakeSurface board = Board();
        BoardCommandPlan plan = PlanOf(
            """{"action":"card.move","target":{"scope":"all","filter":"tasks"},"args":{"direction":"right"}}""",
            """{"action":"format.color","target":{"scope":"all","filter":"tasks"},"args":{"color":"red"}}""");

        BoardCommandPreview preview = BoardCommandPreviewBuilder.Build(plan, board.CaptureState()!);

        Assert.Equal(4, preview.ChangeCount);
        UpdateItemOperation colour = preview.Operations.OfType<UpdateItemOperation>().Last();
        Assert.Equal("#FEE2E2", colour.After.BackgroundColor);
        Assert.Equal(colour.Before.X, colour.After.X);
        Assert.Equal(board.Items.First(i => i.Id == colour.Before.Id).X + 240, colour.Before.X);
        Assert.Contains("red (#FEE2E2)", colour.Description);
    }

    [Fact]
    public void Preview_ReportsProblemsInsteadOfGuessing()
    {
        FakeSurface board = Board(selectNothing: true);

        BoardCommandPreview noSelection = BoardCommandPreviewBuilder.Build(PlanOf(ColourSelectedBlue), board.CaptureState()!);
        BoardCommandPreview unknownPad = BoardCommandPreviewBuilder.Build(PlanOf("""{"action":"pad.folder.create","args":{"name":"Lab","pads":["Chemistry"]}}"""), board.CaptureState()!);
        BoardCommandPreview noVideos = BoardCommandPreviewBuilder.Build(PlanOf("""{"action":"card.fold","target":{"scope":"all","type":"video"}}"""), board.CaptureState()!);

        Assert.False(noSelection.CanRun);
        Assert.Contains("No cards are selected", noSelection.Problems[0]);
        Assert.False(unknownPad.CanRun);
        Assert.Contains("no pad called “Chemistry”", unknownPad.Problems[0]);
        Assert.Equal("There are no video cards on this pad.", noVideos.Problems[0]);
    }

    [Fact]
    public void Preview_TaskListFromNote_ExtractsItemsAndLinksTheSource()
    {
        FakeSurface board = Board();
        board.Select("Shopping");

        BoardCommandPreview preview = BoardCommandPreviewBuilder.Build(PlanOf(TaskListFromSelected), board.CaptureState()!);

        CreateItemOperation create = Assert.IsType<CreateItemOperation>(preview.Operations[0]);
        Assert.Equal(CanvasItemType.TaskList, create.Type);
        Assert.Equal("[ ] milk\n[ ] eggs\n[ ] bread", create.Text);
        ConnectItemsOperation link = Assert.IsType<ConnectItemsOperation>(preview.Operations[1]);
        Assert.Equal(create.Key, link.To.CreatedKey);
    }

    [Fact]
    public void ExtractTaskItems_StripsMarkersAndSplitsSentences()
    {
        Assert.Equal(new[] { "Plan", "Build", "Ship" }, BoardCommandPreviewBuilder.ExtractTaskItems("- [ ] Plan\n2. Build\n• Ship\n\n"));
        Assert.Equal(new[] { "Call Sara", "Book the room" }, BoardCommandPreviewBuilder.ExtractTaskItems("Call Sara. Book the room."));
    }

    // ---------- Execution and undo ----------

    [Fact]
    public async Task Executor_AppliesThePreview_AndUndoRevertsEverythingAsOneStep()
    {
        FakeSurface board = Board();
        board.Select("Shopping");
        BoardCommandBoardState before = board.CaptureState()!;
        BoardCommandPlan plan = PlanOf(ColourSelectedBlue, TaskListFromSelected);
        BoardCommandPreview preview = BoardCommandPreviewBuilder.Build(plan, before);

        BoardCommandRunResult result = await new BoardCommandExecutor().ExecuteAsync(preview, board);

        Assert.True(result.Succeeded);
        Assert.Equal(3, result.AppliedCount);
        Assert.Equal("#DBEAFE", board.Items.Single(i => i.Title == "Shopping").BackgroundColor);
        Assert.Equal(before.Items.Count + 1, board.Items.Count);
        Assert.Single(board.Connections);
        Assert.NotNull(result.Undo);

        Assert.True(await result.Undo.UndoAsync());

        BoardCommandBoardState after = board.CaptureState()!;
        Assert.Equal(before.Items, after.Items);
        Assert.Empty(board.Connections);
        Assert.False(await result.Undo.UndoAsync());
    }

    [Fact]
    public async Task Executor_FolderCreationMovesPads_AndUndoMovesThemBack()
    {
        FakeSurface board = Board();
        Guid oldFolder = board.Folders[0].Id;
        BoardCommandPreview preview = BoardCommandPreviewBuilder.Build(
            PlanOf("""{"action":"pad.folder.create","args":{"name":"Research","pads":["Physics","current"]}}"""), board.CaptureState()!);

        BoardCommandRunResult result = await new BoardCommandExecutor().ExecuteAsync(preview, board);

        Assert.True(result.Succeeded);
        BoardCommandFolderState research = Assert.Single(board.Folders, f => f.Name == "Research");
        Assert.All(board.Pads.Where(p => p.Title is "Physics" or "Main"), p => Assert.Equal((Guid?)research.Id, p.FolderId));

        await result.Undo!.UndoAsync();

        Assert.DoesNotContain(board.Folders, f => f.Name == "Research");
        Assert.Equal((Guid?)oldFolder, board.Pads.Single(p => p.Title == "Physics").FolderId);
        Assert.Null(board.Pads.Single(p => p.Title == "Main").FolderId);
    }

    [Fact]
    public async Task Executor_RollsBackWhenAnOperationFails()
    {
        FakeSurface board = Board();
        board.Select("Shopping");
        board.FailConnect = true;
        BoardCommandBoardState before = board.CaptureState()!;
        BoardCommandPreview preview = BoardCommandPreviewBuilder.Build(
            PlanOf(ColourSelectedBlue, TaskListFromSelected), before);

        BoardCommandRunResult result = await new BoardCommandExecutor().ExecuteAsync(preview, board);

        Assert.False(result.Succeeded);
        Assert.StartsWith("Nothing was changed", result.Message);
        Assert.Equal(before.Items, board.CaptureState()!.Items);
    }

    [Fact]
    public async Task Executor_RefusesAPreviewOfAnotherPad()
    {
        FakeSurface board = Board();
        BoardCommandPreview preview = BoardCommandPreviewBuilder.Build(PlanOf(FoldCode), board.CaptureState()!);
        board.BoardId = Guid.NewGuid();

        BoardCommandRunResult result = await new BoardCommandExecutor().ExecuteAsync(preview, board);

        Assert.False(result.Succeeded);
        Assert.Contains("changed since the preview", result.Message);
    }

    [Fact]
    public void ApplyChange_MovesByDeltaAndOnlyTouchesChangedFields()
    {
        BoardCommandItemState before = Item("A", CanvasItemType.Text, x: 0, y: 0);
        BoardCommandItemState after = before with { X = 240, BackgroundColor = "#FEE2E2" };
        BoardCommandItemState live = before with { X = 50, Y = 10, BorderColor = "#000000" };

        BoardCommandItemState applied = BoardCommandExecutor.ApplyChange(live, before, after);

        Assert.Equal(290, applied.X);
        Assert.Equal(10, applied.Y);
        Assert.Equal("#FEE2E2", applied.BackgroundColor);
        Assert.Equal("#000000", applied.BorderColor);
    }

    // ---------- Helpers ----------

    private const string FoldCode = """{"action":"card.fold","target":{"scope":"all","type":"code"}}""";
    private const string ColourSelectedBlue = """{"action":"format.color","target":{"scope":"selected"},"args":{"color":"blue"}}""";
    private const string TaskListFromSelected = """{"action":"card.to_tasklist","target":{"scope":"selected"}}""";

    /// <summary>The plan a model's reply with these steps becomes.</summary>
    private static BoardCommandPlan PlanOf(params string[] steps)
    {
        BoardCommandValidation validation = BoardCommandValidator.ValidateJson("{\"steps\":[" + string.Join(',', steps) + "]}");
        Assert.True(validation.IsValid, string.Join("; ", validation.Errors));
        return new BoardCommandPlan("request", validation.Steps);
    }

    private static BoardCommandItemState Item(
        string title,
        CanvasItemType type,
        double x,
        double y,
        bool selected = false,
        bool collapsed = false,
        bool task = false,
        string? text = null) =>
        new(Guid.NewGuid(), type, title, text, x, y, 200, 120, collapsed ? 38 : 120, selected, collapsed, task, false, null, null, null, null);

    private static FakeSurface Board(bool selectNothing = false)
    {
        var surface = new FakeSurface();
        surface.Items.AddRange(
        [
            Item("Parser", CanvasItemType.Code, 0, 0, selected: !selectNothing),
            Item("Lexer", CanvasItemType.Code, 300, 0, collapsed: true),
            Item("Shopping", CanvasItemType.Text, 0, 200, text: "- milk\n- eggs\n- bread"),
            Item("Fix bug", CanvasItemType.Text, 300, 200, task: true),
            Item("Write docs", CanvasItemType.Text, 600, 200, task: true)
        ]);
        Guid oldFolder = Guid.NewGuid();
        surface.Folders.Add(new BoardCommandFolderState(oldFolder, "Old"));
        surface.Pads.Add(new BoardCommandPadState(surface.BoardId, "Main", null, true));
        surface.Pads.Add(new BoardCommandPadState(Guid.NewGuid(), "Physics", oldFolder, false));
        surface.Pads.Add(new BoardCommandPadState(Guid.NewGuid(), "Notes", null, false));
        return surface;
    }

    private sealed class FakeSurface : IBoardCommandSurface
    {
        public Guid BoardId { get; set; } = Guid.NewGuid();

        public List<BoardCommandItemState> Items { get; } = [];

        public List<BoardCommandConnectionState> Connections { get; } = [];

        public List<BoardCommandPadState> Pads { get; } = [];

        public List<BoardCommandFolderState> Folders { get; } = [];

        public bool FailConnect { get; set; }

        public void Select(string title)
        {
            for (int i = 0; i < Items.Count; i++)
            {
                Items[i] = Items[i] with { IsSelected = Items[i].Title == title };
            }
        }

        public BoardCommandBoardState? CaptureState() =>
            new(BoardId, "Main", Items.ToList(), Connections.ToList(), Pads.ToList(), Folders.ToList(), 500, 400);

        public Task UpdateItemsAsync(IReadOnlyList<BoardCommandItemState> states, CancellationToken ct = default)
        {
            foreach (BoardCommandItemState state in states)
            {
                int index = Items.FindIndex(i => i.Id == state.Id);
                Items[index] = state;
            }

            return Task.CompletedTask;
        }

        public Task<Guid> CreateItemAsync(CanvasItemType type, string title, string? text, double x, double y, CancellationToken ct = default)
        {
            BoardCommandItemState item = Item(title, type, x, y, text: text);
            Items.Add(item);
            return Task.FromResult(item.Id);
        }

        public Task DeleteCreatedItemsAsync(IReadOnlyList<Guid> itemIds, CancellationToken ct = default)
        {
            Items.RemoveAll(i => itemIds.Contains(i.Id));
            Connections.RemoveAll(c => itemIds.Contains(c.FromItemId) || itemIds.Contains(c.ToItemId));
            return Task.CompletedTask;
        }

        public Task<Guid> ConnectAsync(Guid fromItemId, Guid toItemId, CancellationToken ct = default)
        {
            if (FailConnect)
            {
                throw new InvalidOperationException("disk full");
            }

            var connection = new BoardCommandConnectionState(Guid.NewGuid(), fromItemId, toItemId);
            Connections.Add(connection);
            return Task.FromResult(connection.Id);
        }

        public Task DeleteConnectionAsync(Guid connectionId, CancellationToken ct = default)
        {
            Connections.RemoveAll(c => c.Id == connectionId);
            return Task.CompletedTask;
        }

        public Task<Guid> CreateFolderAsync(string name, CancellationToken ct = default)
        {
            var folder = new BoardCommandFolderState(Guid.NewGuid(), name);
            Folders.Add(folder);
            return Task.FromResult(folder.Id);
        }

        public Task DeleteFolderAsync(Guid folderId, CancellationToken ct = default)
        {
            Folders.RemoveAll(f => f.Id == folderId);
            return Task.CompletedTask;
        }

        public Task MovePadToFolderAsync(Guid padId, Guid? folderId, CancellationToken ct = default)
        {
            int index = Pads.FindIndex(p => p.Id == padId);
            Pads[index] = Pads[index] with { FolderId = folderId };
            return Task.CompletedTask;
        }
    }

    private sealed class FakeTextAssistant(bool canRun, string? reply) : IAiTextAssistant
    {
        public int Calls => Requests.Count;

        public List<AiTextRequest> Requests { get; } = [];

        public Task<AiResult<string>> SummarizeAsync(IReadOnlyList<string> texts, CancellationToken ct = default) =>
            Task.FromResult(AiResult<string>.NotConfigured());

        public Task<AiResult<string>> RewriteAsync(string text, string instruction, CancellationToken ct = default) =>
            Task.FromResult(AiResult<string>.NotConfigured());

        public Task<AiResult<string>> GenerateAsync(AiTextRequest request, CancellationToken ct = default)
        {
            Requests.Add(request);
            return Task.FromResult(reply is null ? AiResult<string>.NotConfigured() : AiResult<string>.Ok(reply));
        }

        public AiTextModelStatus GetTextModelStatus() =>
            canRun ? new AiTextModelStatus(true, "Qwen3-0.6B", "ready") : AiTextModelStatus.Unavailable("No tiny chat model found.");
    }
}
