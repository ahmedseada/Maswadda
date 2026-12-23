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
        string raw = "Sure! ```json\n{'steps':[{'action':'format.color','target':'code','args':{'color':'Red'}}],}\n```";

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
    public void Validator_RejectsUnsafeActions(string action)
    {
        BoardCommandValidation result = BoardCommandValidator.ValidateJson(
            "{\"steps\":[{\"action\":\"" + action + "\",\"target\":{\"scope\":\"all\"}}]}");

        Assert.False(result.IsValid);
        Assert.True(result.IsUnsafe);
        Assert.Contains("not allowed", result.Errors[0]);
    }

    [Theory]
    [InlineData("""{"steps":[{"action":"card.explode","target":{"scope":"all"}}]}""", "not an action")]
    [InlineData("""{"steps":[{"action":"card.move","args":{"direction":"left"}}]}""", "no target")]
    [InlineData("""{"steps":[{"action":"card.move","target":{"scope":"all"},"args":{"direction":"sideways"}}]}""", "not a valid direction")]
    [InlineData("""{"steps":[{"action":"card.move","target":{"scope":"all"},"args":{"direction":"left","distance":99999}}]}""", "from 10 to 4000")]
    [InlineData("""{"steps":[{"action":"format.color","target":{"scope":"all"},"args":{"color":"sparkly"}}]}""", "not a colour")]
    [InlineData("""{"steps":[{"action":"card.fold","target":{"scope":"nearby"}}]}""", "Unknown target scope")]
    [InlineData("""{"steps":[{"action":"card.fold","target":{"scope":"all","type":"spaceship"}}]}""", "Unknown card type")]
    [InlineData("""{"steps":[{"action":"pad.folder.create","args":{}}]}""", "“name” is required")]
    [InlineData("""{"steps":[]}""", "no steps")]
    [InlineData("""[1,2]""", "must be a JSON object")]
    public void Validator_RejectsUnknownOrMalformedPlans(string json, string expectedError)
    {
        BoardCommandValidation result = BoardCommandValidator.ValidateJson(json);

        Assert.False(result.IsValid);
        Assert.False(result.IsUnsafe);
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

    // ---------- Grammar fallback ----------

    [Theory]
    [InlineData("move all tasks to the right", BoardCommandCatalog.Move, "direction=right", BoardCommandScope.All, null, BoardCommandTaskFilter.Tasks)]
    [InlineData("Please move the selected cards up by 100 px", BoardCommandCatalog.Move, "distance=100", BoardCommandScope.Selected, null, BoardCommandTaskFilter.None)]
    [InlineData("shift code cards 300px left", BoardCommandCatalog.Move, "distance=300", BoardCommandScope.All, CanvasItemType.Code, BoardCommandTaskFilter.None)]
    [InlineData("colour the selected cards red", BoardCommandCatalog.Color, "color=red", BoardCommandScope.Selected, null, BoardCommandTaskFilter.None)]
    [InlineData("color all notes #1e90ff", BoardCommandCatalog.Color, "color=#1E90FF", BoardCommandScope.All, CanvasItemType.Text, BoardCommandTaskFilter.None)]
    [InlineData("set the border of the selected cards to blue", BoardCommandCatalog.Color, "part=border", BoardCommandScope.Selected, null, BoardCommandTaskFilter.None)]
    [InlineData("reset the colour of all cards", BoardCommandCatalog.Color, "color=none", BoardCommandScope.All, null, BoardCommandTaskFilter.None)]
    [InlineData("fold all code cards", BoardCommandCatalog.Fold, "state=fold", BoardCommandScope.All, CanvasItemType.Code, BoardCommandTaskFilter.None)]
    [InlineData("expand everything", BoardCommandCatalog.Fold, "state=unfold", BoardCommandScope.All, null, BoardCommandTaskFilter.None)]
    [InlineData("mark the selected cards as done", BoardCommandCatalog.Task, "state=done", BoardCommandScope.Selected, null, BoardCommandTaskFilter.None)]
    [InlineData("mark all images as tasks", BoardCommandCatalog.Task, "state=task", BoardCommandScope.All, CanvasItemType.Image, BoardCommandTaskFilter.None)]
    [InlineData("make all images tasks", BoardCommandCatalog.Task, "state=task", BoardCommandScope.All, CanvasItemType.Image, BoardCommandTaskFilter.None)]
    [InlineData("complete all open tasks", BoardCommandCatalog.Task, "state=done", BoardCommandScope.All, null, BoardCommandTaskFilter.OpenTasks)]
    [InlineData("arrange the selected cards in a grid", BoardCommandCatalog.Arrange, "layout=grid", BoardCommandScope.Selected, null, BoardCommandTaskFilter.None)]
    [InlineData("line up all notes vertically", BoardCommandCatalog.Arrange, "layout=column", BoardCommandScope.All, CanvasItemType.Text, BoardCommandTaskFilter.None)]
    [InlineData("link the selected cards", BoardCommandCatalog.Connect, "mode=chain", BoardCommandScope.Selected, null, BoardCommandTaskFilter.None)]
    [InlineData("connect the selected cards to the first one", BoardCommandCatalog.Connect, "mode=hub", BoardCommandScope.Selected, null, BoardCommandTaskFilter.None)]
    [InlineData("create a task list from this note", BoardCommandCatalog.ToTaskList, null, BoardCommandScope.Selected, null, BoardCommandTaskFilter.None)]
    [InlineData("turn the note into a checklist", BoardCommandCatalog.ToTaskList, null, BoardCommandScope.Selected, CanvasItemType.Text, BoardCommandTaskFilter.None)]
    public void Grammar_CoversCommonPhrasings(
        string request,
        string action,
        string? arg,
        BoardCommandScope scope,
        CanvasItemType? type,
        BoardCommandTaskFilter filter)
    {
        BoardCommandStep step = Assert.Single(ParseValid(request));

        Assert.Equal(action, step.Action);
        Assert.NotNull(step.Target);
        Assert.Equal(scope, step.Target.Scope);
        Assert.Equal(type, step.Target.ItemType);
        Assert.Equal(filter, step.Target.TaskFilter);
        if (arg is not null)
        {
            string[] kv = arg.Split('=');
            Assert.Equal(kv[1], step.Args.GetString(kv[0]));
        }
    }

    [Fact]
    public void Grammar_ParsesFolderAndCardCreation()
    {
        BoardCommandStep folder = Assert.Single(ParseValid("make a folder called \"Research\" with pads Physics, Notes and Ideas"));
        Assert.Equal(BoardCommandCatalog.CreateFolder, folder.Action);
        Assert.Equal("Research", folder.Args.GetString("name"));
        Assert.Equal(new[] { "Physics", "Notes", "Ideas" }, folder.Args.GetList("pads"));

        BoardCommandStep current = Assert.Single(ParseValid("create a folder named Archive with this pad"));
        Assert.Equal(new[] { "current" }, current.Args.GetList("pads"));

        BoardCommandStep card = Assert.Single(ParseValid("add a task list called Groceries: milk, eggs and bread"));
        Assert.Equal(BoardCommandCatalog.Create, card.Action);
        Assert.Equal("tasklist", card.Args.GetString("type"));
        Assert.Equal("Groceries", card.Args.GetString("title"));
        Assert.Equal("milk\neggs\nbread", card.Args.GetString("text"));
    }

    [Fact]
    public void Grammar_ChainsClauses_AndThemRefersToThePreviousCards()
    {
        IReadOnlyList<BoardCommandStep> steps = ParseValid("fold all code cards and colour them blue");

        Assert.Equal(2, steps.Count);
        Assert.Equal(BoardCommandCatalog.Fold, steps[0].Action);
        Assert.Equal(BoardCommandCatalog.Color, steps[1].Action);
        Assert.Equal(steps[0].Target, steps[1].Target);
    }

    [Theory]
    [InlineData("delete all tasks")]
    [InlineData("remove the selected cards")]
    [InlineData("please wipe everything")]
    public void Grammar_RefusesDestructiveRequests(string request)
    {
        BoardCommandGrammarResult result = BoardCommandGrammar.Parse(request);

        Assert.Equal(BoardCommandGrammarStatus.Refused, result.Status);
    }

    [Fact]
    public void Grammar_AsksInsteadOfGuessing()
    {
        Assert.Equal(BoardCommandGrammarStatus.NeedsClarification, BoardCommandGrammar.Parse("make a folder called Research with these pads").Status);
        Assert.Equal(BoardCommandGrammarStatus.NoMatch, BoardCommandGrammar.Parse("colour all risks red").Status);
        Assert.Equal(BoardCommandGrammarStatus.NoMatch, BoardCommandGrammar.Parse("move cards right").Status);
        Assert.Equal(BoardCommandGrammarStatus.NoMatch, BoardCommandGrammar.Parse("write me a poem").Status);
    }

    // ---------- Planner ----------

    [Fact]
    public async Task Planner_UsesGrammarWithoutCallingTheModel()
    {
        var model = new FakeTextAssistant(canRun: true, reply: "{}");
        var planner = new BoardCommandPlanner(model);

        BoardCommandOutcome outcome = await planner.PlanAsync("fold all code cards", Board().CaptureState());

        Assert.Equal(BoardCommandOutcomeKind.Plan, outcome.Kind);
        Assert.Equal(BoardCommandPlanSource.Grammar, outcome.Plan!.Source);
        Assert.Equal(0, model.Calls);
    }

    [Fact]
    public async Task Planner_WithoutModel_ClarifiesWithGrammarNote()
    {
        var planner = new BoardCommandPlanner(new FakeTextAssistant(canRun: false, reply: null));

        BoardCommandOutcome outcome = await planner.PlanAsync("colour all risks red", Board().CaptureState());

        Assert.Equal(BoardCommandOutcomeKind.Clarify, outcome.Kind);
        Assert.Contains("built-in grammar", outcome.Note);
        Assert.NotEmpty(outcome.Suggestions);
    }

    [Fact]
    public async Task Planner_SendsAStructuredPersonaFreeRequest_AndValidatesTheModelPlan()
    {
        var model = new FakeTextAssistant(canRun: true,
            reply: """{"steps":[{"action":"format.color","target":{"scope":"all","titleContains":"risk"},"args":{"color":"red"}}]}""");
        var planner = new BoardCommandPlanner(model);

        BoardCommandOutcome outcome = await planner.PlanAsync("colour all risks red", Board().CaptureState());

        Assert.Equal(BoardCommandOutcomeKind.Plan, outcome.Kind);
        Assert.Equal(BoardCommandPlanSource.Model, outcome.Plan!.Source);
        Assert.Equal("risk", outcome.Plan.Steps[0].Target!.TitleContains);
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
    [InlineData("""{"steps":[{"action":"card.teleport","target":{"scope":"all"}}]}""", BoardCommandOutcomeKind.Clarify)]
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
        BoardCommandPlan plan = PlanFor("fold all code cards");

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
        BoardCommandPlan plan = PlanFor("move all tasks to the right then colour them red");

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

        BoardCommandPreview noSelection = BoardCommandPreviewBuilder.Build(PlanFor("colour the selected cards red"), board.CaptureState()!);
        BoardCommandPreview unknownPad = BoardCommandPreviewBuilder.Build(PlanFor("make a folder called Lab with pads Chemistry"), board.CaptureState()!);
        BoardCommandPreview noVideos = BoardCommandPreviewBuilder.Build(PlanFor("fold all videos"), board.CaptureState()!);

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

        BoardCommandPreview preview = BoardCommandPreviewBuilder.Build(PlanFor("create a task list from this note"), board.CaptureState()!);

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
        BoardCommandPlan plan = PlanFor("colour the selected cards blue then create a task list from this note");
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
            PlanFor("make a folder called Research with pads Physics and this pad"), board.CaptureState()!);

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
            PlanFor("colour the selected cards blue then create a task list from this note"), before);

        BoardCommandRunResult result = await new BoardCommandExecutor().ExecuteAsync(preview, board);

        Assert.False(result.Succeeded);
        Assert.StartsWith("Nothing was changed", result.Message);
        Assert.Equal(before.Items, board.CaptureState()!.Items);
    }

    [Fact]
    public async Task Executor_RefusesAPreviewOfAnotherPad()
    {
        FakeSurface board = Board();
        BoardCommandPreview preview = BoardCommandPreviewBuilder.Build(PlanFor("fold all code cards"), board.CaptureState()!);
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

    private static IReadOnlyList<BoardCommandStep> ParseValid(string request)
    {
        BoardCommandGrammarResult grammar = BoardCommandGrammar.Parse(request);
        Assert.Equal(BoardCommandGrammarStatus.Matched, grammar.Status);
        BoardCommandValidation validation = BoardCommandValidator.Validate(grammar.Plan!);
        Assert.True(validation.IsValid, string.Join("; ", validation.Errors));
        return validation.Steps;
    }

    private static BoardCommandPlan PlanFor(string request) =>
        new(request, ParseValid(request), BoardCommandPlanSource.Grammar);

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
