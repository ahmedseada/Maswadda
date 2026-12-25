using System.Collections.Immutable;
using System.Globalization;

namespace Maswadda.Application.PadAgent;

/// <summary>A card as the agent sees it. The text of a list has one item per line: "- item", "[ ] open" or "[x] done".</summary>
/// <param name="Type">One of <see cref="AgentText.Editable"/>, or the name of a card the agent can read but not write.</param>
/// <param name="Findable">False when the search knows more of the card than an AI feature may read.</param>
public sealed record AgentCard(
    Guid Id, int Number, string Type, string Title, string Text, double X, double Y, double Width, double Height, string Color = AgentCard.NoColor, bool Findable = true)
{
    public const string NoColor = "none";

    /// <summary>The id a model sees. Not a running number, or a guess of the next one would hit a real card; two digits while they are enough, as an 8B mixed up three.</summary>
    public string Key => "k" + (Number <= 90 ? (Number * 37 % 90) + 10 : Number <= 990 ? ((Number - 90) * 371 % 900) + 100 : Number + 9).ToString(CultureInfo.InvariantCulture);

    public string[] Lines => Text.Split('\n');

    public string Shown => $"<card id=\"{Key}\" type=\"{Type}\" title=\"{Title}\">\n{Text}\n</card>";
}

/// <summary>The cards and lines of one pad that the agent may know; a change gives a new pad. Secret cards are never in it.</summary>
/// <param name="Next">The number of the next new card.</param>
public sealed record AgentPad(ImmutableList<AgentCard> Cards, ImmutableHashSet<(Guid From, Guid To)> Links, int Next)
{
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
    Delete
}

/// <summary>One change the user is asked about: the pad as it is and as it will be.</summary>
/// <param name="Named">The cards of a move, an arrangement or a colour, as they will be, in the order they were asked for.</param>
public sealed record AgentChange(AgentAction Action, AgentPad Before, AgentPad After, IReadOnlyList<AgentCard> Named)
{
    public IReadOnlyList<(AgentCard Before, AgentCard After)> Changed { get; } =
        [.. After.Cards.Select(a => (Before: Before.Find(a.Id), After: a)).Where(p => p.Before is not null && p.Before != p.After).Select(p => (p.Before!, p.After))];

    public IReadOnlyList<AgentCard> Added { get; } = [.. After.Cards.Where(a => Before.Find(a.Id) is null)];

    public IReadOnlyList<AgentCard> Removed { get; } = [.. Before.Cards.Where(b => After.Find(b.Id) is null)];

    public IReadOnlyList<(AgentCard From, AgentCard To)> Linked { get; } =
        [.. After.Links.Except(Before.Links).Select(l => (After.Find(l.From)!, After.Find(l.To)!))];

    /// <summary>The cards that must still be as they were shown when the user says yes.</summary>
    public IReadOnlyList<AgentCard> Touched => [.. Changed.Select(c => c.Before), .. Removed, .. Linked.SelectMany(l => new[] { l.From, l.To })];

    /// <summary>What it does, in a few words: the title of the question, the list of changes and the undo step.</summary>
    public string Summary => Action switch
    {
        AgentAction.Edit when Changed is [var (old, now)] =>
            old.Title == now.Title ? $"Change {Name(now)}" : old.Text == now.Text ? $"Rename {Name(old)} to {Name(now)}" : $"Rename {Name(old)} to {Name(now)} and change its text",
        AgentAction.Add when Added is [var card] => $"Add the {AgentText.NameOf(card.Type)} {Name(card)}",
        AgentAction.SetTask when Changed is [var (_, now)] => $"Change a task in {Name(now)}",
        AgentAction.Connect when Linked is [var (from, to)] => $"Connect {Name(from)} with {Name(to)}",
        AgentAction.Move => $"Move {Names} {Direction}",
        AgentAction.Arrange => $"Arrange {Names}",
        AgentAction.Color => $"Colour {Names} {(Changed.Count > 0 && Changed[0].After.Color != AgentCard.NoColor ? Changed[0].After.Color : "in no colour")}",
        AgentAction.Delete when Removed is [var card] => $"Delete {Name(card)}",
        _ => Action.ToString()
    };

    private string Names => string.Join(", ", Named.Select(Name));

    private string Direction => Changed is [var (old, now), ..]
        ? now.X > old.X ? "to the right" : now.X < old.X ? "to the left" : now.Y < old.Y ? "up" : "down"
        : string.Empty;

    private static string Name(AgentCard card) => $"“{card.Title}”";
}
