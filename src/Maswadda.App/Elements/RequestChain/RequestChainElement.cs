using System.Collections;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.Behaviors;
using Maswadda.App.ViewModels;
using Maswadda.Application.ApiRequests;
using Maswadda.Application.Automation;
using Maswadda.Application.Elements;
using Maswadda.Application.RequestChains;
using Maswadda.Application.Variables;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;

namespace Maswadda.App.Elements;

/// <summary>Several requests that do one task together.</summary>
public sealed class RequestChainElementDefinition : ElementDefinition
{
    public override CanvasItemType Type => CanvasItemType.RequestChain;
    public override string DisplayName => "Request Chain";
    public override IReadOnlyList<string> OtherNames => ["api flow", "requests in a row", "api test", "scenario", "collection", "http steps", "سلسلة طلبات", "طلبات متتابعة"];
    public override string Description => "Several requests in a row: each one can use a part of an earlier answer. It runs only by your click";
    public override string BadgeColor => "#0F766E";
    public override string IconKey => "IconElementRequestChain";
    public override ElementCategory Category => ElementCategory.Tools;
    public override int SliderOrder => 29;
    public override Size DefaultSize => new(420, 380);
    public override string? ResourceDictionaryPath => "Elements/RequestChain/RequestChainElement.xaml";

    public override IPersistedElementCore? LoadCore(string? storedText) => RequestChainElementCore.Load(storedText);

    protected override string? CreateInitialContent() => new RequestChainElementCore().Save();

    protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) => new RequestChainElementViewModel(this, model, services);
}

/// <summary>
/// The steps of the card and its run. Only the user's click starts one: loading, pasting, undo, copying, an agent and a guest never do.
/// The run is off the window's thread (<see cref="ChainRun"/>); the card looks at it a few times a second. It ends with the card's view, so
/// with its pad. Answers and kept values are only in memory, and shown without their secrets.
/// </summary>
public sealed class RequestChainElementViewModel : CoreElementViewModel<RequestChainElementCore>, ITakesCards
{
    private const string AnswerPart = "Answer";
    private const string SentPart = "Sent";
    private const string RequestPart = "Request";
    private const string RulesPart = "Rules";

    private static readonly TimeSpan LookEvery = TimeSpan.FromMilliseconds(200);

    private readonly Dictionary<string, ChainStepResult> _results = [];
    private readonly ElementServices _services;
    private ChainMemory _memory = new();
    private Task _formSaving = Task.CompletedTask;
    private CancellationTokenSource? _stop;
    private BoardViewModel? _board;
    private List<CanvasItemViewModel> _cards = [];
    private string? _selected;
    private ApiRequestElementViewModel? _form;
    private string? _formText;
    private ChainRulesForm? _rules;
    private IReadOnlyList<ChainAnswerRow>? _answerRows;
    private object? _reading;
    private string? _typedTable;
    private bool _isTableShown;
    private bool _hasFailed;
    private string? _notice;

