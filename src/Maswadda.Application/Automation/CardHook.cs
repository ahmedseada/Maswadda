using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Elements;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.Application.Automation;

/// <summary>
/// "When … then …" on a card itself, or on one task of it, without an Event and a Hook card. It is stored in the card's metadata;
/// its switch, permission and history are in <see cref="AutomationSwitches"/> under <see cref="KeyOn"/>, so a copy, an import
/// and a hook that was changed from outside are off.
/// </summary>
public sealed record CardHook
{
    public const string MetadataName = "when";

    /// <summary>Hooks on one card.</summary>
    public const int MaxOnCard = 8;

    public Guid Id { get; init; } = Guid.NewGuid();

    public EventElementData When { get; init; } = new();

    public HookElementData Do { get; init; } = new();

    /// <summary>The text of the one task it is for; null for the whole card.</summary>
    public string? Row { get; init; }

    /// <summary>Exactly what is stored of it: the switch holds for this text.</summary>
    [JsonIgnore]
    public string Stored { get; private init; } = string.Empty;

    /// <summary>For example "When an agent finishes well, tick the tasks it worked on".</summary>
    [JsonIgnore]
    public string Sentence => $"When {EventWords}{(Detail.Length == 0 ? string.Empty : " " + Detail)}, {Words(Do.Action, Row is not null, ActionIsOnLinked)}";

    [JsonIgnore]
    public string EventWords => Words(When.Kind, Row is not null);

    [JsonIgnore]
    public string Detail => new EventElementCore(When).Detail;

    /// <summary>It runs the linked card, because its own cannot run.</summary>
    public bool ActionIsOnLinked { get; init; }

    /// <summary>The id its switch is kept under: another one on every card, so a copy never shares it.</summary>
    public Guid KeyOn(Guid cardId)
    {
        byte[] both = [.. cardId.ToByteArray(), .. Id.ToByteArray()];
        return new Guid(SHA256.HashData(both).AsSpan(0, 16));
    }

    public static IReadOnlyList<CardHook> Of(CanvasItem card)
    {
        ArgumentNullException.ThrowIfNull(card);
        return card.Metadata is { } stored && stored.Contains($"\"{MetadataName}\"", StringComparison.Ordinal) ? Of(CardMetadata.Parse(stored)) : [];
    }

    public static IReadOnlyList<CardHook> Of(CardMetadata metadata)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        if (metadata.GetText(MetadataName) is not { } text)
        {
            return [];
        }

