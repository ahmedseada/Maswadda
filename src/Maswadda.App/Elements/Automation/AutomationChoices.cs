using System.Globalization;
using Maswadda.App.Actions;
using Maswadda.App.ProjectFolders;
using Maswadda.App.Validation;
using Maswadda.App.ViewModels;
using Maswadda.Application.Automation;
using Maswadda.Application.Elements;
using Maswadda.Application.Git;
using Maswadda.Application.Ports;
using Maswadda.Application.Repositories;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>The settings of an event as menus: one set for the Event card and for "When…" on a card.</summary>
/// <param name="card">The card they are shown for.</param>
/// <param name="prefix">Of the ids of the choices.</param>
internal sealed class EventChoices(CanvasItemViewModel card, string prefix, Func<EventElementData> data, Func<Func<EventElementData, EventElementData>, Task> set, Action<Exception> onError)
{
    private static readonly int[] MinuteChoices = [1, 5, 10, 15, 30, 60, 120, 240, 720, 1440];

    /// <summary>Asks git where a folder came from; tests replace it.</summary>
    public Func<string, Task<GitResult<string>>> ReadOrigin { get; set; } =
        folder => new GitRepository(new ProcessSandboxedCommandRunner(GitPanelAllowlist.Create())).ReadOriginAsync(folder);

    private EventElementData Data => data();

    private RepositoryAddress? Repository => new EventElementCore(Data).Repository;

    private bool IsGuest => (card.Host as BoardViewModel)?.IsGuestPad == true;

    public static string MenuWords(EventKind kind) => kind switch
    {
        EventKind.AtTime => "at a time of day",
        EventKind.Every => "every few minutes or hours",
        _ => EventElementCore.Words(kind)
    };

    public static string? ToolTipOf(EventKind kind) => kind switch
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

    /// <summary>The words after the source, each with its choices: the folder, the time, the end of an agent.</summary>
    public IReadOnlyList<SentencePart> Parts()
    {
        string detail = new EventElementCore(Data).Detail;
        return Data.Kind switch
        {
            EventKind.FileNew or EventKind.FileChanged =>
            [
                new(Data.Kind == EventKind.FileNew ? "to" : "in"), new(detail, Folders("Choose a Folder…")),
                new(Data.Filter.Length == 0 ? "any name" : Data.Filter, Filters())
            ],
            EventKind.Commit or EventKind.BranchChanged => [new("in"), new(detail, Folders("Another Repository…"))],
            EventKind.BuildFailed or EventKind.ReviewRequested or EventKind.NewIssue => [new("in"), new(detail, Repositories())],
            EventKind.Every => [new(detail, Minutes())],
            EventKind.AtTime => [new(detail, Times())],
            EventKind.AgentFinished => [new(detail, [.. Enum.GetValues<AgentEnds>().Select(e =>
                Choice($"end.{e}", HookElementCore.Capital(EventElementCore.Words(e)), () => set(d => d with { AgentEnd = e }), Data.AgentEnd == e))])],
            _ => []
        };
    }

    /// <summary>The data for a newly chosen event. It asks for the folder of a file event, and takes the only repository of the pad.</summary>
    public EventElementData Chosen(EventKind kind)
    {
        EventElementData now = Data;
        string folder = now.Folder;
        if (EventElementCore.IsFiles(kind) != EventElementCore.IsFiles(now.Kind) || EventElementCore.IsProject(kind) != EventElementCore.IsProject(now.Kind))
        {
            folder = string.Empty; // a folder of documents is no repository, and the other way round
        }

        if (EventElementCore.IsFiles(kind) && folder.Length == 0)
        {
            folder = PickFolder() ?? string.Empty;
        }

        string repository = EventElementCore.IsRepository(kind) ? now.Repository : string.Empty;
        if (EventElementCore.IsRepository(kind) && repository.Length == 0 && OnPad() is [var only])
        {
            repository = only.WebAddress;
        }

        return now with { Kind = kind, Folder = folder, Repository = repository };
    }