    public RequestChainElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
        _services = services;
        Parts = [.. new[] { AnswerPart, SentPart, RequestPart, RulesPart }.Select(label => new ApiSectionViewModel(label, SelectPart))];
        RunCommand = new AsyncRelayCommand(() => RunAsync(new ChainOptions()), () => CanShowRun, OnError);
        StopCommand = new RelayCommand(Stop, () => IsRunning, OnError);
        AddRequestCommand = new AsyncRelayCommand(AddRequestAsync, () => CanChange, OnError);
        AddCardsCommand = new AsyncRelayCommand(ChooseCardsAsync, () => CanChange, OnError);
        ToggleTableCommand = new AsyncRelayCommand(ToggleTableAsync, () => CanChange, OnError);
        SelectCommand = new AsyncRelayCommand<ChainStepRow>(row => row is null ? Task.CompletedTask : SelectAsync(row.IsSelected ? null : row.Id), onError: OnError, allowReentrancy: true);
        CloseCommand = new AsyncRelayCommand(() => SelectAsync(null), onError: OnError);
        KeepCommand = new AsyncRelayCommand<ChainAnswerRow>(KeepOrForgetAsync, _ => CanChange, OnError);
        ForgetKeepCommand = new AsyncRelayCommand<ChainKeepRow>(row => row is null ? Task.CompletedTask : ForgetKeepAsync(row.Keep), _ => CanChange, OnError);
        SaveTypedCommand = new AsyncRelayCommand(SaveTypedAsync, onError: OnError, allowReentrancy: true);
        ReorderCommand = new AsyncRelayCommand<DropRequest>(ReorderAsync, r => CanChange && r is { Payload: ChainStepRow, Target: ChainStepRow }, OnError);
    }

    public ICommand RunCommand { get; }

    /// <summary>Ends the run at once, also while a step waits.</summary>
    public ICommand StopCommand { get; }

    public ICommand AddRequestCommand { get; }

    public ICommand AddCardsCommand { get; }

    public ICommand ToggleTableCommand { get; }

    /// <summary>Opens the parts of a step below the lines, and closes them.</summary>
    public ICommand SelectCommand { get; }

    public ICommand CloseCommand { get; }

    /// <summary>The click on a value of an answer.</summary>
    public ICommand KeepCommand { get; }

    public ICommand ForgetKeepCommand { get; }

    /// <summary>Saves the rules and the table that were typed.</summary>
    public ICommand SaveTypedCommand { get; }

    public ICommand ReorderCommand { get; }

    public ObservableCollection<ChainStepRow> Rows { get; } = [];

    public bool IsEmpty => Rows.Count == 0;

    public bool IsRunning => _stop is not null;

    public bool CanShowRun => !IsRunning && !IsEmpty && !IsHeld && IsOwn && Runner is not null;

    public bool CanEdit => CanChange;

    /// <summary>How the last run ended, or what a running one does.</summary>
    public string? Notice
    {
        get => _notice;
        private set
        {
            if (SetProperty(ref _notice, value))
            {
                OnPropertyChanged(nameof(HasNotice));
            }
        }
    }

    public bool HasNotice => !string.IsNullOrEmpty(Notice);

    public bool HasFailed
    {
        get => _hasFailed;
        private set => SetProperty(ref _hasFailed, value);
    }

    // ---- the opened step

    /// <summary>Answer, Sent, Request and Rules.</summary>
    public IReadOnlyList<ApiSectionViewModel> Parts { get; }

    public bool HasSelection => _selected is not null;

    public string Part => Parts.FirstOrDefault(p => p.IsSelected)?.Label ?? AnswerPart;

    public bool IsAnswerShown => HasSelection && Part == AnswerPart;

    public bool IsSentShown => HasSelection && Part == SentPart;

    public bool IsRequestShown => HasSelection && Part == RequestPart;

    public bool IsRulesShown => HasSelection && Part == RulesPart;

    private ChainStepResult? Result => _selected is { } id ? _results.GetValueOrDefault(id) : null;

    /// <summary>Why the step failed; empty when it did not.</summary>
    public string Problem => Result is { Mark: ChainMark.Failed or ChainMark.Running } result ? result.Problem ?? string.Empty : string.Empty;

    public bool HasProblem => Problem.Length > 0;

    /// <summary>The status, the time and the size of the answer.</summary>
    public string AnswerSummary => Result?.Answer is { } answer
        ? (Problem.StartsWith($"{answer.Status} {answer.Reason}".Trim(), StringComparison.Ordinal) ? string.Empty : $"{answer.Status} {answer.Reason}".Trim() + " · ") + ChainStepRow.Time(answer.Milliseconds)
         : HasProblem ? "No answer" : "It has not run yet";

    public string AnswerNote => _memory.Mask(Result?.Answer?.Note);

    public bool HasAnswerNote => AnswerNote.Length > 0;

    /// <summary>Null while the answer is read in the background.</summary>
    public IReadOnlyList<ChainAnswerRow>? AnswerRows => _answerRows;

    public bool IsReading => _reading is not null;

    /// <summary>The request as it went out, with the names of secrets in place of them.</summary>
    public string SentText => Result is { Sent.Length: > 0 } result ? ApiAnswerViewModel.Shorten(result.Sent) : "It has not run yet";

    /// <summary>The form of a request that is written in the chain; null for a step that is a card.</summary>
    public ApiRequestElementViewModel? Form => _form;

    public bool HasForm => _form is not null;

    public string CardText => Step is { Card: { } id } ? CardOf(id) is { } card ? $"This step sends the card “{card.Title}” as it is. Change the request there." : "Its API Request card is not on this pad any more." : string.Empty;

    public ChainRulesForm? Rules => _rules;

    // ---- the table

    public bool IsTableShown => _isTableShown || Data.Table.Length > 0;

    /// <summary>Names in the first line, then one run for each line.</summary>
    public string Table
    {
        get => _typedTable ?? Data.Table;
        set
        {
            if (!IsHeld && value != Table)
            {
                _typedTable = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(TableText));
            }
        }
    }

    public string TableText => ChainTable.Read(Table) is var table && table.Problem() is { } problem ? problem : table.Rows.Count switch { 0 => "One run for each line", 1 => "1 run", var rows => $"{rows} runs, one for each line" };

    /// <summary>Requests name servers and hold keys: no model and no agent reads them.</summary>
    public override string? AiContextText => null;

    protected override string ContentName => "its steps, their saved tokens and the answers";

    protected override bool SwitchesToLeftToRightWhenCodeTyped => false;

    protected override bool HasUnsavedEdits => base.HasUnsavedEdits || _typedTable is not null;

    private ChainData Data => ElementCore.Data;

    private ChainStep? Step => Data.Steps.FirstOrDefault(s => s.Id == _selected);

    private RequestChainRunner? Runner => GetAppService<RequestChainRunner>();

    private bool IsOwn => Host is BoardViewModel { IsGuestPad: false };

    private bool CanChange => !IsRunning && !IsHeld && IsOwn;

    public override async Task CommitEditsAsync()
    {
        IsEditing = false;
        await SaveTypedAsync();
    }

    protected override void OnCoreReloaded()
    {
        if (_selected is not null && Step is null)
        {
            _selected = null;
        }

        _typedTable = null;
        foreach (string gone in _results.Keys.Except(Data.Steps.Select(s => s.Id)).ToList())
        {
            _results.Remove(gone);
        }

        ShowRows();
        ShowStep();
        NotifyAll();
    }

    /// <summary>Clear ends a run and forgets what it kept.</summary>
    protected override void StopWork()
    {
        base.StopWork();
        Stop();
        _stop = null;
        _results.Clear();
        _memory = new ChainMemory();
        _isTableShown = false;
        (Notice, HasFailed) = (null, false);
    }

    protected override void OnDisposing()
    {
        Stop();
        DropForm();
        if (_board is not null)
        {
            _board.Items.CollectionChanged -= OnBoardItemsChanged;
        }

        _cards.ForEach(c => c.PropertyChanged -= OnCardChanged);
        base.OnDisposing();
    }

    // ---------------------------------------------------------------- the steps

    private void ShowRows()
    {
        IReadOnlyList<ChainStep> steps = Data.Steps;
        if (!Rows.Select(r => r.Id).SequenceEqual(steps.Select(s => s.Id)))
        {
            Dictionary<string, ChainStepRow> known = Rows.ToDictionary(r => r.Id);
            Rows.Clear();
            foreach (ChainStep step in steps)
            {
                Rows.Add(known.GetValueOrDefault(step.Id) ?? new ChainStepRow(step.Id, ActionsOf(step.Id)));
            }
        }

        for (int i = 0; i < steps.Count; i++)
        {
            (ChainStepRow row, ChainStep step) = (Rows[i], steps[i]);
            (row.Number, row.Method, row.Name, row.IsOn, row.IsSelected) = (i + 1, MethodOf(step), NameOf(step), step.On, step.Id == _selected);
            row.Show(_results.GetValueOrDefault(step.Id));
        }

        WatchCards();
    }

    public override void ApplyBoardSettings(ElementBoardSettings settings)
    {
        base.ApplyBoardSettings(settings);
        if (_board is null && Host is BoardViewModel board)
        {
            _board = board;
            board.Items.CollectionChanged += OnBoardItemsChanged;
            ShowRows();
            ShowStep();
        }
    }

    /// <summary>The pad loads its cards one by one, so the cards of the steps can come after this one.</summary>
    private void OnBoardItemsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Reset || IsUsed(e.NewItems) || IsUsed(e.OldItems))
        {
            ShowRows();
            NotifyStep();
        }

        bool IsUsed(IList? cards) => cards?.OfType<CanvasItemViewModel>().Any(c => c.ItemType == CanvasItemType.ApiRequest && Data.Steps.Any(s => s.Card == c.Id)) == true;
    }

    /// <summary>A renamed or changed API Request card is shown on its line at once.</summary>
    private void WatchCards()
    {
        List<CanvasItemViewModel> cards = IsDisposed ? [] : [.. Data.Steps.Where(s => s.Card is not null).Select(s => CardOf(s.Card!.Value)).OfType<CanvasItemViewModel>().Distinct()];
        foreach (CanvasItemViewModel old in _cards.Except(cards).ToList())
        {
            old.PropertyChanged -= OnCardChanged;
        }

        foreach (CanvasItemViewModel card in cards.Except(_cards))
        {
            card.PropertyChanged += OnCardChanged;
        }

        _cards = cards;
    }

    private void OnCardChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(Title) or nameof(TextContent))
        {
            ShowRows();
        }
    }

    private CanvasItemViewModel? CardOf(Guid id) => (Host as BoardViewModel)?.Items.FirstOrDefault(i => i.Id == id && i.ItemType == CanvasItemType.ApiRequest);

    private string MethodOf(ChainStep step) => step.Request?.Method ?? (step.Card is { } id && CardOf(id) is { } card ? ApiRequestElementCore.Load(card.TextContent).Data.Method : "?");

    private string NameOf(ChainStep step) => step.Name.Length > 0 ? step.Name
        : step.Card is { } id ? CardOf(id)?.Title ?? "A card that is not on this pad"
        : step.Request is { Address.Length: > 0 } request ? request.Address : "New request";

    private IEnumerable<ActionDescriptor> ActionsOf(string id)
    {
        int index = Data.Steps.ToList().FindIndex(s => s.Id == id);
        if (!IsOwn || index < 0)
        {
            yield break;
        }

        ChainStep step = Data.Steps[index];
        yield return One("only", "Run Only This", () => RunAsync(new ChainOptions { Only = id }), step.On && CanShowRun);
        yield return One("from", "Run from Here", () => RunAsync(new ChainOptions { From = id }), step.On && CanShowRun);
        yield return One("on", step.On ? "Switch Off" : "Switch On", () => ChangeStepAsync(id, s => s with { On = !s.On }), CanChange);
        yield return One("copy", "Duplicate", () => DuplicateAsync(id), CanChange && Data.Steps.Count < ChainRules.MaxSteps);
        yield return One("up", "Move Up", () => MoveAsync(id, index - 1), CanChange && index > 0);
        yield return One("down", "Move Down", () => MoveAsync(id, index + 1), CanChange && index < Data.Steps.Count - 1);
        yield return One("remove", "Remove", () => RemoveAsync(id), CanChange);

        ActionDescriptor One(string name, string label, Func<Task> act, bool isEnabled) =>
            new($"chain.step.{name}", label, new AsyncRelayCommand(act, onError: OnError)) { Group = name is "only" or "from" ? "run" : "step", IsEnabled = isEnabled, IsDestructive = name == "remove" };
    }

    private Task SetStepsAsync(IEnumerable<ChainStep> steps)
    {
        List<ChainStep> next = [.. steps];
        return CanChange ? ApplyAsync(core => core.Set(core.Data with { Steps = next })) : Task.CompletedTask;
    }

    private async Task ChangeStepAsync(string id, Func<ChainStep, ChainStep> change)
    {
        await SaveTypedAsync();
        await SetStepsAsync(Data.Steps.Select(s => s.Id == id ? change(s) : s));
    }

    private async Task AddRequestAsync()
    {
        if (!CanChange || !HasRoom(1))
        {
            return;
        }

        await SaveTypedAsync();
        var step = new ChainStep { Request = new ApiRequestData() };
        await SetStepsAsync(Data.Steps.Append(step));
        await SelectAsync(step.Id, RequestPart);
    }

    private async Task DuplicateAsync(string id)
    {
        int at = Data.Steps.ToList().FindIndex(s => s.Id == id);
        if (!CanChange || at < 0 || !HasRoom(1))
        {
            return;
        }

        await SaveTypedAsync();
        ChainStep copy = Data.Steps[at] with { Id = ApiRow.NewId() };
        if (copy.Request is not null && GetAppService<IApiSecretStore>() is { } store)
        {
            Guid card = Id;
            await Task.Run(() => StepSecrets.Copy(store, card, id, copy.Id));
        }

        List<ChainStep> steps = [.. Data.Steps];
        steps.Insert(at + 1, copy);
        await SetStepsAsync(steps);
    }

    private async Task RemoveAsync(string id)
    {
        await SaveTypedAsync();
        await SetStepsAsync(Data.Steps.Where(s => s.Id != id));
    }

    private async Task MoveAsync(string id, int to)
    {
        await SaveTypedAsync();
        List<ChainStep> steps = [.. Data.Steps];
        int from = steps.FindIndex(s => s.Id == id);
        if (from < 0 || to < 0 || to >= steps.Count || from == to)
        {
            return;
        }

        ChainStep step = steps[from];
        steps.RemoveAt(from);
        steps.Insert(to, step);
        await SetStepsAsync(steps);
    }

    private Task ReorderAsync(DropRequest? request)
    {
        if (request is not { Payload: ChainStepRow moved, Target: ChainStepRow target } || moved == target || !Rows.Contains(moved))
        {
            return Task.CompletedTask;
        }

        int from = Rows.IndexOf(moved);
        int to = Rows.IndexOf(target) + (request.Placement == DropPlacement.After ? 1 : 0);
        return MoveAsync(moved.Id, to > from ? to - 1 : to);
    }

    private bool HasRoom(int count)
    {
        if (Data.Steps.Count + count <= ChainRules.MaxSteps)
        {
            return true;
        }

        (Notice, HasFailed) = ($"A chain has at most {ChainRules.MaxSteps} steps.", false);
        return false;
    }

    // ---------------------------------------------------------------- cards of the pad

    public bool CanTake(IReadOnlyList<CanvasItemViewModel> cards)
    {
        ArgumentNullException.ThrowIfNull(cards);
        return CanChange && cards.Count > 0 && cards.All(c => c.ItemType == CanvasItemType.ApiRequest && c.BoardId == BoardId);
    }

    /// <summary>The cards become the last steps, from top to bottom. They stay on the pad, and the chain sends them as they are then.</summary>
    public async Task TakeAsync(IReadOnlyList<CanvasItemViewModel> cards)
    {
        ArgumentNullException.ThrowIfNull(cards);
        if (CanTake(cards) && HasRoom(cards.Count))
        {
            await SaveTypedAsync();
            await SetStepsAsync(Data.Steps.Concat(cards.OrderBy(c => c.Y).ThenBy(c => c.X).Select(c => new ChainStep { Card = c.Id })));
        }
    }

    private async Task ChooseCardsAsync()
    {
        if (!CanChange || Tools?.Dialogs is not { } dialogs || Host is not BoardViewModel board)
        {
            return;
        }

        List<DialogChoice> choices = [.. board.Items.Where(i => i.ItemType == CanvasItemType.ApiRequest).Select(i => new DialogChoice(i.Id.ToString(), i.Title, MethodOf(new ChainStep { Card = i.Id })))];
        if (choices.Count == 0)
        {
            (Notice, HasFailed) = ("There is no API Request card on this pad.", false);
            return;
        }

        if (await dialogs.PickAsync("Add a card", "The chain sends the card as it is at that moment.", choices) is { } chosen && CardOf(Guid.Parse(chosen.Key)) is { } card)
        {
            await TakeAsync([card]);
        }
    }

    // ---------------------------------------------------------------- the opened step

    private async Task SelectAsync(string? id, string? part = null)
    {
        await SaveTypedAsync();
        if (IsDisposed)
        {
            return;
        }

        _selected = Data.Steps.Any(s => s.Id == id) ? id : null;
        part ??= Step is null ? null : Result is not null ? AnswerPart : RequestPart;
        foreach (ApiSectionViewModel other in Parts)
        {
            other.IsSelected = part is null ? other.IsSelected : other.Label == part;
        }

        foreach (ChainStepRow row in Rows)
        {
            row.IsSelected = row.Id == _selected;
        }

        ShowStep();
        NotifyStep();
    }

    private void SelectPart(ApiSectionViewModel part)
    {
        foreach (ApiSectionViewModel other in Parts.Where(p => p != part))
        {
            other.IsSelected = false;
        }

        NotifyStep();
    }

    /// <summary>Makes the form, the rules and the answer of the opened step again.</summary>
    private void ShowStep()
    {
        ChainStep? step = Step;
        string? text = step?.Request is { } request ? new ApiRequestElementCore(request).Save() : null;
        if (_form is null || text != _formText || _form.Model.Title != step?.Id)
        {
            DropForm();
            if (step is not null && text is not null && GetAppService<IApiSecretStore>() is { } store && IsOwn)
            {
                // A card in memory only: it has no host, so nothing of it is saved but the step it changes.
                CanvasItem model = CanvasItem.Create(BoardId, CanvasItemType.ApiRequest, step.Id, CanvasRect.Create(0, 0, 480, 540), StorageMode.Inline, DateTimeOffset.UtcNow, textContent: text);
                var services = new ElementServices(_services.Vault, _services.DeliveryBus, _services.Notifications, _services.Logger, new ChainFormServices(_services.AppServices, new StepSecrets(store, step.Id, Id)));
                _form = new ApiRequestElementViewModel(new ApiRequestElementDefinition(), model, services) { IsInChain = true };
                _form.InitializeElement();
                _formText = text;
                _form.PropertyChanged += OnFormChanged;
            }
        }

        _rules = step is null ? null : new ChainRulesForm(step, NameOf(step with { Name = string.Empty }), ChainRules.ChangesNothing(MethodOf(step)));
        ReadAnswer();
    }

    private void DropForm()
    {
        if (_form is not null)
        {
            _form.PropertyChanged -= OnFormChanged;
            _form.Dispose();
            (_form, _formText) = (null, null);
        }
    }

    private void OnFormChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TextContent) && sender == _form && _form is { } form && form.TextContent != _formText && _selected is { } id && !IsHeld && IsOwn)
        {
            _formText = form.TextContent;
            ApiRequestData request = ApiRequestElementCore.Load(form.TextContent).Data;
            _formSaving = SaveFormAsync(id, request);
        }
    }

    private async Task SaveFormAsync(string id, ApiRequestData request)
    {
        try
        {
            // Not CanChange: what was typed is saved also when a run has begun, which took its own copy.
            await ApplyAsync(core => core.Set(core.Data with { Steps = [.. core.Data.Steps.Select(s => s.Id == id && s.Card is null ? s with { Request = request } : s)] }), reload: false);
            ShowRows();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            OnError(ex);
        }
    }

    private async Task SaveTypedAsync()
    {
        if (IsDisposed || IsHeld || !IsOwn)
        {
            return;
        }

        (ChainRulesForm? rules, string? id, string? table) = (_rules, _selected, _typedTable); // saving the form can make them again
        if (_form is { } form)
        {
            await form.CommitEditsAsync();
            await _formSaving;
        }

        ChainData next = Data;
        if (rules is not null)
        {
            next = next with { Steps = [.. next.Steps.Select(s => s.Id == id ? rules.Write(s) : s)] };
        }

        if (table is not null)
        {
            next = next with { Table = table };
        }

        if (new RequestChainElementCore(next).Save() == ElementCore.Save())
        {
            _typedTable = null;
            return;
        }

        await ApplyAsync(core => core.Set(next));
    }

    /// <summary>A long answer takes a while to read, so that is done in the background.</summary>
    private void ReadAnswer()
    {
        _reading = null;
        if (Result?.Answer is not { } answer || Step is not { } step)
        {
            _answerRows = [];
            return;
        }

        var reading = new object();
        ChainMemory memory = _memory;
        _reading = reading;
        _answerRows = null;
        _ = ReadAsync();

        async Task ReadAsync()
        {
            IReadOnlyList<ChainAnswerRow> rows = await Task.Run(() => (IReadOnlyList<ChainAnswerRow>)[.. ChainAnswers.Lines(answer, step, memory).Select(l => new ChainAnswerRow(l))]);
            if (_reading == reading && !IsDisposed)
            {
                (_reading, _answerRows) = (null, rows);
                Notify(nameof(AnswerRows), nameof(IsReading));
            }
        }
    }

    private Task KeepOrForgetAsync(ChainAnswerRow? row)
    {
        if (row is not { CanKeep: true } || Step is not { } step || Result?.Answer is not { } answer)
        {
            return Task.CompletedTask;
        }

        if (step.Keep.FirstOrDefault(k => k.Name == row.Line.KeptAs) is { } old)
        {
            return ForgetKeepAsync(old);
        }

        var keep = new ChainKeep { Name = NewName(row.Line), From = row.Line.From, Path = row.Line.Path };
        Remember(answer, keep);
        return SaveKeepsAsync(step.Id, [.. step.Keep, keep]);
    }

    private Task ForgetKeepAsync(ChainKeep keep)
    {
        if (Step is not { } step)
        {
            return Task.CompletedTask;
        }

        // The value stays masked in what is shown.
        _memory.Forget(keep.Name);
        return SaveKeepsAsync(step.Id, [.. step.Keep.Where(k => k.Name != keep.Name)]);
    }

    private Task SaveKeepsAsync(string id, IReadOnlyList<ChainKeep> keeps) => ChangeStepAsync(id, s => s with { Keep = keeps });

    /// <summary>So that the next step can run at once, without sending this one again.</summary>
    private void Remember(ApiAnswer answer, ChainKeep keep)
    {
        if (ChainAnswers.Read(answer, keep).Value is { } value)
        {
            _memory.Keep(keep.Name, value);
        }
    }

    /// <summary>The key of the value, as a name that no other step uses.</summary>
    private string NewName(ChainAnswerLine line)
    {
        string raw = line.From == ChainSource.Status ? "status" : new string([.. line.Label.Select(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' ? c : '_')]).Trim('_', '-');
        string name = VariableSyntax.IsName(raw) ? raw : "value";
        HashSet<string> used = new(Data.Steps.SelectMany(s => s.Keep).Select(k => k.Name), StringComparer.OrdinalIgnoreCase);
        return !used.Contains(name) ? name : Enumerable.Range(2, used.Count + 1).Select(i => $"{name}{i}").First(n => !used.Contains(n));
    }

    private Task ToggleTableAsync()
    {
        _isTableShown = !IsTableShown;
        NotifyTable();
        // Hiding it takes the table away: a table that nobody sees would still make many runs.
        return !_isTableShown && Table.Length > 0 && CanChange ? ApplyAsync(core => core.Set(core.Data with { Table = string.Empty })) : Task.CompletedTask;
    }

    // ---------------------------------------------------------------- run and stop

    private async Task RunAsync(ChainOptions options)
    {
        if (!CanShowRun || Runner is not { } runner)
        {
            return;
        }

        // Taken before the first await, so that a second click can't send twice.
        await SaveTypedAsync();
        if (!CanShowRun)
        {
            return;
        }

        var stop = new CancellationTokenSource();
        _stop = stop;
        (Notice, HasFailed) = ("Starting…", false);
        NotifyAll();
        ShowRows();
        ChainOutcome? outcome = null;
        try
        {
            foreach (CanvasItemViewModel card in Data.Steps.Where(s => s is { On: true, Card: not null }).Select(s => CardOf(s.Card!.Value)).OfType<CanvasItemViewModel>().Distinct().ToList())
            {
                await card.CommitTypedAsync();
            }

            CanvasItem model = Model;
            ChainPlan plan = await Task.Run(() => runner.PlanAsync(model, stop.Token));
            ChainRun run = runner.NewRun(plan, options with { Memory = _memory, Ask = AskAsync });
            if (!await runner.IsAllowedAsync(plan, stop.Token) && !await MayRunAsync(plan))
            {
                Notice = "Nothing was sent.";
                return;
            }

            if (stop.IsCancellationRequested || IsDisposed || !IsOwn || IsHeld)
            {
                Notice = null;
                return; // the question can stay open for long
            }

            // The user's click on exactly this: a hook may run the same from now on.
            await Task.Run(() => runner.AllowAsync(plan, stop.Token));
            if (!run.IsPart)
            {
                _results.Clear();
            }

            Task<ChainOutcome> work = run.RunAsync(stop.Token);
            while (!work.IsCompleted)
            {
                if (_stop == stop)
                {
                    ShowRun(run.Look(), plan.RowCount, isOver: false);
                }

                await Task.WhenAny(work, Task.Delay(LookEvery));
            }

            outcome = await work;
            if (IsDisposed || _stop != stop)
            {
                return;
            }

            ShowRun(outcome.Rows, plan.RowCount, isOver: true);
            Notice = outcome.IsSuccess ? $"{outcome.Text} · {ChainStepRow.Time(outcome.Milliseconds)}" : outcome.Text;
            HasFailed = outcome.End == ChainEnd.Finished && !outcome.IsSuccess;
        }
        catch (ApiRequestException ex)
        {
            (Notice, HasFailed) = (ex.Message, true);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            Notice = _stop == stop ? "Stopped before anything was sent." : null;
        }
        finally
        {
            if (_stop == stop)
            {
                _stop = null;
            }
        }

        if (IsDisposed)
        {
            return;
        }

        ShowRows();
        if (outcome is not null && Shown(outcome.Rows)?.Steps.LastOrDefault(s => s.Mark == ChainMark.Failed) is { } failed && HasFailed)
        {
            await SelectAsync(failed.StepId, AnswerPart);
        }
        else
        {
            ShowStep();
        }

        NotifyAll();
    }

    /// <summary>With a table: the row that runs, then the first that failed, else the last.</summary>
    private static ChainRowResult Shown(IReadOnlyList<ChainRowResult> rows) => rows.Count == 0 ? null! : rows.FirstOrDefault(r => r.IsOver && r.HasFailed) ?? rows[^1];

    private void ShowRun(IReadOnlyList<ChainRowResult> rows, int count, bool isOver)
    {
        if (rows.Count == 0)
        {
            return;
        }

        ChainRowResult shown = isOver ? Shown(rows) : rows[^1];
        ChainStepResult? before = Result;

        // What is shown is always masked with the values of the same row.
        _memory = shown.Memory;
        foreach (ChainStepResult result in shown.Steps)
        {
            _results[result.StepId] = result;
        }

        foreach (ChainStepRow row in Rows)
        {
            row.Show(_results.GetValueOrDefault(row.Id));
        }

        if (Result != before)
        {
            ReadAnswer();
            NotifyStep();
        }

        if (!isOver)
        {
            Notice = count == 1 ? "Running" : $"Running row {rows.Count} of {count}";
        }
    }

    /// <summary>Cancelling wakes up the request, which must not happen on this thread.</summary>
    private void Stop() => _ = _stop?.CancelAsync();

    /// <summary>Shows every address before the first run, and again when something that leaves the PC changed. Without anybody to ask it is a no.</summary>
    private async Task<bool> MayRunAsync(ChainPlan plan)
    {
        string more = plan.IsLocal ? string.Empty : "\n\nYou are asked again when an address, a header, a body or the order changes.";
        return Tools?.Dialogs is { } dialogs
            && await dialogs.ConfirmAsync("Send these requests?", plan.Addresses + more, "Run", "Cancel", plan.IsLocal ? DialogTone.Info : DialogTone.Warning);
    }

    /// <summary>A server that an answer named and that the user has not seen yet. The run calls this from its own thread.</summary>
    private async Task<bool> AskAsync(ChainServerQuestion question, CancellationToken ct)
    {
        bool isAllowed = false;
        await DeliveryBus.RunOnUiAsync(async () =>
        {
            if (!ct.IsCancellationRequested && !IsDisposed && IsOwn && !IsHeld && Tools?.Dialogs is { } dialogs)
            {
                string sends = question.Sends.Length == 0 ? string.Empty : $"\n\nIt sends {question.Sends}.";
                isAllowed = await dialogs.ConfirmAsync("Send to this server?", $"Step {question.Number}, {question.Step}, goes to a server that you have not seen for this chain:\n\n{question.Request}{sends}", "Send", "Cancel", DialogTone.Warning);
            }
        });
        return isAllowed;
    }

    // ---------------------------------------------------------------- menu and changes

    protected override void ContributeActions(ActionList actions, ElementActionContext context)
    {
        base.ContributeActions(actions, context);
        if (!IsOwn)
        {
            return;
        }

        const ActionPlacement Menu = ActionPlacement.ContextMenu;
        if (IsRunning)
        {
            actions.Add("chain.stop", "Stop", StopCommand, ActionGroups.Element, 0, Menu, toolTip: "End the run at once");
        }
        else
        {
            actions.Add("chain.run", "Run", RunCommand, ActionGroups.Element, 0, Menu, iconKey: "IconPlay", toolTip: "Send the requests one after the other");
        }

        actions.Add("chain.add", "Add a Request", AddRequestCommand, ActionGroups.Element, 1, Menu);
        actions.Add("chain.addCard", "Add an API Request Card…", AddCardsCommand, ActionGroups.Element, 2, Menu, toolTip: "You can also drag the cards onto this one");
        actions.Add(new ActionDescriptor("chain.table", "Table of Values", ToggleTableCommand) { Group = ActionGroups.Element, Order = 3, Placement = Menu, IsChecked = IsTableShown, ToolTip = "One run for each line. Taking it away empties it." });
    }

    private void NotifyAll()
    {
        Notify(nameof(IsEmpty), nameof(IsRunning), nameof(CanShowRun), nameof(CanEdit));
        NotifyStep();
        NotifyTable();
        RaiseCanExecute(RunCommand, StopCommand, AddRequestCommand, AddCardsCommand, ToggleTableCommand, KeepCommand, ForgetKeepCommand);
    }

    private void NotifyStep() => Notify(nameof(HasSelection), nameof(Part), nameof(IsAnswerShown), nameof(IsSentShown), nameof(IsRequestShown), nameof(IsRulesShown), nameof(Problem), nameof(HasProblem),
        nameof(AnswerSummary), nameof(AnswerNote), nameof(HasAnswerNote), nameof(AnswerRows), nameof(IsReading), nameof(SentText), nameof(Form), nameof(HasForm), nameof(CardText), nameof(Rules));

    private void NotifyTable() => Notify(nameof(IsTableShown), nameof(Table), nameof(TableText));

    private void OnError(Exception ex) => Notifications.ReportCrash("Request Chain", ex);
}
