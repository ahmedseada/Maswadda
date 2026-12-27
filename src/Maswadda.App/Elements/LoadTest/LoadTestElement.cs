using System.Collections;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Application.LoadTests;
using Maswadda.Application.RequestChains;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Infrastructure.LoadTests;

namespace Maswadda.App.Elements;

/// <summary>Measures a web address, a chain of requests or a command.</summary>
public sealed class LoadTestElementDefinition : ElementDefinition
{
    public override CanvasItemType Type => CanvasItemType.LoadTest;
    public override string DisplayName => "Load Test";
    public override IReadOnlyList<string> OtherNames => ["stress test", "benchmark", "performance", "speed", "requests per second", "اختبار الحمل", "قياس الأداء"];
    public override string Description => "How fast a web address, a chain of requests or a command is, how much it can take, and whether it became faster. It runs only by your click";
    public override string BadgeColor => "#0F766E";
    public override string IconKey => "IconElementLoadTest";
    public override ElementCategory Category => ElementCategory.Tools;
    public override int SliderOrder => 19;
    public override Size DefaultSize => new(360, 260);
    public override string? ResourceDictionaryPath => "Elements/LoadTest/LoadTestElement.xaml";

    public override IPersistedElementCore? LoadCore(string? storedText) => LoadTestElementCore.Load(storedText);

    protected override string? CreateInitialContent() => new LoadTestElementCore().Save();

    protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) => new LoadTestElementViewModel(this, model, services);
}

/// <summary>
/// What the card measures, and its test. Only <see cref="RunCommand"/> starts one: loading, pasting, undo and copying change only the text.
/// The test runs off the window's thread (<see cref="LoadRun"/>); the card looks at it a few times a second. It ends with the card's view,
/// so with its pad, and leaves no request and no process behind.
/// </summary>
public sealed class LoadTestElementViewModel : CoreElementViewModel<LoadTestElementCore>
{
    private static readonly TimeSpan LookEvery = TimeSpan.FromMilliseconds(250);

    private CancellationTokenSource? _stop;
    private LoadRun? _run;
    private LoadView? _view;
    private string? _notice;
    private BoardViewModel? _board;
    private List<CanvasItemViewModel> _cards = [];