    /// <summary>The repositories of the Repository cards on this pad.</summary>
    private IReadOnlyList<RepositoryAddress> OnPad() =>
        [.. ((card.Host as BoardViewModel)?.Items ?? []).OfType<RepositoryElementViewModel>().Select(c => c.Repository).OfType<RepositoryAddress>().Distinct()];

    private IReadOnlyList<ActionDescriptor> Repositories() =>
    [
        new ActionDescriptor($"{prefix}.repository.pad", "From a Repository Card")
        {
            // Read when the menu opens: the card may be newer than this sentence.
            LazyChildren = () => OnPad() is { Count: > 0 } some
                ? [.. some.Select(r => Choice($"repository.{r.WebAddress}", r.Label, () => RepositoryAsync(r), r == Repository, r.ServiceName))]
                : [Choice("repository.none", "No Repository Card on This Pad", () => Task.CompletedTask) with { IsEnabled = false }]
        },
        Choice("repository.project", "Of This Pad's Project", UseProjectAsync, toolTip: "The place on the web that the project folder of this pad came from"),
        Choice("repository.address", "Address…", async () =>
        {
            if (!IsGuest && card.Host is { } host && await host.PromptAsync("Repository", "Its address on GitHub, GitLab or Azure DevOps", Data.Repository) is { Length: > 0 } typed)
            {
                await UseAddressAsync(typed);
            }
        }, toolTip: Repository?.WebAddress)
    ];

    private Task RepositoryAsync(RepositoryAddress repository) => set(d => d with { Repository = repository.WebAddress });

    private async Task UseProjectAsync()
    {
        if (IsGuest || card.Host is not BoardViewModel board)
        {
            return;
        }

        if (ProjectFolderOrder.PadFolder(board) is not { } folder)
        {
            card.SayOfHook("This pad has no project folder. Link one to the pad, or type the address.");
            return;
        }

        GitResult<string> origin = await ReadOrigin(folder);
        if (!card.IsClosed)
        {
            await UseAddressAsync(origin.Value);
        }
    }

    private async Task UseAddressAsync(string? address)
    {
        if (RepositoryAddress.Parse(address, card.OwnGitLabServer) is { } repository)
        {
            await RepositoryAsync(repository);
            return;
        }

        card.SayOfHook("This is not a repository on GitHub, GitLab or Azure DevOps. Example: https://github.com/owner/name. For your own GitLab server, type that server in Settings › Integrations first.");
    }

    private string? PickFolder() => card.Host?.CreateActionContext().Board.CreationServices?.PickFolder("Choose the folder to watch");

    private IReadOnlyList<ActionDescriptor> Folders(string choose)
    {
        List<ActionDescriptor> choices = [];
        if (EventElementCore.IsProject(Data.Kind))
        {
            choices.Add(Choice("folder.pad", "This Pad's Project", () => set(d => d with { Folder = string.Empty }), Data.Folder.Length == 0));
        }

        choices.Add(Choice("folder.pick", choose, () => PickFolder() is { Length: > 0 } folder ? set(d => d with { Folder = folder }) : Task.CompletedTask,
            toolTip: Data.Folder.Length == 0 ? null : Data.Folder));
        return choices;
    }

    private IReadOnlyList<ActionDescriptor> Filters() =>
    [
        Choice("filter.all", "Any Name", () => FilterAsync(string.Empty), Data.Filter.Length == 0),
        Choice("filter.pdf", "PDF", () => FilterAsync("*.pdf"), Data.Filter == "*.pdf"),
        Choice("filter.pictures", "Pictures", () => FilterAsync("*.png; *.jpg; *.jpeg; *.webp"), Data.Filter.StartsWith("*.png", StringComparison.Ordinal)),
        Choice("filter.own", "Own Pattern…", async () =>
        {
            if (card.Host is { } host && await host.PromptAsync("File names", "Which names count? For example *.pdf; report*", Data.Filter) is { } filter)
            {
                await FilterAsync(filter);
            }
        })
    ];

