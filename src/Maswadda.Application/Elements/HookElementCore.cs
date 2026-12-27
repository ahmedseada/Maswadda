using System.Text.Json.Serialization;

namespace Maswadda.Application.Elements;

/// <summary>What a Hook looks at before it acts. Values are stored by name.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<HookCheck>))]
public enum HookCheck
{
    None = 0,

    /// <summary>The event's text holds <see cref="HookElementData.CheckText"/>.</summary>
    Contains,

    MondayToFriday,
    SundayToThursday,

    /// <summary>Not a check: it acts <see cref="HookElementData.WaitMinutes"/> later.</summary>
    Wait,

    /// <summary>The user's model answers the yes/no question in <see cref="HookElementData.CheckText"/>.</summary>
    Ask
}

/// <summary>The one thing a Hook does. Values are stored by name.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<HookAction>))]
public enum HookAction
{
    /// <summary>Nothing chosen yet.</summary>
    None = 0,

    Notify,

    /// <summary>A new text card below the hook, with the event's text.</summary>
    AddCard,

    /// <summary>A line at the end of the linked text or list.</summary>
    AddLine,

    Tick,
    Colour,

    /// <summary>The linked card comes beside the hook.</summary>
    Move,

    /// <summary>Runs the linked card through its <see cref="Automation.ICardRunner"/>.</summary>
    Run,

    Summarize,
    Translate,
    Tag,

    /// <summary>A new issue or work item in the repository of the linked Repository card, after the user's yes to each one.</summary>
    CreateIssue,

    /// <summary>Ticks the tasks that an agent was given and worked on; only after a run that ended well.</summary>
    TickWorked,

    /// <summary>The opposite of <see cref="Tick"/>.</summary>
    Untick,

    /// <summary>Every task of a list.</summary>
    TickAll,

    UntickAll
}

/// <summary>Stored data of a Hook card. Its switch, its permission and its history are kept apart: a copy of the card is off.</summary>
public sealed record HookElementData
{
    public HookAction Action { get; init; }

    public HookCheck Check { get; init; }

    /// <summary>The words to look for, or the yes/no question.</summary>
    public string CheckText { get; init; } = string.Empty;

    public int WaitMinutes { get; init; } = 10;

    /// <summary>For <see cref="HookAction.Colour"/>: "#RRGGBB".</summary>
    public string Colour { get; init; } = "#DCFCE7";

    /// <summary>The user's own words for a notification, a card, a line or an issue; null for those of the event.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Message { get; init; }

    /// <summary>It also works while its pad is closed, as long as the app runs and the pad exists.</summary>
    public bool WorksWhileClosed { get; init; } = true;
}

/// <summary>Core of the Hook card.</summary>
public sealed class HookElementCore : ElementCoreBase<HookElementData>
{
    public const int MaxCheckText = 300;

    public HookElementCore(HookElementData? data = null)
        : base(Normalize(data ?? new HookElementData()))
    {
    }

    public bool IsChosen => Data.Action != HookAction.None;

    public static HookElementCore Load(string? stored) => new(LoadData(stored, () => new HookElementData()));

    public void Set(HookElementData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        Data = Normalize(data);
    }

    /// <summary>It acts on a linked card.</summary>
    public static bool NeedsTarget(HookAction action) => action is not (HookAction.None or HookAction.Notify or HookAction.AddCard);

    /// <summary>The user's model writes the text.</summary>
    public static bool UsesModel(HookAction action) => action is HookAction.Summarize or HookAction.Translate or HookAction.Tag;

    /// <summary>It writes a line that can be the user's own (<see cref="HookElementData.Message"/>).</summary>
    public static bool TakesMessage(HookAction action) => action is HookAction.Notify or HookAction.AddCard or HookAction.AddLine or HookAction.CreateIssue;

    public static string Words(HookAction action) => action switch
    {
        HookAction.Notify => "show a notification",
        HookAction.AddCard => "add a card with its text",
        HookAction.AddLine => "add a line to",
        HookAction.Tick => "tick",
        HookAction.Colour => "colour",
        HookAction.Move => "bring here",
        HookAction.Run => "run",
        HookAction.Summarize => "summarize it into",
        HookAction.Translate => "translate it into",
        HookAction.Tag => "write tags for it into",
        HookAction.CreateIssue => "create an issue in",
        HookAction.TickWorked => "tick the tasks it worked on in",
        HookAction.Untick => "untick",
        HookAction.TickAll => "tick all tasks of",
        HookAction.UntickAll => "untick all tasks of",
        _ => "do something"
    };

    /// <summary>The words of the check: "if it contains “invoice”"; empty without one.</summary>
    public string CheckWords => Data.Check switch
    {
        HookCheck.Contains => $"if it contains “{Data.CheckText}”",
        HookCheck.MondayToFriday => "from Monday to Friday",
        HookCheck.SundayToThursday => "from Sunday to Thursday",
        HookCheck.Wait => $"after {EventElementCore.Span(Data.WaitMinutes)}",
        HookCheck.Ask => $"if the model says yes to “{Data.CheckText}”",
        _ => string.Empty
    };

    public override string ToPlainText()
    {
        if (!IsChosen)
        {
            return string.Empty;
        }

        string target = NeedsTarget(Data.Action) ? " the linked card" : string.Empty;
        return $"{Capital(Words(Data.Action))}{target}{(Data.Check == HookCheck.None ? string.Empty : ", " + CheckWords)}";
    }

    public static string Capital(string words) => words.Length == 0 ? words : char.ToUpperInvariant(words[0]) + words[1..];

    private static HookElementData Normalize(HookElementData data)
    {
        string text = (data.CheckText ?? string.Empty).Trim();
        text = text.Length > MaxCheckText ? text[..MaxCheckText] : text;
        string? message = data.Message?.Trim() is { Length: > 0 } own ? own.Length > MaxCheckText ? own[..MaxCheckText] : own : null;
        HookCheck check = Enum.IsDefined(data.Check) ? data.Check : HookCheck.None;
        return data with
        {
            Action = Enum.IsDefined(data.Action) ? data.Action : HookAction.None,
            Check = check is HookCheck.Contains or HookCheck.Ask && text.Length == 0 ? HookCheck.None : check,
            CheckText = text,
            Message = message,
            WaitMinutes = Math.Clamp(data.WaitMinutes, 1, 24 * 60),
            Colour = ColorValue.TryParse(data.Colour, out _) ? data.Colour : "#DCFCE7"
        };
    }
}
