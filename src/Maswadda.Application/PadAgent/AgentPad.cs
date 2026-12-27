using System.Collections.Immutable;
using System.Globalization;
using Maswadda.Application.Proposals;

namespace Maswadda.Application.PadAgent;

/// <summary>A card as the agent sees it. The text of a list has one item per line: "- item", "[ ] open" or "[x] done".</summary>
/// <param name="Type">One of <see cref="AgentText.Editable"/>, or the name of a card the agent can read but not write.</param>
/// <param name="Findable">False when the search knows more of the card than an AI feature may read.</param>
public sealed record AgentCard(
    Guid Id, int Number, string Type, string Title, string Text, double X, double Y, double Width, double Height, string Color = AgentCard.NoColor, bool Findable = true)
{
    public const string NoColor = "none";

    /// <summary>Only its title shows on the pad.</summary>
    public bool Folded { get; init; }

    /// <summary>The id a model sees. Not a running number, or a guess of the next one would hit a real card; two digits while they are enough, as an 8B mixed up three.</summary>
    public string Key => "k" + (Number <= 90 ? (Number * 37 % 90) + 10 : Number <= 990 ? ((Number - 90) * 371 % 900) + 100 : Number + 9).ToString(CultureInfo.InvariantCulture);

    public string[] Lines => Text.Split('\n');

    public string Shown => $"<card id=\"{Key}\" type=\"{Type}\" title=\"{Title}\">\n{Text}\n</card>";
}

/// <summary>A pad of the user, by the name the sidebar shows.</summary>
public sealed record AgentPadName(Guid Id, string Title);

/// <summary>The cards and lines of one pad that the agent may know; a change gives a new pad. Secret cards are never in it.</summary>
/// <param name="Next">The number of the next new card.</param>
public sealed record AgentPad(ImmutableList<AgentCard> Cards, ImmutableHashSet<(Guid From, Guid To)> Links, int Next)
{
    /// <summary>All pads of the user with this one among them; empty where the agent has only the pad, as in an app window.</summary>
    public IReadOnlyList<AgentPadName> Pads { get; init; } = [];

    /// <summary>Which of <see cref="Pads"/> this is.</summary>
    public Guid Id { get; init; }

    public string Title => Pads.FirstOrDefault(p => p.Id == Id)?.Title ?? string.Empty;

    /// <summary>The look of the app now: "light", "dark" or "dracula".</summary>
    public string Theme { get; init; } = string.Empty;

    /// <summary>The user's clock when the pad was read.</summary>
    public DateTime Now { get; init; }

    public AgentCard? Find(Guid id) => Cards.Find(c => c.Id == id);

    public AgentPad With(AgentCard card) => this with { Cards = Cards.Replace(Cards.Single(c => c.Id == card.Id), card) };

    public bool Same(AgentPad other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return Cards.SequenceEqual(other.Cards) && Links.SetEquals(other.Links);
    }

    public bool Linked(Guid a, Guid b) => Links.Contains((a, b)) || Links.Contains((b, a));
}

/// <summary>What the agent may do to a pad. There is nothing else.</summary>
public enum AgentAction
{
    Edit,
    Add,
    SetTask,
    Connect,
    Move,
    Arrange,
    Color,
    Delete,

    /// <summary>A text the chat model wrote, on a new note.</summary>
    Write,
    Translate,
    Summarize,
    Explain,
    CreatePad,
    OpenPad,
    RenamePad,
    Timer,
    Reminder,
    Event,
    Fold,
    Theme,
    Export
}

/// <summary>One change the user is asked about: the pad as it is and as it will be.</summary>
/// <param name="Named">The cards of a move, an arrangement or a colour, as they will be, in the order they were asked for.</param>
public sealed record AgentChange(AgentAction Action, AgentPad Before, AgentPad After, IReadOnlyList<AgentCard> Named)
{
    /// <summary>The card a text was made from, or the calendar an event goes into.</summary>
    public AgentCard? Source { get; init; }

    /// <summary>The name of a pad, the look, the text of a reminder or the title of an event.</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>The pad to open.</summary>
    public AgentPadName? Pad { get; init; }

    /// <summary>The first time of a reminder or an event; without a clock time an event is all day.</summary>
    public ReadMoment? When { get; init; }

    /// <summary>How long a timer runs.</summary>
    public TimeSpan Length { get; init; }

    /// <summary>What the user should know before the yes.</summary>
    public string? Warning { get; init; }

    /// <summary>"Accept all" does not cover it: it deletes, writes a file, leaves or renames the pad, or changes the app: Ctrl+Z takes none of the last ones back.</summary>
    public bool AlwaysAsk => Action is AgentAction.Delete or AgentAction.CreatePad or AgentAction.OpenPad or AgentAction.RenamePad or AgentAction.Theme or AgentAction.Export;

