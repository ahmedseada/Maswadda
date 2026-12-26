using System.Collections.Specialized;
using System.Windows;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Application.McpCards;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>MCP Tool: one tool of an MCP server the user set up, with its fields and its last answer. Only a click runs it.</summary>
public sealed class McpToolElementDefinition : ElementDefinition
{
    public override CanvasItemType Type => CanvasItemType.McpTool;
    public override string DisplayName => "MCP Tool";
    public override IReadOnlyList<string> OtherNames => ["mcp", "tool", "server", "model context protocol", "run tool", "أداة", "خادم"];
    public override string Description => "Runs a tool of your MCP servers and shows the answer";
    public override string BadgeText => "MCP";
    public override string BadgeColor => "#7C3AED";
    public override string IconKey => "IconElementMcpTool";
    public override ElementCategory Category => ElementCategory.Tools;
    public override int SliderOrder => 38;
    public override Size DefaultSize => new(380, 340);
    public override ElementCapabilities Capabilities => ElementCapabilities.Direction;
    public override string? ResourceDictionaryPath => "Elements/McpTool/McpToolElement.xaml";

    public override IPersistedElementCore? LoadCore(string? storedText) => McpToolElementCore.Load(storedText);

    protected override string? CreateInitialContent() => new McpToolElementCore().Save();

    protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) => new McpToolElementViewModel(this, model, services);
}

/// <summary>
/// The MCP Tool card: the choice of a tool, its fields, the question before a run and the answer. The run itself, its permission and
/// the stored answer are the work of <see cref="IMcpToolCardRunner"/>, which others may start too.
/// </summary>
public sealed class McpToolElementViewModel : CoreElementViewModel<McpToolElementCore>
{
    private const int LongestCard = 1_000_000;
    private const int LongestTextCard = 4_000;
    private static readonly int[] TimeLimits = [10, 30, 60, 300, 1800];

    private readonly IMcpToolCardRunner? _runner;
    private readonly IMcpClientHub? _hub;
    private readonly ISettingsService? _settings;
    private readonly IUiDeliveryBus? _bus;
    private BoardViewModel? _board;
    private IReadOnlyList<McpToolChoice> _all = [];
    private IReadOnlyList<McpToolChoice> _choices = [];
    private McpToolChoice? _marked;
    private CancellationTokenSource? _picking;
    private string _search = string.Empty;
    private bool _isLoading;
    private string? _formOf;
    private McpToolQuestion? _question;
    private string _notice = string.Empty;
    private McpAnswerView? _answer;
    private McpToolAnswer? _answerOf;
    private bool _isRunning;
    private bool _isOwnRun;
    private bool _isPreparing;
    private Task _saving = Task.CompletedTask;

