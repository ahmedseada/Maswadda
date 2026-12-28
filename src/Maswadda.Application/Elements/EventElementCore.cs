using System.Globalization;
using System.Text.Json.Serialization;
using Maswadda.Application.Repositories;

namespace Maswadda.Application.Elements;

/// <summary>What an Event card notices. Values are stored by name.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<EventKind>))]
public enum EventKind
{
    /// <summary>Nothing chosen yet.</summary>
    None = 0,

    CardAdded,
    CardChanged,
    CardDeleted,
    TaskTicked,
    ListDone,

    /// <summary>The user went on to a phase of a Phases card, or on from one.</summary>
    PhaseStarted,
    PhaseFinished,

    AtTime,
    Every,
    TimerEnds,
    ReminderDue,

    FileNew,
    FileChanged,

    Commit,
    BranchChanged,

    BuildFailed,
    ReviewRequested,
    NewIssue,

    /// <summary>A run of an agent that Maswadda started is over; <see cref="EventElementData.AgentEnd"/> says which ends count.</summary>
    AgentFinished,

    TrainingStarted,
    TrainingFinished,
    MemoryRecovered,
    MovedToProcessor,
    DeviceFailed,
    McpConnected
}

/// <summary>Which ends of an agent's run count. Values are stored by name.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<AgentEnds>))]
public enum AgentEnds
{
    /// <summary>Only one that is known to be good.</summary>
    Well = 0,

    /// <summary>It failed or was stopped.</summary>
    NotWell,

    /// <summary>Every end, also one that Maswadda cannot judge.</summary>
    Any
}

/// <summary>Stored data of an Event card. Whether it is switched on, and what it saw, are kept apart: a copy of the card is off.</summary>
public sealed record EventElementData
{
    public EventKind Kind { get; init; }

    /// <summary>For <see cref="EventKind.AtTime"/>: a time of day on this computer's clock.</summary>
    public TimeOnly At { get; init; } = new(9, 0);

    /// <summary>For <see cref="EventKind.Every"/>.</summary>
    public int Minutes { get; init; } = 60;

    /// <summary>The watched folder, or a repository; empty for the project of the pad.</summary>
    public string Folder { get; init; } = string.Empty;

    /// <summary>Which file names count, such as "*.pdf; *.docx"; empty for all.</summary>
    public string Filter { get; init; } = string.Empty;

    /// <summary>The page of the repository on GitHub, GitLab or Azure DevOps, without any user name or token; empty until one is chosen.</summary>
    public string Repository { get; init; } = string.Empty;

    /// <summary>For <see cref="EventKind.AgentFinished"/>.</summary>
    public AgentEnds AgentEnd { get; init; }
}

/// <summary>Core of the Event card. Its texts name a folder without its path.</summary>
public sealed class EventElementCore : ElementCoreBase<EventElementData>
{
    public const int MaxMinutes = 7 * 24 * 60;

    public EventElementCore(EventElementData? data = null)
        : base(Normalize(data ?? new EventElementData()))
    {
    }

    /// <summary>The repository of a repository event; null until one is chosen.</summary>
    public RepositoryAddress? Repository => IsRepository(Data.Kind) ? RepositoryAddress.ParseStored(Data.Repository) : null;

    public bool IsChosen => Data.Kind != EventKind.None;

    public static EventElementCore Load(string? stored) => new(LoadData(stored, () => new EventElementData()));

    public void Set(EventElementData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        Data = Normalize(data);
    }

    public static bool IsFiles(EventKind kind) => kind is EventKind.FileNew or EventKind.FileChanged;

    public static bool IsProject(EventKind kind) => kind is EventKind.Commit or EventKind.BranchChanged;

    /// <summary>Something on GitHub, GitLab or Azure DevOps, which is asked every few minutes.</summary>
    public static bool IsRepository(EventKind kind) => kind is EventKind.BuildFailed or EventKind.ReviewRequested or EventKind.NewIssue;

    /// <summary>Something Idrak reports.</summary>
    public static bool IsIdrak(EventKind kind) => kind >= EventKind.TrainingStarted;

