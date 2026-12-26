using System.Globalization;
using System.Text.Json.Serialization;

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

    AtTime,
    Every,
    TimerEnds,
    ReminderDue,

    FileNew,
    FileChanged,

    Commit,
    BranchChanged,

    TrainingStarted,
    TrainingFinished,
    MemoryRecovered,
    MovedToProcessor,
    DeviceFailed,
    McpConnected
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
}

/// <summary>Core of the Event card. Its texts name a folder without its path.</summary>
public sealed class EventElementCore : ElementCoreBase<EventElementData>
{
    public const int MaxMinutes = 7 * 24 * 60;

    public EventElementCore(EventElementData? data = null)
        : base(Normalize(data ?? new EventElementData()))
    {
    }

    public bool IsChosen => Data.Kind != EventKind.None;

    public static EventElementCore Load(string? stored) => new(LoadData(stored, () => new EventElementData()));

    public void Set(EventElementData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        Data = Normalize(data);
    }

    public static bool IsFiles(EventKind kind) => kind is EventKind.FileNew or EventKind.FileChanged;

    public static bool IsProject(EventKind kind) => kind is EventKind.Commit or EventKind.BranchChanged;

    /// <summary>Something Idrak reports.</summary>
    public static bool IsIdrak(EventKind kind) => kind >= EventKind.TrainingStarted;

    /// <summary>The words of the source: "a file is added".</summary>
    public static string Words(EventKind kind) => kind switch
    {
        EventKind.CardAdded => "a card is added",
        EventKind.CardChanged => "a card is changed",
        EventKind.CardDeleted => "a card is deleted",
        EventKind.TaskTicked => "a task is ticked",
        EventKind.ListDone => "the last task of a list is done",
        EventKind.AtTime => "the time is",
        EventKind.Every => "it is time again, every",
        EventKind.TimerEnds => "a timer ends",
        EventKind.ReminderDue => "a reminder is due",
        EventKind.FileNew => "a file is added",
        EventKind.FileChanged => "a file is changed",
        EventKind.Commit => "a commit is made",
        EventKind.BranchChanged => "the branch changes",
        EventKind.TrainingStarted => "a training starts",
        EventKind.TrainingFinished => "a training is finished",
        EventKind.MemoryRecovered => "a model ran short of memory and went on",
        EventKind.MovedToProcessor => "model work moves to the processor",
        EventKind.DeviceFailed => "a graphics card fails",
        EventKind.McpConnected => "an MCP client connects",
        _ => "something happens"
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
        _ => string.Empty
    };

    public override string ToPlainText()
    {
        if (!IsChosen)
        {
            return string.Empty;
        }

        string link = IsFiles(Data.Kind) ? " to " : IsProject(Data.Kind) ? " in " : " ";
        if (Data.Kind == EventKind.FileChanged)
        {
            link = " in ";
        }

        string detail = Detail.Length == 0 ? string.Empty : link + Detail;
        return $"When {Words(Data.Kind)}{detail}{(IsFiles(Data.Kind) && Data.Filter.Length > 0 ? $" ({Data.Filter})" : string.Empty)}";
    }

    private static string Count(int count, string unit) => count == 1 ? $"1 {unit}" : $"{count} {unit}s";

    private static EventElementData Normalize(EventElementData data) => data with
    {
        Kind = Enum.IsDefined(data.Kind) ? data.Kind : EventKind.None,
        Minutes = Math.Clamp(data.Minutes, 1, MaxMinutes),
        Folder = data.Folder?.Trim() ?? string.Empty,
        Filter = data.Filter?.Trim() ?? string.Empty
    };
}
