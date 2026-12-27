using System.Globalization;
using System.Windows;
using Maswadda.App.Actions;
using Maswadda.App.ProjectFolders;
using Maswadda.App.Validation;
using Maswadda.App.ViewModels;
using Maswadda.Application.Automation;
using Maswadda.Application.Elements;
using Maswadda.Application.Git;
using Maswadda.Application.Ports;
using Maswadda.Application.Repositories;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>Event: notices one kind of thing and lights up. A line to a Hook lets something happen then.</summary>
public sealed class EventElementDefinition : ElementDefinition
{
    public override CanvasItemType Type => CanvasItemType.Event;
    public override string DisplayName => "Event";
    public override IReadOnlyList<string> OtherNames => ["trigger", "when", "watch", "notice", "build failed", "review", "new issue", "watcher", "حدث", "عند", "مراقبة"];
    public override string Description => "Lights up when something happens: on this pad, at a time, in a folder, in your project, in a repository on the web, or in Idrak";
    public override string BadgeText => "EVENT";
    public override string BadgeColor => "#B45309";
    public override string IconKey => "IconElementEvent";
    public override ElementCategory Category => ElementCategory.Tools;
    public override int SliderOrder => 44;
    public override Size DefaultSize => new(300, 112);
    public override ElementCapabilities Capabilities => ElementCapabilities.Direction;
    public override string? ResourceDictionaryPath => "Elements/Automation/AutomationCards.xaml";

    public override IPersistedElementCore? LoadCore(string? storedText) => EventElementCore.Load(storedText);

    protected override string? CreateInitialContent() => new EventElementCore().Save();

    protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) => new EventElementViewModel(this, model, services);
}