    public McpToolElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
        _runner = GetAppService<IMcpToolCardRunner>();
        _hub = GetAppService<IMcpClientHub>();
        _settings = GetAppService<ISettingsService>();
        _bus = GetAppService<IUiDeliveryBus>();
        PickCommand = new AsyncRelayCommand<McpToolChoice>(c => PickAsync(c ?? Marked), onError: OnError);
        PickMarkedCommand = new AsyncRelayCommand(() => PickAsync(Marked), onError: OnError);
        MarkNextCommand = new RelayCommand(() => Mark(1), onError: OnError);
        MarkPreviousCommand = new RelayCommand(() => Mark(-1), onError: OnError);
        StopPickingCommand = new RelayCommand(StopPicking, onError: OnError);
        SaveCommand = new AsyncRelayCommand(SaveAsync, onError: OnError, allowReentrancy: true);
        RunCommand = new AsyncRelayCommand(() => RunAsync(null), onError: OnError, allowReentrancy: true);
        AllowCommand = new AsyncRelayCommand(() => RunAsync(Question?.Key), onError: OnError, allowReentrancy: true);
        DeclineCommand = new RelayCommand(() => Question = null, onError: OnError);
        CancelCommand = new RelayCommand(() => _runner?.Cancel(Id), onError: OnError);
        CopyCommand = new RelayCommand(() => CopyText(Answer?.Text, "The answer"), onError: OnError);
        MakeCardCommand = new AsyncRelayCommand(MakeCardAsync, onError: OnError);
    }

    public ICommand PickCommand { get; }

    public ICommand PickMarkedCommand { get; }

    public ICommand MarkNextCommand { get; }

    public ICommand MarkPreviousCommand { get; }

    public ICommand StopPickingCommand { get; }

    /// <summary>Saves what was typed, when a field loses the keyboard.</summary>
    public ICommand SaveCommand { get; }

    /// <summary>The user's click. The first one in a card shows <see cref="Question"/> and sends nothing.</summary>
    public ICommand RunCommand { get; }

    public ICommand AllowCommand { get; }

    public ICommand DeclineCommand { get; }

    public ICommand CancelCommand { get; }

    public ICommand CopyCommand { get; }

    public ICommand MakeCardCommand { get; }

    // ---------------------------------------------------------------- choosing the tool

    public override string ChooseLabel => HasServers ? "Choose a tool" : "Set up an MCP server";

    protected override bool TakesDrop => false;

    protected override bool NeedsTarget => !HasTool && !IsPicking;

    private bool HasServers => _settings?.Current.McpExternalServers.Count > 0;

    public bool HasTool => ElementCore.Data.HasTool;

    /// <summary>The list of tools is shown in place of the card's content.</summary>
    public bool IsPicking => _picking is not null;

    public bool ShowsTool => HasTool && !IsPicking;

    public string Search
    {
        get => _search;
        set
        {
            if (SetProperty(ref _search, value ?? string.Empty))
            {
                Filter();
            }
        }
    }

    public IReadOnlyList<McpToolChoice> Choices => _choices;

    /// <summary>The row Enter chooses.</summary>
    public McpToolChoice? Marked { get => _marked; set => SetProperty(ref _marked, value); }

    public bool IsLoading { get => _isLoading; private set => SetProperty(ref _isLoading, value); }

    public bool HasNoChoice => !IsLoading && _choices.Count == 0;

    protected override async Task ChooseAsync()
    {
        if (!HasServers)
        {
            GetAppService<AiWorkbenchViewModel>()?.OpenMcpServers();
            return;
        }

        if (_board is { IsGuestPad: true } || IsPicking)
        {
            return;
        }

        _picking = new CancellationTokenSource();
        Notice = string.Empty;
        Question = null;
        Search = string.Empty;
        NotifyTool();
        await ListAsync();
    }

    private async Task ListAsync()
    {
        IReadOnlyList<McpExternalServerSettings> servers = _settings?.Current.McpExternalServers ?? [];
        IsLoading = true;
        try
        {
            _all = _hub is null ? [] : await Task.Run(() => ReadChoices(_hub, servers));
        }
        finally
        {
            IsLoading = false;
        }

        Filter();
    }

    // Only what is known already: opening the list starts no server.
    private static List<McpToolChoice> ReadChoices(IMcpClientHub hub, IReadOnlyList<McpExternalServerSettings> servers)
    {
        ILookup<string, McpRemoteToolInfo> tools = hub.Tools.ToLookup(t => t.Server, StringComparer.OrdinalIgnoreCase);
        return [.. servers.SelectMany(s => tools[s.Name].Select(t => new McpToolChoice(t, s.Name))), .. servers.Where(s => !tools[s.Name].Any()).Select(s => new McpToolChoice(null, s.Name))];
    }

    private void Filter()
    {
        string[] words = Search.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        _choices = [.. _all.Where(c => c.Fits(words))];
        Notify(nameof(Choices), nameof(HasNoChoice));
        Marked = _choices.FirstOrDefault();
    }

    private void Mark(int step)
    {
        if (_choices.Count > 0)
        {
            Marked = _choices[Math.Clamp((Marked is null ? -1 : _choices.ToList().IndexOf(Marked)) + step, 0, _choices.Count - 1)];
        }
    }

    private async Task PickAsync(McpToolChoice? choice)
    {
        if (choice is null || _picking is not { } picking || _hub is null)
        {
            return;
        }

        if (choice.Tool is null)
        {
            IsLoading = true;
            Notice = string.Empty;
            try
            {
                AiResult<IReadOnlyList<McpRemoteToolInfo>> found = await Task.Run(() => _hub.ListServerToolsAsync(choice.Server, picking.Token));
                if (_picking == picking)
                {
                    Notice = found.Value is null ? $"“{choice.Server}” can't be reached: {found.Message}" : found.Value.Count == 0 ? $"“{choice.Server}” has no tools." : string.Empty;
                    await ListAsync();
                }
            }
            catch (OperationCanceledException)
            {
                // The list was closed.
            }
            finally
            {
                IsLoading = false;
            }

            return;
        }

        McpToolData before = ElementCore.Data;
        ElementCore.Set(before.WithTool(choice.Tool));
        StopPicking();
        if (_board is null)
        {
            await ApplyAsync(_ => { });
            return;
        }

        // The tool and the title are one undo step.
        WriteElementData();
        Model.UpdateText(TextContent, DateTimeOffset.UtcNow);
        if (Title == Definition.NewTitle || Title == before.Tool)
        {
            Model.Rename(choice.Tool.Name, DateTimeOffset.UtcNow);
        }

        RefreshFromModel();
        await _board.SaveCardsAsync($"Choose “{choice.Tool.Name}”", [Model]);
    }

    private void StopPicking()
    {
        _picking?.Cancel();
        _picking = null;
        _all = _choices = [];
        Notice = string.Empty;
        NotifyTool();
    }

    // ---------------------------------------------------------------- the fields

    public string ToolLine => $"{ElementCore.Data.Server} › {ElementCore.Data.Tool}";

    public string? ToolDescription => ElementCore.Data.Description is { Length: > 0 } text ? text : null;

    public IReadOnlyList<McpFieldViewModel> Fields { get; private set; } = [];

    /// <summary>Another card has a line into this one, so its text is offered for a field.</summary>
    public bool HasJoinedCards => JoinedCards().Any();

    private IEnumerable<CanvasItemViewModel> JoinedCards() => _board is null ? [] : _board.Connections
        .Where(c => c.Target == this).Select(c => c.Source).Where(c => c != this && c.ItemType is not (CanvasItemType.Secret or CanvasItemType.Chat)).Distinct();

    private IReadOnlyList<ActionDescriptor> FromCards(McpFieldViewModel field) => [.. JoinedCards().Select(card => new ActionDescriptor(
        $"mcp.from.{card.Id}", card.Title, new AsyncRelayCommand(() =>
        {
            field.Text = McpToolText(card);
            return SaveAsync();
        }, onError: OnError)))];

    // Of another tool, its answer is what goes on.
    private static string McpToolText(CanvasItemViewModel card)
    {
        string text = card is McpToolElementViewModel { ElementCore.Data.Answer: { } answer } ? answer.Text : card.ToPlainText();
        return text.Length <= McpToolData.MaxValue ? text : text[..McpToolData.MaxValue];
    }

    protected override void OnCoreReloaded()
    {
        McpToolData data = ElementCore.Data;
        if (_formOf != data.Schema)
        {
            _formOf = data.Schema;
            Fields = [.. McpToolForm.Read(data.Schema).Select(f => new McpFieldViewModel(f, ValueOf(f.Name), FromCards))];
            Notify(nameof(Fields));
        }
        else
        {
            foreach (McpFieldViewModel field in Fields)
            {
                field.Text = ValueOf(field.Field.Name);
            }
        }

        Notify(nameof(ToolLine), nameof(ToolDescription));
        NotifyTool();
        if (data.Answer != _answerOf)
        {
            _ = ShowAnswerAsync(data.Answer, data.Answer?.Text);
        }

        string ValueOf(string name) => data.Values.GetValueOrDefault(name, string.Empty);
    }

    protected override bool HasUnsavedEdits => base.HasUnsavedEdits || Typed() is not null;

    public override Task CommitEditsAsync()
    {
        IsEditing = false;
        return SaveAsync();
    }

    private McpToolData? Typed()
    {
        McpToolData data = ElementCore.Data;
        Dictionary<string, string> values = Fields.Where(f => f.Text.Length > 0).ToDictionary(f => f.Field.Name, f => f.Text);
        return values.Count == data.Values.Count && values.All(v => data.Values.GetValueOrDefault(v.Key) == v.Value) ? null : data with { Values = values };
    }

    // A click on Run takes the keyboard from the field first, which saves it: the run waits for that too.
    private Task SaveAsync()
    {
        if (Typed() is { } typed)
        {
            McpToolData before = ElementCore.Data;
            ElementCore.Set(typed);
            Question = null;
            _saving = StoreAsync(_saving, before, ElementCore.Data);
        }

        return _saving;
    }

    private async Task StoreAsync(Task previous, McpToolData before, McpToolData after)
    {
        await previous.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext); // it has told about its own failure
        await PersistAsync();
        if (_runner is not null)
        {
            await _runner.KeepPermissionAsync(Id, before, after);
        }
    }

    // ---------------------------------------------------------------- the run

    public bool IsRunning
    {
        get => _isRunning;
        private set
        {
            if (SetProperty(ref _isRunning, value))
            {
                Notify(nameof(CanRun));
            }
        }
    }

    public bool CanRun => !IsRunning && Question is null;

    /// <summary>What the user must allow first. Nothing was sent.</summary>
    public McpToolQuestion? Question
    {
        get => _question;
        private set
        {
            if (SetProperty(ref _question, value))
            {
                Notify(nameof(HasQuestion), nameof(QuestionTitle), nameof(QuestionNote), nameof(CanRun));
            }
        }
    }

    public bool HasQuestion => Question is not null;

    public string QuestionTitle => Question is { } q ? $"Run “{q.Tool}” on “{q.Server}”?" : string.Empty;

    public string? QuestionNote => Question is not { } q ? null : string.Join(' ', new[]
    {
        q.IsDestructive ? "The server says that this tool can delete or change things." : string.Empty,
        q.IsChanged ? "This is not what you allowed before." : string.Empty,
        q.Secrets.Count > 0 ? $"The server gets the value of {string.Join(", ", q.Secrets.Select(s => "{{" + s + "}}"))}." : string.Empty
    }.Where(t => t.Length > 0)) is { Length: > 0 } text ? text : null;

    public string Notice
    {
        get => _notice;
        private set
        {
            if (SetProperty(ref _notice, value))
            {
                Notify(nameof(HasNotice));
            }
        }
    }

    public bool HasNotice => Notice.Length > 0;

    private async Task RunAsync(string? allowed)
    {
        if (_runner is null || _board is { IsGuestPad: true } || IsRunning || !HasTool)
        {
            return;
        }

        IsRunning = _isOwnRun = true;
        McpToolRunResult result;
        try
        {
            Notice = string.Empty;
            await SaveAsync();
            Question = null;
            result = await _runner.RunAsync(Id, allowed: allowed);
        }
        finally
        {
            IsRunning = _isOwnRun = false;
        }

        await FinishAsync(result);
    }

    // A run that something else started: the card shows it too.
    private void OnRunChanged(McpToolRunChange change)
    {
        if (change.CardId == Id && !_isOwnRun && _bus is not null)
        {
            _ = _bus.RunOnUiAsync(async () =>
            {
                IsRunning = _runner?.IsRunning(Id) == true;
                if (change.Ended is { } result)
                {
                    await FinishAsync(result);
                }
            });
        }
    }

    private async Task FinishAsync(McpToolRunResult result)
    {
        Notice = result.Question is null ? result.Error ?? string.Empty : string.Empty;
        Question = result.Question;
        if (result.Updated is { } updated && updated.Server == ElementCore.Data.Server && updated.Tool == ElementCore.Data.Tool)
        {
            ElementCore.Set(updated);
            WriteElementData();
            Model.UpdateText(TextContent, DateTimeOffset.UtcNow);
            OnCoreReloaded();
        }

        if (result.Answer is { } answer)
        {
            // The runner has stored it; it is no step of the pad's undo.
            ElementCore.Set(ElementCore.Data with { Answer = answer });
            WriteElementData();
            Model.UpdateText(TextContent, DateTimeOffset.UtcNow);
            await ShowAnswerAsync(ElementCore.Data.Answer, result.Text);
        }
    }

    // ---------------------------------------------------------------- the answer

    public McpAnswerView? Answer => _answer;

    public bool HasAnswer => _answer is not null;

    /// <summary>The answer is being read and formatted.</summary>
    public bool IsPreparing { get => _isPreparing; private set => SetProperty(ref _isPreparing, value); }

    public string? AnswerMarkdown => _answer is { IsMarkdown: true } ? _answer.Text : null;

    public string AnswerNote => _answer is not { Answer: var a } ? string.Empty
        : a.AtUtc.ToLocalTime().ToString(a.AtUtc.ToLocalTime().Date == DateTime.Today ? "t" : "g") + (_answer.Text.Length < a.Length ? $" · the first {_answer.Text.Length:N0} of {a.Length:N0} characters" : string.Empty);

    public string AnswerToolTip => _answer is { Answer: var a } ? $"{a.AtUtc.ToLocalTime():G} · {a.Milliseconds:N0} ms · {a.Length:N0} characters" : string.Empty;

    private async Task ShowAnswerAsync(McpToolAnswer? answer, string? text)
    {
        _answerOf = answer;
        McpAnswerView? view = null;
        if (answer is not null && text is not null)
        {
            IsPreparing = true;
            view = await Task.Run(() => new McpAnswerView(answer, text));
            if (_answerOf != answer)
            {
                return; // a newer one came
            }
        }

        IsPreparing = false;
        _answer = view;
        Notify(nameof(Answer), nameof(HasAnswer), nameof(AnswerMarkdown), nameof(AnswerNote), nameof(AnswerToolTip));
    }

    private async Task MakeCardAsync()
    {
        if (_answer is not { } answer || _board is not { IsGuestPad: false } board)
        {
            return;
        }

        bool isCut = answer.Text.Length > LongestCard;
        string text = isCut ? answer.Text[..LongestCard] : answer.Text;
        CanvasItemType type = answer.Language == "text" && text.Length <= LongestTextCard ? CanvasItemType.Text : CanvasItemType.Code;
        Point at = board.FreeSpotBeside(this, type);
        await board.RunAsOneStepAsync("Card from an answer", () =>
            board.CreateElementAtAsync(type, at.X, at.Y, title: Title, textContent: text, codeLanguage: type == CanvasItemType.Code ? answer.Language : null, enterEditMode: false));
        if (isCut)
        {
            Notifications.Publish("Card made", $"It has the first {LongestCard:N0} characters of the answer.", ToastSeverity.Success, NotificationCategory.Feature);
        }
    }

    // ---------------------------------------------------------------- the card

    public override void ApplyBoardSettings(ElementBoardSettings settings)
    {
        base.ApplyBoardSettings(settings);
        if (_board is not null || Host?.CreateActionContext().Board is not { } board)
        {
            return;
        }

        _board = board;
        board.Connections.CollectionChanged += OnLinesChanged;
        if (_runner is not null)
        {
            _runner.Changed += OnRunChanged;
            IsRunning = _runner.IsRunning(Id);
        }

        if (_settings is not null)
        {
            _settings.SettingsChanged += OnSettingsChanged;
        }
    }

    protected override void OnDisposing()
    {
        if (_board is not null)
        {
            _board.Connections.CollectionChanged -= OnLinesChanged;
        }

        if (_runner is not null)
        {
            _runner.Changed -= OnRunChanged; // the run goes on and its answer goes into the stored card
        }

        if (_settings is not null)
        {
            _settings.SettingsChanged -= OnSettingsChanged;
        }

        _picking?.Cancel();
        base.OnDisposing();
    }

    protected override void ContributeActions(ActionList actions, ElementActionContext context)
    {
        base.ContributeActions(actions, context);
        AddChooseAction(actions);
        if (!HasTool)
        {
            return;
        }

        actions.Add(new ActionDescriptor("mcp.run", "Run Tool", RunCommand)
        {
            Group = ActionGroups.Element, Order = 0, Placement = ActionPlacement.Popover | ActionPlacement.ContextMenu, IsEnabled = CanRun, ToolTip = "Runs the tool once (Ctrl+Enter in the card)"
        });
        actions.Add("mcp.choose", "Choose Another Tool…", ChooseCommand, ActionGroups.Element, 1, ActionPlacement.ContextMenu);
        actions.Add(new ActionDescriptor("mcp.timeout", "Time Limit")
        {
            Group = ActionGroups.Element, Order = 2, Placement = ActionPlacement.ContextMenu,
            Children = [.. TimeLimits.Select(s => new ActionDescriptor($"mcp.timeout.{s}", s < 60 ? $"{s} seconds" : s == 60 ? "1 minute" : $"{s / 60} minutes",
                CoreCommand(c => c.Set(c.Data with { TimeoutSeconds = s }), "Time Limit")) { IsChecked = ElementCore.Data.TimeoutSeconds == s })]
        });
    }

    protected override string ContentName => "its tool, its fields and the answer";

    protected override void StopWork()
    {
        base.StopWork();
        _runner?.Cancel(Id);
        StopPicking();
        Question = null;
    }

    private void OnLinesChanged(object? sender, NotifyCollectionChangedEventArgs e) => Notify(nameof(HasJoinedCards));

    private void OnSettingsChanged(AppSettings settings) => _ = _bus?.RunOnUiAsync(() => Notify(nameof(ChooseLabel)));

    private void NotifyTool()
    {
        Notify(nameof(HasTool), nameof(IsPicking), nameof(ShowsTool));
        NotifyTarget();
    }

    private void OnError(Exception ex) => Notifications.ReportCrash("MCP Tool", ex);
}
