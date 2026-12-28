using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Maswadda.Application.Calendar;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Elements;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.Application.Automation;

/// <summary>Which card a hook on a card listens to, or works on. Values are stored by name.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<HookPlace>))]
public enum HookPlace
{
    /// <summary>What the hook is on: the card, or the one task.</summary>
    Own = 0,

    /// <summary>For a hook on a task: the list with the task.</summary>
    WholeCard,

    /// <summary>The card that a line leads to; only for an action.</summary>
    Linked,

    /// <summary>One card of the pad that the user chose.</summary>
    Picked,

    /// <summary>Any other card of the pad; only for an event.</summary>
    Pad
}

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

    /// <summary>Whose event it is.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public HookPlace About { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public Guid? AboutCard { get; init; }

    /// <summary>The card that the action works on.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public HookPlace ActOn { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public Guid? ActOnCard { get; init; }

    /// <summary>Of a hook from before <see cref="ActOn"/>: it runs the linked card, because its own cannot run.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ActionIsOnLinked { get; init; }

    /// <summary>An event and an action are chosen.</summary>
    [JsonIgnore]
    public bool IsChosen => When.Kind != EventKind.None && Do.Action != HookAction.None;

    /// <summary>What the user still has to choose; null when nothing is missing.</summary>
    [JsonIgnore]
    public string? Missing =>
        EventElementCore.IsFiles(When.Kind) && When.Folder.Length == 0 ? "Choose the folder."
        : EventElementCore.IsRepository(When.Kind) && When.Repository.Length == 0 ? "Choose the repository."
        : null;

    /// <summary>A model reads the text of the event, so nothing of a private card may be in it.</summary>
    [JsonIgnore]
    public bool UsesModel => HookElementCore.UsesModel(Do.Action) || Do.Check == HookCheck.Ask;

    /// <summary>The one task the action works on; null when it works on a whole card.</summary>
    [JsonIgnore]
    public string? ActsOnRow => ActOn == HookPlace.Own ? Row : null;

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

    // ---------------------------------------------------------------- in words

    /// <summary>For example "When an agent finishes well, tick the tasks it worked on".</summary>
    /// <param name="type">The card it is on.</param>
    /// <param name="nameOf">The title of a card of the pad; null for one that is not there.</param>
    public string Sentence(CanvasItemType type, Func<Guid, string?>? nameOf = null)
    {
        var core = new HookElementCore(Do);
        string own = Do.Message is { } message && HookElementCore.TakesMessage(Do.Action) ? $" “{message}”" : string.Empty;
        return $"When {EventWords(type, nameOf)}{new EventElementCore(When).DetailWords}{AgentWords(nameOf)}, {ActionWords(type, nameOf)}{own}{(core.CheckWords.Length == 0 ? string.Empty : ", " + core.CheckWords)}";
    }

    public string EventWords(CanvasItemType type, Func<Guid, string?>? nameOf = null)
    {
        string name = NameOf(AboutCard, nameOf);
        return (When.Kind, About) switch
        {
            (EventKind.CardChanged, HookPlace.Own) => "this card is changed",
            (EventKind.CardChanged, HookPlace.WholeCard) => "this list is changed",
            (EventKind.CardChanged, HookPlace.Picked) => $"{name} is changed",
            (EventKind.CardChanged, _) => "another card is changed",
            (EventKind.CardDeleted, HookPlace.Picked) => $"{name} is deleted",
            (EventKind.CardDeleted, _) => "another card is deleted",
            (EventKind.TaskTicked, HookPlace.Own) => Row is not null ? "this task is ticked" : type is CanvasItemType.TaskList or CanvasItemType.Phases ? "a task here is ticked" : "this card is ticked",
            (EventKind.TaskTicked, HookPlace.WholeCard) => "a task of this list is ticked",
            (EventKind.TaskTicked, HookPlace.Picked) => $"{name} or a task of it is ticked",
            (EventKind.TaskTicked, _) => "a task on another card is ticked",
            (EventKind.ListDone, HookPlace.Own) => "its last task is done",
            (EventKind.ListDone, HookPlace.WholeCard) => "the last task of this list is done",
            (EventKind.ListDone, HookPlace.Picked) => $"the last task of {name} is done",
            (EventKind.ListDone, _) => "the last task of another list is done",
            (EventKind.PhaseStarted, HookPlace.Own) => "a phase here is started",
            (EventKind.PhaseStarted, HookPlace.Picked) => $"a phase of {name} is started",
            (EventKind.PhaseStarted, _) => "a phase on another card is started",
            (EventKind.PhaseFinished, HookPlace.Own) => "a phase here is finished",
            (EventKind.PhaseFinished, HookPlace.Picked) => $"a phase of {name} is finished",
            (EventKind.PhaseFinished, _) => "a phase on another card is finished",
            (EventKind.TimerEnds, HookPlace.Own) => "it ends",
            (EventKind.TimerEnds, HookPlace.Picked) => $"{name} ends",
            (EventKind.ReminderDue, HookPlace.Own) => type == CanvasItemType.Reminder ? "it is due" : "something in it is due",
            (EventKind.ReminderDue, HookPlace.Picked) => $"{name} is due",
            _ => EventElementCore.Words(When.Kind, new EventElementCore(When).Repository?.Words)
        };
    }

    public string ActionWords(CanvasItemType type, Func<Guid, string?>? nameOf = null)
    {
        HookAction action = Do.Action;
        if (!HookElementCore.NeedsTarget(action))
        {
            return HookElementCore.Words(action);
        }

        bool isLinked = ActionIsOnLinked || ActOn == HookPlace.Linked;
        if (action == HookAction.TickWorked && ActOn == HookPlace.Own && !isLinked)
        {
            return Row is not null ? "tick this task" : "tick the tasks it worked on";
        }

        string where = isLinked ? "the linked card" : TargetWords(type, nameOf);
        return action == HookAction.Move ? $"bring {where} here" : $"{HookElementCore.Words(action)} {where}";
    }

    /// <summary>"this card", "this task", "“Release”".</summary>
    public string TargetWords(CanvasItemType type, Func<Guid, string?>? nameOf = null) => ActOn switch
    {
        HookPlace.Linked => "the linked card",
        HookPlace.Picked => NameOf(ActOnCard, nameOf),
        HookPlace.WholeCard => Do.Action is HookAction.Tick or HookAction.Untick ? "the card of this list" : "this list",
        _ => Row is not null && Do.Action is HookAction.Tick or HookAction.Untick or HookAction.TickWorked ? "this task" : type == CanvasItemType.TaskList && Do.Action is not (HookAction.Colour or HookAction.Tick or HookAction.Untick) ? "this list" : "this card"
    };

    private string AgentWords(Func<Guid, string?>? nameOf) => When.Kind != EventKind.AgentFinished ? string.Empty : About switch
    {
        HookPlace.WholeCard => " with this list",
        HookPlace.Picked => $" with {NameOf(AboutCard, nameOf)}",
        HookPlace.Pad => " on this pad",
        _ => string.Empty
    };

    private static string NameOf(Guid? card, Func<Guid, string?>? nameOf) =>
        card is { } id && nameOf?.Invoke(id) is { Length: > 0 } name ? $"“{OutsideText.Clean(name, 60)}”" : "the chosen card";

    private CardHook Tidied()
    {
        string? row = string.IsNullOrWhiteSpace(Row) ? null : Row.Trim();
        EventElementData when = new EventElementCore(When).Data;
        HookElementData @do = new HookElementCore(Do).Data;
        HookPlace about = !CardHookOffers.IsAboutCards(when.Kind) || !Enum.IsDefined(About) ? HookPlace.Own
            : when.Kind == EventKind.CardAdded || About == HookPlace.Linked || (when.Kind == EventKind.CardDeleted && About != HookPlace.Picked) ? HookPlace.Pad
            : About == HookPlace.WholeCard && row is null ? HookPlace.Own
            : About;
        HookPlace actOn = !HookElementCore.NeedsTarget(@do.Action) || !Enum.IsDefined(ActOn) || ActOn == HookPlace.Pad || (ActOn == HookPlace.WholeCard && row is null) ? HookPlace.Own
            : ActOn;
        return this with
        {
            When = when,
            Do = @do,
            Row = row,
            About = about,
            AboutCard = about == HookPlace.Picked ? AboutCard : null,
            ActOn = actOn,
            ActOnCard = actOn == HookPlace.Picked ? ActOnCard : null
        };
    }

    private static CardMetadata With(CardMetadata metadata, IReadOnlyList<CardHook> all) =>
        metadata.WithText(MetadataName, all.Count == 0 ? null : $"[{string.Join(',', all.Take(MaxOnCard).Select(h => h.Stored.Length > 0 ? h.Stored : h.Ready().Stored))}]");
}