    /// <summary>The words of the source: "a file is added".</summary>
    /// <param name="words">What the service of the repository calls its things.</param>
    public static string Words(EventKind kind, RepositoryWords? words = null) => kind switch
    {
        EventKind.BuildFailed => $"a {words?.Build ?? "build"} fails",
        EventKind.ReviewRequested => "my review is requested",
        EventKind.NewIssue => $"a new {words?.Issue ?? "issue"} is opened",
        EventKind.CardAdded => "a card is added",
        EventKind.CardChanged => "a card is changed",
        EventKind.CardDeleted => "a card is deleted",
        EventKind.TaskTicked => "a task is ticked",
        EventKind.ListDone => "the last task of a list is done",
        EventKind.PhaseStarted => "a phase is started",
        EventKind.PhaseFinished => "a phase is finished",
        EventKind.AtTime => "the time is",
        EventKind.Every => "it is time again, every",
        EventKind.TimerEnds => "a timer ends",
        EventKind.ReminderDue => "a reminder is due",
        EventKind.FileNew => "a file is added",
        EventKind.FileChanged => "a file is changed",
        EventKind.Commit => "a commit is made",
        EventKind.BranchChanged => "the branch changes",
        EventKind.AgentFinished => "an agent finishes",
        EventKind.TrainingStarted => "a training starts",
        EventKind.TrainingFinished => "a training is finished",
        EventKind.MemoryRecovered => "a model ran short of memory and went on",
        EventKind.MovedToProcessor => "model work moves to the processor",
        EventKind.DeviceFailed => "a graphics card fails",
        EventKind.McpConnected => "an MCP client connects",
        _ => "something happens"
    };

    public static string Words(AgentEnds end) => end switch
    {
        AgentEnds.NotWell => "with a failure or a stop",
        AgentEnds.Any => "in any way",
        _ => "well"
    };

    /// <summary>"10 minutes", "2 hours", "1 day".</summary>
    public static string Span(int minutes) => minutes switch
    {
        _ when minutes % 1440 == 0 => Count(minutes / 1440, "day"),
        _ when minutes % 60 == 0 => Count(minutes / 60, "hour"),
        _ => Count(minutes, "minute")
    };

    /// <summary>The last part of a path, as the card shows it.</summary>
    public static string FolderName(string folder)
    {
        string trimmed = folder.TrimEnd('\\', '/');
        string name = Path.GetFileName(trimmed);
        return name.Length > 0 ? name : trimmed;
    }

    /// <summary>The extra words after the source: the time, the folder, the filter; empty when there is nothing more to choose.</summary>
    public string Detail => Data.Kind switch
    {
        EventKind.AtTime => Data.At.ToString("HH:mm", CultureInfo.InvariantCulture),
        EventKind.Every => Span(Data.Minutes),
        EventKind.FileNew or EventKind.FileChanged => Data.Folder.Length == 0 ? "a folder" : FolderName(Data.Folder),
        EventKind.Commit or EventKind.BranchChanged => Data.Folder.Length == 0 ? "this pad's project" : FolderName(Data.Folder),
        EventKind.BuildFailed or EventKind.ReviewRequested or EventKind.NewIssue => Repository?.Label ?? "a repository",
        EventKind.AgentFinished => Words(Data.AgentEnd),
        _ => string.Empty
    };

    public override string ToPlainText()
    {
        return IsChosen ? $"When {Words(Data.Kind, Repository?.Words)}{DetailWords}" : string.Empty;
    }

    /// <summary><see cref="Detail"/> as it follows the source: " to Downloads (*.pdf)"; empty when there is nothing more to say.</summary>
    public string DetailWords
    {
        get
        {
            string link = Data.Kind == EventKind.FileNew ? " to " : IsFiles(Data.Kind) || IsProject(Data.Kind) || IsRepository(Data.Kind) ? " in " : " ";
            return (Detail.Length == 0 ? string.Empty : link + Detail) + (IsFiles(Data.Kind) && Data.Filter.Length > 0 ? $" ({Data.Filter})" : string.Empty);
        }
    }

    private static string Count(int count, string unit) => count == 1 ? $"1 {unit}" : $"{count} {unit}s";

    private static EventElementData Normalize(EventElementData data) => data with
    {
        Kind = Enum.IsDefined(data.Kind) ? data.Kind : EventKind.None,
        Minutes = Math.Clamp(data.Minutes, 1, MaxMinutes),
        Folder = data.Folder?.Trim() ?? string.Empty,
        Filter = data.Filter?.Trim() ?? string.Empty,
        AgentEnd = Enum.IsDefined(data.AgentEnd) ? data.AgentEnd : AgentEnds.Well,
        Repository = RepositoryAddress.ParseStored(data.Repository)?.WebAddress ?? string.Empty
    };
}