    private Task FilterAsync(string filter) => set(d => d with { Filter = filter });

    private IReadOnlyList<ActionDescriptor> Minutes() =>
    [
        .. MinuteChoices.Select(m => Choice($"every.{m}", EventElementCore.Span(m), () => set(d => d with { Minutes = m }), Data.Minutes == m)),
        Choice("every.own", "Other…", async () =>
        {
            if (card.Host is { } host && await host.PromptAsync("Every", "How many minutes?", Data.Minutes.ToString(CultureInfo.InvariantCulture)) is { } typed
                && int.TryParse(typed, NumberStyles.Integer, CultureInfo.CurrentCulture, out int minutes))
            {
                await set(d => d with { Minutes = minutes });
            }
        })
    ];

    private IReadOnlyList<ActionDescriptor> Times() =>
    [
        .. new[] { 7, 8, 9, 12, 15, 17, 20 }.Select(h => Choice($"at.{h}", $"{h:00}:00", () => AtAsync(new TimeOnly(h, 0)), Data.At == new TimeOnly(h, 0))),
        Choice("at.own", "Other…", async () =>
        {
            if (card.Host is { } host && await host.PromptAsync("At", "Which time of day? For example 14:30", new EventElementCore(Data).Detail) is { } typed
                && (TimeOnly.TryParse(typed, CultureInfo.CurrentCulture, out TimeOnly at) || TimeOnly.TryParse(typed, CultureInfo.InvariantCulture, out at)))
            {
                await AtAsync(at);
            }
        })
    ];

    private Task AtAsync(TimeOnly at) => set(d => d with { At = at });

    private ActionDescriptor Choice(string id, string label, Func<Task> choose, bool? isChecked = null, string? toolTip = null) =>
        new($"{prefix}.{id}".ToLowerInvariant(), label, new AsyncRelayCommand(choose, onError: onError)) { IsChecked = isChecked, ToolTip = toolTip };
}

/// <summary>The settings of an action as menus: one set for the Hook card and for "When…" on a card.</summary>
internal sealed class HookChoices(CanvasItemViewModel card, string prefix, Func<HookElementData> data, Func<Func<HookElementData, HookElementData>, Task> set, Action<Exception> onError)
{
    private static readonly (string Name, string Hex)[] Colours =
        [("Green", "#DCFCE7"), ("Yellow", "#FEF3C7"), ("Blue", "#DBEAFE"), ("Pink", "#FCE7F3"), ("Dark", "#1E293B")];

    private static readonly int[] Waits = [1, 5, 10, 30, 60, 240];

    private HookElementData Data => data();

    public bool IsAiOn => card.Host?.CreateActionContext().IsAiEnabled != false;

    public string AiToolTip => IsAiOn ? "The chat model you chose in Settings" : "AI is switched off in Settings";

    /// <summary>What an action still needs a line for.</summary>
    public static string LineHint(HookAction action, AutomationEngine? engine) => action switch
    {
        HookAction.CreateIssue => "Draw a line from this card to a Repository card.",
        HookAction.Run => $"Draw a line from this card to a card that runs: {string.Join(", ", (engine?.Runners.Keys ?? []).Select(t => ElementRegistry.Default.Get(t).DisplayName).Order())}.",
        HookAction.TickWorked or HookAction.TickAll or HookAction.UntickAll => "Draw a line from this card to a Task List.",
        HookAction.AddLine or HookAction.Summarize or HookAction.Translate or HookAction.Tag => "Draw a line from this card to a text or a list.",
        _ => "Draw a line from this card to another one."
    };