        try
        {
            using JsonDocument all = JsonDocument.Parse(text);
            return all.RootElement.ValueKind != JsonValueKind.Array ? [] :
            [
                .. all.RootElement.EnumerateArray().Take(MaxOnCard).Where(e => e.ValueKind == JsonValueKind.Object)
                    .Select(e => (Hook: ElementJson.Deserialize<CardHook>(e.GetRawText())!, Text: e.GetRawText()))
                    .Where(h => h.Hook.Id != Guid.Empty && h.Hook.When is not null && h.Hook.Do is not null)
                    .Select(h => h.Hook.Tidied() with { Stored = h.Text }).DistinctBy(h => h.Id)
            ];
        }
        catch (JsonException)
        {
            return []; // of a newer Maswadda, or broken: it does nothing
        }
    }

    /// <summary>The hook of <paramref name="card"/> whose switch is <paramref name="key"/>.</summary>
    public static CardHook? Find(CanvasItem card, Guid key) => Of(card).FirstOrDefault(h => h.KeyOn(card.Id) == key);

    /// <summary>The metadata with this hook in it, in its old place or at the end.</summary>
    public CardMetadata In(CardMetadata metadata)
    {
        List<CardHook> all = [.. Of(metadata)];
        int at = all.FindIndex(h => h.Id == Id);
        if (at < 0)
        {
            all.Add(this);
        }
        else
        {
            all[at] = this;
        }

        return With(metadata, all);
    }

    public CardMetadata NotIn(CardMetadata metadata) => With(metadata, [.. Of(metadata).Where(h => h.Id != Id)]);

    /// <summary>The metadata without any hook, for what leaves this computer.</summary>
    public static CardMetadata Without(CardMetadata metadata)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        return metadata.WithText(MetadataName, null);
    }

    /// <summary>This hook as it will be read again: call it before it is saved, to know its <see cref="Stored"/>.</summary>
    public CardHook Ready()
    {
        CardHook tidy = Tidied();
        return tidy with { Stored = ElementJson.Serialize(tidy) };
    }

    // ---------------------------------------------------------------- what makes sense on which card

    /// <summary>The events to offer; empty for a card that takes no hook.</summary>
    /// <param name="canRun">Its type has an <see cref="ICardRunner"/>.</param>
    public static IReadOnlyList<EventKind> Events(CanvasItemType type, bool isRow, bool canRun)
    {
        if (type is CanvasItemType.Event or CanvasItemType.Hook)
        {
            return [];
        }

        if (isRow)
        {
            return type == CanvasItemType.TaskList ? [EventKind.AgentFinished, EventKind.TaskTicked] : [];
        }

        List<EventKind> kinds = type switch
        {
            CanvasItemType.Timer => [EventKind.TimerEnds],
            CanvasItemType.Reminder => [EventKind.ReminderDue],
            _ => []
        };
        if (!PrivateCards.Has(type) || type is CanvasItemType.AgenticCode or CanvasItemType.Chat)
        {
            kinds.Add(EventKind.AgentFinished);
        }

        if (type == CanvasItemType.TaskList)
        {
            kinds.AddRange([EventKind.TaskTicked, EventKind.ListDone]);
        }

        kinds.Add(EventKind.CardChanged);
        if (canRun)
        {
            kinds.AddRange([EventKind.AtTime, EventKind.Every]);
        }

        return kinds;
    }

    /// <summary>The actions to offer for <paramref name="kind"/>, the likeliest first.</summary>
    public static IReadOnlyList<HookAction> Actions(CanvasItemType type, bool isRow, EventKind kind)
    {
        List<HookAction> actions = type == CanvasItemType.TaskList && kind == EventKind.AgentFinished ? [HookAction.TickWorked] : [];
        if (kind is EventKind.TimerEnds or EventKind.ReminderDue or EventKind.AtTime or EventKind.Every)
        {
            actions.Add(HookAction.Run);
        }

        actions.AddRange([HookAction.Notify, HookAction.AddCard]);
        if (!isRow)
        {
            if (type != CanvasItemType.TaskList)
            {
                actions.Add(HookAction.Tick);
            }

            if (HookActions.TakesText(type))
            {
                actions.Add(HookAction.AddLine);
            }

            actions.Add(HookAction.Colour);
        }

        return actions.Contains(HookAction.Run) ? actions : [.. actions, HookAction.Run];
    }

    /// <summary>Whether <paramref name="action"/> works on the card itself; <see cref="HookAction.Run"/> does only where the card can run.</summary>
    public static bool IsOnItself(HookAction action, bool canRun) => action switch
    {
        HookAction.TickWorked or HookAction.Tick or HookAction.Colour or HookAction.AddLine => true,
        HookAction.Run => canRun,
        _ => false
    };

    /// <summary>The first choice for a card: it is only shown, and off, until the user takes it.</summary>
    public static CardHook? Suggest(CanvasItemType type, string? row, bool canRun)
    {
        IReadOnlyList<EventKind> kinds = Events(type, row is not null, canRun);
        if (kinds.Count == 0)
        {
            return null;
        }

        HookAction action = Actions(type, row is not null, kinds[0])[0];
        return new CardHook
        {
            When = new EventElementData { Kind = kinds[0] },
            Do = new HookElementData { Action = action },
            Row = row,
            ActionIsOnLinked = action == HookAction.Run && !canRun
        };
    }

    public static string Words(EventKind kind, bool isRow) => kind switch
    {
        EventKind.CardChanged => "this card is changed",
        EventKind.TaskTicked => isRow ? "this task is ticked" : "a task here is ticked",
        EventKind.ListDone => "its last task is done",
        EventKind.TimerEnds => "it ends",
        EventKind.ReminderDue => "it is due",
        _ => EventElementCore.Words(kind)
    };

    public static string Words(HookAction action, bool isRow, bool onLinked) => action switch
    {
        HookAction.TickWorked => isRow ? "tick this task" : "tick the tasks it worked on",
        HookAction.Tick => "tick this card",
        HookAction.Colour => "colour this card",
        HookAction.AddLine => "add a line to this card",
        HookAction.Run => onLinked ? "run the linked card" : "run this card",
        _ => HookElementCore.Words(action)
    };

    private CardHook Tidied() => this with
    {
        When = new EventElementCore(When).Data,
        Do = new HookElementCore(Do).Data,
        Row = string.IsNullOrWhiteSpace(Row) ? null : Row.Trim()
    };

    private static CardMetadata With(CardMetadata metadata, IReadOnlyList<CardHook> all) =>
        metadata.WithText(MetadataName, all.Count == 0 ? null : $"[{string.Join(',', all.Take(MaxOnCard).Select(h => h.Stored.Length > 0 ? h.Stored : h.Ready().Stored))}]");
}