    /// <summary>Ctrl+Z on the pad takes it back.</summary>
    public bool IsOnPad => Action is not (AgentAction.CreatePad or AgentAction.OpenPad or AgentAction.RenamePad or AgentAction.Theme or AgentAction.Export);

    /// <summary>It is already so.</summary>
    public bool IsNothing => Action switch
    {
        AgentAction.Theme => Name == Before.Theme,
        AgentAction.RenamePad => Name == Before.Title,
        AgentAction.CreatePad or AgentAction.OpenPad or AgentAction.Export or AgentAction.Event => false,
        _ => After.Same(Before)
    };

    public IReadOnlyList<(AgentCard Before, AgentCard After)> Changed { get; } =
        [.. After.Cards.Select(a => (Before: Before.Find(a.Id), After: a)).Where(p => p.Before is not null && p.Before != p.After).Select(p => (p.Before!, p.After))];

    public IReadOnlyList<AgentCard> Added { get; } = [.. After.Cards.Where(a => Before.Find(a.Id) is null)];

    public IReadOnlyList<AgentCard> Removed { get; } = [.. Before.Cards.Where(b => After.Find(b.Id) is null)];

    public IReadOnlyList<(AgentCard From, AgentCard To)> Linked { get; } =
        [.. After.Links.Except(Before.Links).Select(l => (After.Find(l.From)!, After.Find(l.To)!))];

    /// <summary>The cards that must still be as they were shown when the user says yes.</summary>
    public IReadOnlyList<AgentCard> Touched =>
        [.. Changed.Select(c => c.Before).Concat(Removed).Concat(Linked.SelectMany(l => new[] { l.From, l.To })).Concat(Source is null ? [] : [Source]).Where(c => Before.Find(c.Id) is not null).DistinctBy(c => c.Id)];

    /// <summary>What it does, in a few words: the title of the question, the list of changes and the undo step.</summary>
    public string Summary => Action switch
    {
        AgentAction.Edit when Changed is [var (old, now)] =>
            old.Title == now.Title ? $"Change {NameOf(now)}" : old.Text == now.Text ? $"Rename {NameOf(old)} to {NameOf(now)}" : $"Rename {NameOf(old)} to {NameOf(now)} and change its text",
        AgentAction.Add when Added is [var card] => $"Add the {AgentText.NameOf(card.Type)} {NameOf(card)}",
        AgentAction.SetTask when Changed is [var (_, now)] => $"Change a task in {NameOf(now)}",
        AgentAction.Connect when Linked is [var (from, to)] => $"Connect {NameOf(from)} with {NameOf(to)}",
        AgentAction.Move => $"Move {Names} {Direction}",
        AgentAction.Arrange => $"Arrange {Names}",
        AgentAction.Color => $"Colour {Names} {(Changed.Count > 0 && Changed[0].After.Color != AgentCard.NoColor ? Changed[0].After.Color : "in no colour")}",
        AgentAction.Delete when Removed is [var card] => $"Delete {NameOf(card)}",
        AgentAction.Write when Added is [var card] => $"Add the text {NameOf(card)}",
        AgentAction.Translate => $"Translate {NameOf(Source!)}",
        AgentAction.Summarize => $"Summarize {NameOf(Source!)}",
        AgentAction.Explain => $"Explain {NameOf(Source!)}",
        AgentAction.CreatePad => $"Create the pad “{Name}” and open it",
        AgentAction.OpenPad => $"Open the pad “{Pad!.Title}”",
        AgentAction.RenamePad => $"Rename this pad to “{Name}”",
        AgentAction.Timer => $"Start a timer of {AgentTimes.Span(Length)}",
        AgentAction.Reminder => $"Remind you: “{Name}”",
        AgentAction.Event => $"Add “{Name}” to the calendar",
        AgentAction.Fold => $"{(Named.Any(c => c.Folded) ? "Fold" : "Unfold")} {Names}",
        AgentAction.Theme => $"Change the look of the app to {AgentTimes.LookOf(Name)}",
        AgentAction.Export => $"Save a picture of “{Before.Title}”",
        _ => Action.ToString()
    };

    private string Names => string.Join(", ", Named.Select(NameOf));

    private string Direction => Changed is [var (old, now), ..]
        ? now.X > old.X ? "to the right" : now.X < old.X ? "to the left" : now.Y < old.Y ? "up" : "down"
        : string.Empty;

    private static string NameOf(AgentCard card) => $"“{card.Title}”";
}