public sealed class EventElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
    : AutomationCardViewModel<EventElementCore>(definition, model, services)
{
    /// <summary>How long the card stays lit after an event.</summary>
    private static readonly TimeSpan LitFor = TimeSpan.FromSeconds(8);

    private static readonly int[] MinuteChoices = [1, 5, 10, 15, 30, 60, 120, 240, 720, 1440];

    private bool _isLit;
    private int _litRound;

    public override bool IsChosen => ElementCore.IsChosen;

    public bool IsLit
    {
        get => _isLit;
        private set => SetProperty(ref _isLit, value);
    }

    public override IReadOnlyList<ActionDescriptor> FirstChoices => Kinds();

    /// <summary>"Looked 2 min ago"; empty for cards that need not look.</summary>
    public string LookedText => IsOn && State.LookedAt is { } at ? $"Looked {AgoOf(at)}" : string.Empty;

    public bool IsLooking => IsOn && State.IsLooking;

    /// <summary>Asks git where a folder came from; tests replace it.</summary>
    public Func<string, Task<GitResult<string>>> ReadOrigin { get; set; } =
        folder => new GitRepository(new ProcessSandboxedCommandRunner(GitPanelAllowlist.Create())).ReadOriginAsync(folder);

    protected override bool SaysWhen => base.SaysWhen || State.LookedAt is not null;

    public override string Note
    {
        get
        {
            EventElementData data = ElementCore.Data;
            return !IsChosen ? string.Empty
                : Engine?.CanNotice(data.Kind) == false ? "This can't be noticed here."
                : EventElementCore.IsFiles(data.Kind) && data.Folder.Length == 0 ? "Choose the folder."
                : EventElementCore.IsRepository(data.Kind) && data.Repository.Length == 0 ? "Choose the repository."
                : !IsOn ? State.OffReason ?? "Off"
                : State.Problem ?? string.Empty;
        }
    }

    protected override IReadOnlyList<SentencePart> CreateSentence()
    {
        EventElementData data = ElementCore.Data;
        List<SentencePart> parts = [new("When"), new(EventElementCore.Words(data.Kind, ElementCore.Repository?.Words), Kinds())];
        if (EventElementCore.IsFiles(data.Kind))
        {
            parts.Add(new(data.Kind == EventKind.FileNew ? "to" : "in"));
            parts.Add(new(ElementCore.Detail, Folders("Choose a Folder…")));
            parts.Add(new(data.Filter.Length == 0 ? "any name" : data.Filter, Filters()));
        }
        else if (EventElementCore.IsProject(data.Kind))
        {
            parts.Add(new("in"));
            parts.Add(new(ElementCore.Detail, Folders("Another Repository…")));
        }
        else if (EventElementCore.IsRepository(data.Kind))
        {
            parts.Add(new("in"));
            parts.Add(new(ElementCore.Detail, Repositories()));
        }
        else if (data.Kind == EventKind.Every)
        {
            parts.Add(new(ElementCore.Detail, Minutes()));
        }
        else if (data.Kind == EventKind.AtTime)
        {
            parts.Add(new(ElementCore.Detail, Times()));
        }
        else if (data.Kind == EventKind.AgentFinished)
        {
            parts.Add(new(ElementCore.Detail, [.. Enum.GetValues<AgentEnds>().Select(e =>
                Choice($"end.{e}", HookElementCore.Capital(EventElementCore.Words(e)), () => ChooseAsync(core => core.Set(core.Data with { AgentEnd = e })), data.AgentEnd == e))]));
        }

        return parts;
    }

    protected override void OnStateChanged(AutomationState before)
    {
        if (State.History.Count > 0 && State.IsOn && (before.History.Count == 0 || !ReferenceEquals(before.History[0], State.History[0])) && before.IsOn)
        {
            _ = LightUpAsync();
        }
    }

    protected override void OnMinute()
    {
        OnPropertyChanged(nameof(LookedText));
        OnPropertyChanged(nameof(IsLooking));
    }

    protected override void OnDisposing()
    {
        _litRound++;
        base.OnDisposing();
    }

    private async Task LightUpAsync()
    {
        int round = ++_litRound;
        IsLit = true;
        await Task.Delay(LitFor);
        if (round == _litRound && !IsDisposed)
        {
            IsLit = false;
        }
    }

    private IReadOnlyList<ActionDescriptor> Kinds()
    {
        return
        [
            Group("On This Pad", EventKind.CardAdded, EventKind.CardChanged, EventKind.CardDeleted, EventKind.TaskTicked, EventKind.ListDone),
            Group("At a Time", EventKind.AtTime, EventKind.Every, EventKind.TimerEnds, EventKind.ReminderDue),
            Group("From an Agent", EventKind.AgentFinished),
            Group("In a Folder", EventKind.FileNew, EventKind.FileChanged),
            Group("In a Project", EventKind.Commit, EventKind.BranchChanged),
            Group("In a Repository", EventKind.BuildFailed, EventKind.ReviewRequested, EventKind.NewIssue),
            Group("In Idrak", EventKind.MemoryRecovered, EventKind.MovedToProcessor, EventKind.DeviceFailed, EventKind.McpConnected, EventKind.TrainingStarted, EventKind.TrainingFinished)
        ];

        ActionDescriptor Group(string label, params EventKind[] kinds) => new($"event.group.{kinds[0]}".ToLowerInvariant(), label)
        {
            Children = [.. kinds.Select(k => Choice($"kind.{k}", HookElementCore.Capital(MenuWords(k)), () => ChooseKindAsync(k), ElementCore.Data.Kind == k, ToolTipOf(k), Engine?.CanNotice(k) != false))]
        };
    }

    private static string MenuWords(EventKind kind) => kind switch
    {
        EventKind.AtTime => "at a time of day",
        EventKind.Every => "every few minutes or hours",
        _ => EventElementCore.Words(kind)
    };

    private static string? ToolTipOf(EventKind kind) => kind switch
    {
        EventKind.FileNew or EventKind.FileChanged => "Only names are read, and only when the file is fully written. Subfolders are not watched.",
        EventKind.BuildFailed or EventKind.ReviewRequested => "On GitHub, GitLab or Azure DevOps. It looks every 5 minutes while the card is on",
        EventKind.NewIssue => "On GitHub or GitLab, or a work item on Azure DevOps. It looks every 5 minutes while the card is on",
        EventKind.AgentFinished => $"The runs that Maswadda starts from this pad. {StagedWriting.TerminalAgentEnds.Note}",
        EventKind.TimerEnds or EventKind.ReminderDue => "The Timer and Reminder cards of this pad",
        EventKind.TrainingStarted or EventKind.TrainingFinished => "Only a training that runs inside Maswadda; none of its features trains a model yet",
        EventKind.McpConnected => "A program such as Claude Code connects to Maswadda's MCP server",
        _ => null
    };

    private async Task ChooseKindAsync(EventKind kind)
    {
        bool isFirst = !IsChosen;
        string folder = ElementCore.Data.Folder;
        if (EventElementCore.IsFiles(kind) != EventElementCore.IsFiles(ElementCore.Data.Kind) || EventElementCore.IsProject(kind) != EventElementCore.IsProject(ElementCore.Data.Kind))
        {
            folder = string.Empty; // a folder of documents is no repository, and the other way round
        }

        if (EventElementCore.IsFiles(kind) && folder.Length == 0)
        {
            folder = PickFolder() ?? string.Empty;
        }

        // Only the user's own click on the switch starts asking a service: not a new card, and not a card that was on for something else.
        bool isRepository = EventElementCore.IsRepository(kind);
        string repository = isRepository ? ElementCore.Data.Repository : string.Empty;
        if (isRepository && repository.Length == 0 && OnPad() is [var only])
        {
            repository = only.WebAddress;
        }

        if (isRepository && !EventElementCore.IsRepository(ElementCore.Data.Kind) && IsOn)
        {
            Engine?.SwitchOff(Id);
        }

        await ChooseAsync(core => core.Set(core.Data with { Kind = kind, Folder = folder, Repository = repository }), switchOn: isFirst && !isRepository);
    }

    /// <summary>The repositories of the Repository cards on this pad.</summary>
    private IReadOnlyList<RepositoryAddress> OnPad() =>
        [.. ((Host as BoardViewModel)?.Items ?? []).OfType<RepositoryElementViewModel>().Select(c => c.Repository).OfType<RepositoryAddress>().Distinct()];

    private IReadOnlyList<ActionDescriptor> Repositories() =>
    [
        new ActionDescriptor("event.repository.pad", "From a Repository Card")
        {
            // Read when the menu opens: the card may be newer than this sentence.
            LazyChildren = () => OnPad() is { Count: > 0 } some
                ? [.. some.Select(r => Choice($"repository.{r.WebAddress}", r.Label, () => RepositoryAsync(r), r == ElementCore.Repository, r.ServiceName))]
                : [Choice("repository.none", "No Repository Card on This Pad", () => Task.CompletedTask, isEnabled: false)]
        },
        Choice("repository.project", "Of This Pad's Project", UseProjectAsync, toolTip: "The place on the web that the project folder of this pad came from"),
        Choice("repository.address", "Address…", async () =>
        {
            if (!IsGuest && Host is not null && await Host.PromptAsync("Repository", "Its address on GitHub, GitLab or Azure DevOps", ElementCore.Data.Repository) is { Length: > 0 } typed)
            {
                await UseAddressAsync(typed);
            }
        }, toolTip: ElementCore.Repository?.WebAddress)
    ];

    private Task RepositoryAsync(RepositoryAddress repository) => ChooseAsync(core => core.Set(core.Data with { Repository = repository.WebAddress }));

    private async Task UseProjectAsync()
    {
        if (IsGuest || Host is not BoardViewModel board)
        {
            return;
        }

        if (ProjectFolderOrder.PadFolder(board) is not { } folder)
        {
            Say("This pad has no project folder. Link one to the pad, or type the address.");
            return;
        }

        GitResult<string> origin = await ReadOrigin(folder);
        if (!IsDisposed)
        {
            await UseAddressAsync(origin.Value);
        }
    }

    private async Task UseAddressAsync(string? address)
    {
        string? own = GetAppService<ISettingsService>() is { } settings ? GitLabServers.OwnServerOf(settings.Current) : null;
        if (RepositoryAddress.Parse(address, own) is { } repository)
        {
            await RepositoryAsync(repository);
            return;
        }

        Say("This is not a repository on GitHub, GitLab or Azure DevOps. Example: https://github.com/owner/name. For your own GitLab server, type that server in Settings › Integrations first.");
    }

    private void Say(string text) => Notifications.Publish(Definition.DisplayName, text, ToastSeverity.Info, NotificationCategory.Feature);

    private string? PickFolder() => Host?.CreateActionContext().Board.CreationServices?.PickFolder("Choose the folder to watch");

    private IReadOnlyList<ActionDescriptor> Folders(string choose)
    {
        List<ActionDescriptor> choices = [];
        if (EventElementCore.IsProject(ElementCore.Data.Kind))
        {
            choices.Add(Choice("folder.pad", "This Pad's Project", () => ChooseAsync(core => core.Set(core.Data with { Folder = string.Empty })), ElementCore.Data.Folder.Length == 0));
        }

        choices.Add(Choice("folder.pick", choose, () => PickFolder() is { Length: > 0 } folder ? ChooseAsync(core => core.Set(core.Data with { Folder = folder })) : Task.CompletedTask,
            toolTip: ElementCore.Data.Folder.Length == 0 ? null : ElementCore.Data.Folder));
        return choices;
    }

    private IReadOnlyList<ActionDescriptor> Filters() =>
    [
        Choice("filter.all", "Any Name", () => FilterAsync(string.Empty), ElementCore.Data.Filter.Length == 0),
        Choice("filter.pdf", "PDF", () => FilterAsync("*.pdf"), ElementCore.Data.Filter == "*.pdf"),
        Choice("filter.pictures", "Pictures", () => FilterAsync("*.png; *.jpg; *.jpeg; *.webp"), ElementCore.Data.Filter.StartsWith("*.png", StringComparison.Ordinal)),
        Choice("filter.own", "Own Pattern…", async () =>
        {
            if (Host is not null && await Host.PromptAsync("File names", "Which names count? For example *.pdf; report*", ElementCore.Data.Filter) is { } filter)
            {
                await FilterAsync(filter);
            }
        })
    ];

    private Task FilterAsync(string filter) => ChooseAsync(core => core.Set(core.Data with { Filter = filter }));

    private IReadOnlyList<ActionDescriptor> Minutes() =>
    [
        .. MinuteChoices.Select(m => Choice($"every.{m}", EventElementCore.Span(m), () => ChooseAsync(core => core.Set(core.Data with { Minutes = m })), ElementCore.Data.Minutes == m)),
        Choice("every.own", "Other…", async () =>
        {
            if (Host is not null && await Host.PromptAsync("Every", "How many minutes?", ElementCore.Data.Minutes.ToString(CultureInfo.InvariantCulture)) is { } typed
                && int.TryParse(typed, NumberStyles.Integer, CultureInfo.CurrentCulture, out int minutes))
            {
                await ChooseAsync(core => core.Set(core.Data with { Minutes = minutes }));
            }
        })
    ];

    private IReadOnlyList<ActionDescriptor> Times() =>
    [
        .. new[] { 7, 8, 9, 12, 15, 17, 20 }.Select(h => Choice($"at.{h}", $"{h:00}:00", () => AtAsync(new TimeOnly(h, 0)), ElementCore.Data.At == new TimeOnly(h, 0))),
        Choice("at.own", "Other…", async () =>
        {
            if (Host is not null && await Host.PromptAsync("At", "Which time of day? For example 14:30", ElementCore.Detail) is { } typed
                && (TimeOnly.TryParse(typed, CultureInfo.CurrentCulture, out TimeOnly at) || TimeOnly.TryParse(typed, CultureInfo.InvariantCulture, out at)))
            {
                await AtAsync(at);
            }
        })
    ];

    private Task AtAsync(TimeOnly at) => ChooseAsync(core => core.Set(core.Data with { At = at }));
}