    public LoadTestElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
        RunCommand = new AsyncRelayCommand(RunAsync, () => CanShowRun, ex => Notifications.ReportCrash("Run Load Test", ex));
        StopCommand = new RelayCommand(Stop, () => IsRunning, ex => Notifications.ReportCrash("Stop Load Test", ex));
        ChooseCardCommand = new AsyncRelayCommand(ChooseCardAsync, () => CanChange, ex => Notifications.ReportCrash("Choose Card", ex));
        UseAddressCommand = new AsyncRelayCommand(() => SetTargetAsync(new LoadTargetData()), () => CanChange, ex => Notifications.ReportCrash("Use an Address", ex));
        CompareCommand = new AsyncRelayCommand(ChooseOtherAsync, () => CanChange, ex => Notifications.ReportCrash("Compare With", ex));
        DropOtherCommand = new AsyncRelayCommand(() => SetOtherAsync(null), () => CanChange, ex => Notifications.ReportCrash("Compare With the Last Run", ex));
        CopyNumbersCommand = new RelayCommand(() => CopyText(LoadTestWords.Copy(this), "The numbers"), () => HasNumbers, ex => Notifications.ReportCrash("Copy Numbers", ex));
    }

    public ICommand RunCommand { get; }

    /// <summary>Ends the test at once. What was measured until then stays.</summary>
    public ICommand StopCommand { get; }

    public ICommand ChooseCardCommand { get; }

    public ICommand UseAddressCommand { get; }

    public ICommand CompareCommand { get; }

    public ICommand DropOtherCommand { get; }

    public ICommand CopyNumbersCommand { get; }

    internal LoadTestElementData Data => ElementCore.Data;

    public LoadMode Mode => Data.Mode;

    /// <summary>The switch.</summary>
    public IReadOnlyList<ActionDescriptor> ModeChoices =>
    [
        One(LoadMode.Load, "Load", "A fixed number of requests: how many fail, the typical and the slowest time"),
        One(LoadMode.Stress, "Stress", "More and more at the same time, until it slows down or fails"),
        One(LoadMode.Benchmark, "Benchmark", "The same several times, compared with the last run or with something else")
    ];

    /// <summary>The address as written; only the box of the card sets it.</summary>
    public string Address
    {
        get => Data.Target.Address;
        set
        {
            string text = value.ReplaceLineEndings(" ");
            if (text != Data.Target.Address && !IsRunning && !IsHeld)
            {
                ElementCore.Set(WithoutNumbers(Data with { Target = new LoadTargetData { Address = text } }));
                Notice = null;
                NotifyAll();
            }
        }
    }

    public bool HasCard => Data.Target.Card is not null;

    public bool HasAddress => !HasCard;

    public string TargetName => NameOf(Data.Target);

    public bool HasOther => Mode == LoadMode.Benchmark && Data.Other is not null;

    public string OtherName => Data.Other is { } other ? NameOf(other) : string.Empty;

    /// <summary>What the next click does at most.</summary>
    public string LimitsText => LoadTestWords.Limits(Plan(RequestsOfEachRun()));

    public IReadOnlyList<ActionDescriptor> LimitChoices => LoadTestWords.LimitChoices(Data, IsCommand, IsChain, change =>
        new AsyncRelayCommand(() => ApplyAsync(core => core.Set(change(core.Data))), () => CanChange, ex => Notifications.ReportCrash("Limits", ex)));

    public bool IsRunning => _stop is not null;

    public bool CanShowRun => !Data.Target.IsEmpty && !IsRunning && !IsHeld && IsOwn && Targets is not null;

    /// <summary>What a running test does now.</summary>
    public string ProgressText => _view is not { } view || _run is not { } run ? "Starting…"
        : string.Join(" · ", new[] { view.Part, LoadTestWords.HowFar(view, run.Plan), view.Failed == 0 ? string.Empty : $"{view.Failed:N0} failed", LoadTestWords.Seconds(view.Seconds) }.Where(t => t.Length > 0));

    public double Progress => _view is { } view && _run is { } run ? (double)(run.Plan.IsChain ? view.Done : view.Sent) / run.Plan.Total : 0;

    public bool HasNumbers => !IsRunning && ElementCore.LastResult is { Numbers.Count: > 0 };

    /// <summary>The sentence above the numbers.</summary>
    public string Verdict => HasNumbers ? LoadTestWords.Verdict(ElementCore, HasOther ? (TargetName, OtherName) : null, IsChain) : string.Empty;

    public bool HasFailures => HasNumbers && ElementCore.LastResult is { } last && (last.Numbers.Failed > 0 || last.OtherNumbers is { Failed: > 0 });

    /// <summary>The four numbers of a load test.</summary>
    public IReadOnlyList<LoadStat> Stats => HasNumbers && Mode == LoadMode.Load ? LoadTestWords.Stats(ElementCore.LastResult!.Numbers) : [];

    /// <summary>The steps of a stress test, or the runs of a benchmark.</summary>
    public IReadOnlyList<LoadTableRow> Table => HasNumbers && Mode != LoadMode.Load ? LoadTestWords.Table(ElementCore, HasOther ? (TargetName, OtherName) : null) : [];

    public bool HasTable => Table.Count > 0;

    public string When => HasNumbers ? $"Measured {ElementCore.LastResult!.At.ToLocalTime():g}" : string.Empty;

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

    public bool HasNotice => _notice is not null;

    /// <summary>Addresses can name servers and hold keys: no model and no agent reads them.</summary>
    public override string? AiContextText => null;

    protected override string ContentName => "its address and its numbers";

    protected override bool SwitchesToLeftToRightWhenCodeTyped => false;

    private bool IsOwn => Host is BoardViewModel { IsGuestPad: false };

    private bool CanChange => !IsRunning && !IsHeld && IsOwn;

    private LoadTargets? Targets => GetAppService<LoadTargets>();

    private bool IsCommand => IsCommandCard(Data.Target) || (HasOther && IsCommandCard(Data.Other!));

    private bool IsChain => IsChainCard(Data.Target) || (HasOther && IsChainCard(Data.Other!));

    protected override void OnCoreReloaded()
    {
        Notice = null;
        NotifyAll();
    }

    /// <summary>Clear ends a test too.</summary>
    protected override void StopWork()
    {
        base.StopWork();
        Stop();
        Notice = null;
    }

    protected override void OnDisposing()
    {
        Stop();
        if (_board is not null)
        {
            _board.Items.CollectionChanged -= OnBoardItemsChanged;
        }

        _cards.ForEach(c => c.PropertyChanged -= OnCardChanged);
        _cards = [];
        base.OnDisposing();
    }

    // ---------------------------------------------------------------- what is measured

    private CanvasItemViewModel? CardOf(LoadTargetData target) =>
        target.Card is { } id ? (Host as BoardViewModel)?.Items.FirstOrDefault(i => i.Id == id && LoadTargets.CanMeasure(i.ItemType)) : null;

    private bool IsCommandCard(LoadTargetData target) => CardOf(target)?.ItemType == CanvasItemType.Command;

    private bool IsChainCard(LoadTargetData target) => CardOf(target)?.ItemType == CanvasItemType.RequestChain;

    /// <summary>The most requests of one run of each target, as its cards are now; null without a chain.</summary>
    private int[]? RequestsOfEachRun() => !IsChain ? null
        : [.. Targeted().Select(t => IsChainCard(t) ? ChainRules.MostRequests(ChainOf(CardOf(t)!), id => ApiCard(id) is { } api ? ApiRequestElementCore.Load(api.TextContent).Data.Method : "GET") : 1)];

    private LoadTargetData[] Targeted() => HasOther ? [Data.Target, Data.Other!] : [Data.Target];

    private static ChainData ChainOf(CanvasItemViewModel card) => RequestChainElementCore.Load(card.TextContent).Data;

    private CanvasItemViewModel? ApiCard(Guid id) => (Host as BoardViewModel)?.Items.FirstOrDefault(i => i.Id == id && i.ItemType == CanvasItemType.ApiRequest);

    public override void ApplyBoardSettings(ElementBoardSettings settings)
    {
        base.ApplyBoardSettings(settings);
        if (_board is null && Host is BoardViewModel board)
        {
            _board = board;
            board.Items.CollectionChanged += OnBoardItemsChanged;
            ShowTargets();
        }
    }

    /// <summary>The pad loads its cards one by one, so the cards to measure can come after this one.</summary>
    private void OnBoardItemsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Reset || IsUsed(e.NewItems) || IsUsed(e.OldItems))
        {
            ShowTargets();
        }

        bool IsUsed(IList? changed) => changed?.OfType<CanvasItemViewModel>().Any(c => TargetCardIds().Contains(c.Id)) == true;
    }

    private void OnCardChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(Title) or nameof(TextContent))
        {
            ShowTargets();
        }
    }

    /// <summary>The limits say how many requests a chain sends, so they follow its card and the cards of its steps.</summary>
    private void ShowTargets()
    {
        WatchCards();
        Notify(nameof(TargetName), nameof(OtherName), nameof(LimitsText), nameof(LimitChoices));
    }

    private void WatchCards()
    {
        HashSet<Guid> ids = TargetCardIds();
        List<CanvasItemViewModel> cards = IsDisposed || ids.Count == 0 || _board is null ? [] : [.. _board.Items.Where(i => ids.Contains(i.Id))];
        foreach (CanvasItemViewModel old in _cards.Except(cards).ToList())
        {
            old.PropertyChanged -= OnCardChanged;
        }

        foreach (CanvasItemViewModel card in cards.Except(_cards).ToList())
        {
            card.PropertyChanged += OnCardChanged;
        }

        _cards = cards;
    }

    /// <summary>The cards that are measured, and those of the steps of a chain.</summary>
    private HashSet<Guid> TargetCardIds() =>
        [.. Targeted().Where(t => t.Card is not null).SelectMany(t => IsChainCard(t) ? ChainOf(CardOf(t)!).Steps.Select(s => s.Card).Append(t.Card) : [t.Card]).OfType<Guid>()];

    private string NameOf(LoadTargetData target) => target.Card is null ? target.Address : CardOf(target)?.Title ?? "A card that is not on this pad";

    /// <summary>Numbers of one target must not stand below another.</summary>
    private static LoadTestElementData WithoutNumbers(LoadTestElementData data) => data with { Load = null, Stress = null, Benchmark = null, Before = null };

    private Task SetTargetAsync(LoadTargetData target) => ApplyAsync(core => core.Set(WithoutNumbers(core.Data with { Target = target })));

    private Task SetOtherAsync(LoadTargetData? other) =>
        ApplyAsync(core => core.Set(core.Data with { Mode = LoadMode.Benchmark, Other = other, Benchmark = null, Before = null }));

    private async Task ChooseCardAsync()
    {
        if (await PickAsync("What to measure", withAddress: false) is { } target)
        {
            await SetTargetAsync(target);
        }
    }

    private async Task ChooseOtherAsync()
    {
        if (await PickAsync("Compare with", withAddress: true) is { } target)
        {
            await SetOtherAsync(target);
        }
    }

    private async Task<LoadTargetData?> PickAsync(string title, bool withAddress)
    {
        if (!CanChange || Tools?.Dialogs is not { } dialogs || Host is not BoardViewModel board)
        {
            return null;
        }

        List<DialogChoice> choices = [.. board.Items.Where(i => LoadTargets.CanMeasure(i.ItemType)).Select(i => new DialogChoice(i.Id.ToString(), i.Title, i.Definition.DisplayName))];
        if (withAddress)
        {
            choices.Insert(0, new DialogChoice("+address", "Another address…"));
        }

        if (choices.Count == 0)
        {
            Notice = "There is no API Request, Request Chain or Command card on this pad.";
            return null;
        }

        DialogChoice? chosen = await dialogs.PickAsync(title, "An API Request card, or a Request Chain or Command card that you ran before.", choices);
        LoadTargetData? target = chosen is null ? null
            : chosen.IsAction ? new LoadTargetData { Address = await dialogs.PromptAsync(title, "The other address. Variables like {{base}} work.", placeholder: "localhost:5000/v2/items", confirmLabel: "Compare") ?? string.Empty }
            : new LoadTargetData { Card = Guid.Parse(chosen.Key) };
        return CanChange && target is { IsEmpty: false } ? target : null; // the question can stay open for long
    }

    // ---------------------------------------------------------------- run and stop

    /// <param name="each">The most requests of one run of each target, when one of them is a chain.</param>
    private LoadPlan Plan(IReadOnlyList<int>? each) => Data.Mode switch
    {
        LoadMode.Load => LoadPlan.Load(Data.Requests, Data.AtOnce, Data.Seconds, IsCommand, each),
        LoadMode.Stress => LoadPlan.Stress(Data.UpTo, Data.Seconds, IsCommand, each),
        _ => LoadPlan.Benchmark(Data.Requests, Data.AtOnce, Data.Runs, Data.Seconds, IsCommand, HasOther, each)
    };

    private async Task RunAsync()
    {
        if (!CanShowRun || Targets is not { } targets)
        {
            return;
        }

        LoadMode mode = Mode;
        LoadTargetData[] wanted = Targeted();
        var stop = new CancellationTokenSource();
        _stop = stop;
        Notice = null;
        NotifyAll();
        ILoadSender[] senders = [];
        try
        {
            await CommitEditsAsync();
            List<LoadTarget> ready = [];
            foreach (LoadTargetData target in wanted)
            {
                CanvasItemViewModel? card = CardOf(target);
                if (target.Card is not null && card is null)
                {
                    Notice = "The card to measure is not on this pad any more.";
                    return;
                }

                (CanvasItem? item, Guid pad) = (card?.Model, BoardId);
                ready.Add(await Task.Run(() => targets.PrepareAsync(target.Address, item, pad, stop.Token)));
            }

            // Of a chain, the plan that is sent says how many requests a run has, not what its card showed.
            LoadPlan plan = Plan(ready.Any(t => t.Chain is not null) ? [.. ready.Select(t => t.Chain?.MostRequests ?? 1)] : null);
            if (!await MayRunAsync(ready, plan) || stop.IsCancellationRequested || IsDisposed || !IsOwn || IsHeld)
            {
                return;
            }

            senders = await Task.Run(() => ready.Select(t => t.CreateSender()).ToArray());
            var run = new LoadRun(plan, senders);
            _run = run;
            Task<LoadOutcome> work = run.RunAsync(stop.Token);
            while (!work.IsCompleted)
            {
                _view = run.Look();
                Notify(nameof(ProgressText), nameof(Progress));
                await Task.WhenAny(work, Task.Delay(LookEvery));
            }

            LoadOutcome outcome = await work;
            if (IsDisposed || _stop != stop)
            {
                return;
            }

            End();
            if (outcome.Numbers.Count == 0)
            {
                Notice = outcome.End == LoadEnd.Stopped ? "Stopped before anything was measured."
                    : outcome.End == LoadEnd.RequestLimit ? $"A test sends {plan.MostSent:N0} requests at most, and that was not enough for one run."
                    : $"No answer in {LoadTestWords.Time(plan.Limit)}.";
                return;
            }

            await ApplyAsync(core => core.Keep(mode, LoadTestWords.ResultOf(outcome, $"{string.Join('+', ready.Select(t => t.Mark))}/{plan.Requests}/{plan.AtOnce}", DateTimeOffset.UtcNow)));
        }
        catch (LoadTargetException ex)
        {
            Notice = ex.Message;
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            // Stopped while the values were read.
        }
        finally
        {
            foreach (ILoadSender sender in senders)
            {
                sender.Dispose();
            }

            if (_stop == stop)
            {
                End();
            }
        }

        void End()
        {
            _stop = null;
            _run = null;
            _view = null;
            NotifyAll();
        }
    }

    /// <summary>Cancelling wakes up every request, which must not happen on this thread.</summary>
    private void Stop() => _ = _stop?.CancelAsync();

    /// <summary>
    /// Addresses of this computer run at once. Every other one is asked about each time, with its host and the number of requests: such a test can take a
    /// server down. Without anybody to ask it is a no, and there is no way to allow one for good.
    /// </summary>
    private async Task<bool> MayRunAsync(IReadOnlyList<LoadTarget> targets, LoadPlan plan)
    {
        if (targets.All(t => t.IsLocal && t.Method != "DELETE"))
        {
            return true;
        }

        (string title, string message) = LoadTestWords.Question(targets, plan);
        return Tools?.Dialogs is { } dialogs && await dialogs.ConfirmAsync(title, message, "Run", "Cancel", DialogTone.Warning);
    }

    private ActionDescriptor One(LoadMode mode, string label, string toolTip) =>
        new($"load.mode.{mode}", label, new AsyncRelayCommand(() => ApplyAsync(core => core.Set(core.Data with { Mode = mode })), () => CanChange, ex => Notifications.ReportCrash("Switch the Load Test", ex)))
        {
            IsChecked = Mode == mode,
            ToolTip = toolTip
        };

    private void NotifyAll()
    {
        Notify(nameof(Mode), nameof(ModeChoices), nameof(Address), nameof(HasCard), nameof(HasAddress), nameof(TargetName), nameof(HasOther), nameof(OtherName), nameof(LimitsText), nameof(LimitChoices),
            nameof(IsRunning), nameof(CanShowRun), nameof(ProgressText), nameof(Progress), nameof(HasNumbers), nameof(Verdict), nameof(HasFailures), nameof(Stats), nameof(Table), nameof(HasTable), nameof(When));
        WatchCards();
        RaiseCanExecute(RunCommand, StopCommand, ChooseCardCommand, UseAddressCommand, CompareCommand, DropOtherCommand, CopyNumbersCommand);
    }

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
            actions.Add("load.stop", "Stop", StopCommand, ActionGroups.Element, 0, Menu, toolTip: "End the test at once");
        }
        else
        {
            actions.Add("load.run", "Run", RunCommand, ActionGroups.Element, 0, Menu, iconKey: "IconPlay", toolTip: LimitsText);
        }

        actions.Add(new ActionDescriptor("load.limits", "Limits") { Group = ActionGroups.Element, Order = 1, Placement = Menu, Children = LimitChoices, ToolTip = LimitsText });
        actions.Add("load.card", "Measure a Card…", ChooseCardCommand, ActionGroups.Element, 2, Menu, toolTip: "The request of an API Request card, the chain of a Request Chain card, or the command of a Command card on this pad");
        if (HasCard)
        {
            actions.Add("load.address", "Measure an Address", UseAddressCommand, ActionGroups.Element, 3, Menu);
        }

        actions.Add("load.compare", "Compare With…", CompareCommand, ActionGroups.Element, 4, Menu, toolTip: "Benchmark two things in turn");
        if (HasOther)
        {
            actions.Add("load.compareLast", "Compare With the Last Run", DropOtherCommand, ActionGroups.Element, 5, Menu);
        }

        actions.Add("load.copy", "Copy Numbers", CopyNumbersCommand, ActionGroups.Element, 6, Menu);
    }
}