    public SentencePart ColourPart() => new(
        Colours.FirstOrDefault(c => c.Hex.Equals(Data.Colour, StringComparison.OrdinalIgnoreCase)).Name?.ToLowerInvariant() ?? Data.Colour,
        [.. Colours.Select(c => Choice($"colour.{c.Name}", c.Name, () => set(d => d with { Colour = c.Hex }), c.Hex.Equals(Data.Colour, StringComparison.OrdinalIgnoreCase)))]);

    /// <summary>What it writes: the event's own words, or the user's.</summary>
    public SentencePart MessagePart() => new(Data.Message is { } own ? $"“{own}”" : "the event's words",
    [
        Choice("words.event", "The Event's Words", () => set(d => d with { Message = null }), Data.Message is null),
        Choice("words.own", "Own Words…", async () =>
        {
            if (card.Host is { } host && await host.PromptAsync("Own words", "What should it say?", Data.Message ?? string.Empty) is { } typed)
            {
                await set(d => d with { Message = typed });
            }
        }, Data.Message is not null)
    ]);

    /// <param name="leavesOutModel">Nothing of this card goes to a model.</param>
    public SentencePart CheckPart(bool leavesOutModel = false)
    {
        List<ActionDescriptor> checks =
        [
            Choice("if.none", "Every Time", () => set(d => d with { Check = HookCheck.None }), Data.Check == HookCheck.None),
            Choice("if.contains", "If It Contains…", () => AskTextAsync(HookCheck.Contains, "If it contains", "Which words must be in the event?"), Data.Check == HookCheck.Contains),
            Choice("if.monday", "From Monday to Friday", () => set(d => d with { Check = HookCheck.MondayToFriday }), Data.Check == HookCheck.MondayToFriday),
            Choice("if.sunday", "From Sunday to Thursday", () => set(d => d with { Check = HookCheck.SundayToThursday }), Data.Check == HookCheck.SundayToThursday),
            new ActionDescriptor($"{prefix}.if.wait", "Later")
            {
                Children =
                [
                    .. Waits.Select(m => Choice($"wait.{m}", $"After {EventElementCore.Span(m)}", () => set(d => d with { Check = HookCheck.Wait, WaitMinutes = m }), Data.Check == HookCheck.Wait && Data.WaitMinutes == m)),
                    Choice("wait.own", "Other…", AskWaitAsync)
                ]
            }
        ];
        if (!leavesOutModel)
        {
            checks.Add(Choice("if.ask", "If Your Model Says Yes to…", () => AskTextAsync(HookCheck.Ask, "Yes or no?", "Which question about the event must your model answer with yes?"), Data.Check == HookCheck.Ask,
                IsAiOn ? "Asks the chat model you chose in Settings. Its answer is only read as yes or no." : AiToolTip) with { IsEnabled = IsAiOn });
        }

        return new SentencePart(Data.Check == HookCheck.None ? "every time" : new HookElementCore(Data).CheckWords, checks);
    }

    private async Task AskTextAsync(HookCheck check, string title, string message)
    {
        string now = Data.Check == check ? Data.CheckText : string.Empty;
        if (card.Host is { } host && await host.PromptAsync(title, message, now) is { } text && !string.IsNullOrWhiteSpace(text))
        {
            await set(d => d with { Check = check, CheckText = text });
        }
    }

    private async Task AskWaitAsync()
    {
        if (card.Host is { } host && await host.PromptAsync("Later", "How many minutes after the event?", Data.WaitMinutes.ToString(CultureInfo.InvariantCulture)) is { } typed
            && int.TryParse(typed, NumberStyles.Integer, CultureInfo.CurrentCulture, out int minutes))
        {
            await set(d => d with { Check = HookCheck.Wait, WaitMinutes = minutes });
        }
    }

    private ActionDescriptor Choice(string id, string label, Func<Task> choose, bool? isChecked = null, string? toolTip = null) =>
        new($"{prefix}.{id}".ToLowerInvariant(), label, new AsyncRelayCommand(choose, onError: onError)) { IsChecked = isChecked, ToolTip = toolTip };
}
