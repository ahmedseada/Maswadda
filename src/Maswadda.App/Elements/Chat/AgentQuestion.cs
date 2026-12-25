using System.Windows;
using Maswadda.Application.Ai.Commands;
using Maswadda.Application.Elements;
using Maswadda.Application.PadAgent;
using Maswadda.Application.Services;

namespace Maswadda.App.Elements;

/// <summary>A line of the before/after view: "−" goes, "+" comes, the others stay.</summary>
public sealed record AgentLine(string Text, DiffChangeKind Kind)
{
    public string Mark => Kind switch { DiffChangeKind.Deleted => "−", DiffChangeKind.Inserted => "+", _ => string.Empty };

    public FlowDirection Direction => ScriptDriftGuard.IsPrimarilyArabic(Text) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
}

/// <summary>A card's colour before and after; null is no colour.</summary>
public sealed record AgentColor(string Title, string? Before, string? After);

/// <summary>A change of the agent as the user sees it before saying yes: exactly what will be stored.</summary>
/// <param name="Warning">What the card loses, when it loses something.</param>
/// <param name="Note">What the lines do not show.</param>
public sealed record AgentQuestion(string Title, bool IsDelete, IReadOnlyList<AgentLine> Lines, IReadOnlyList<AgentColor> Colors, string? Warning, string? Note)
{
    public bool HasLines => Lines.Count > 0;

    public string AcceptLabel => IsDelete ? "Delete" : "Accept";

    /// <param name="storedText">The text of a card as it is stored now.</param>
    public static AgentQuestion For(AgentChange change, Func<Guid, string?> storedText)
    {
        ArgumentNullException.ThrowIfNull(change);
        ArgumentNullException.ThrowIfNull(storedText);
        var lines = new List<AgentLine>();
        string? warning = null, note = null;
        switch (change.Action)
        {
            case AgentAction.Edit or AgentAction.SetTask when change.Changed is [var (before, after)]:
                if (before.Title != after.Title)
                {
                    lines.AddRange([new(before.Title, DiffChangeKind.Deleted), new(after.Title, DiffChangeKind.Inserted)]);
                }

                if (before.Text != after.Text)
                {
                    TextDiffResult compared = TextDiffEngine.Compare(LinesOf(storedText(before.Id)), AgentText.ToStored(after.Type, after.Text));
                    lines.AddRange(compared.Inline.Select(l => new AgentLine(l.Text, l.Kind)));
                    int gone = compared.Inline.Count(l => l.Kind == DiffChangeKind.Deleted), come = compared.Inline.Count(l => l.Kind == DiffChangeKind.Inserted);
                    warning = gone <= come ? null
                        : $"Takes out {gone} {(gone == 1 ? "line" : "lines")}" + (come == 0 ? "." : $", puts in {come}.");
                }

                break;
            case AgentAction.Add when change.Added is [var added]:
                lines.AddRange(All(added.Text.Length == 0 ? string.Empty : AgentText.ToStored(added.Type, added.Text), DiffChangeKind.Inserted));
                note = "The new card is put beside this chat.";
                break;
            case AgentAction.Delete when change.Removed is [var removed]:
                lines.AddRange(All(removed.Text, DiffChangeKind.Deleted));
                int joined = change.Before.Links.Count - change.After.Links.Count;
                warning = "The whole card goes." + (joined == 0 ? string.Empty : joined == 1 ? " 1 line to another card goes with it." : $" {joined} lines to other cards go with it.");
                break;
            case AgentAction.Arrange:
                bool row = change.Named.Select(c => c.Y).Distinct().Count() == 1;
                bool column = change.Named.Select(c => c.X).Distinct().Count() == 1;
                note = row ? "Side by side, in this order." : column ? "One below the other, in this order." : "In rows and columns, in this order.";
                break;
            case AgentAction.Move:
                note = "Each card moves one step.";
                break;
        }

        AgentColor[] colors = change.Action != AgentAction.Color ? []
            : [.. change.Changed.Select(c => new AgentColor(c.After.Title, HexOf(c.Before.Color), HexOf(c.After.Color)))];
        return new AgentQuestion(change.Summary, change.Action == AgentAction.Delete, lines, colors, warning, note);
    }

    private static string? HexOf(string color) => BoardCommandColors.ResolveHex(color, "background");

    // Spaces at the end of a line are not kept, and are no difference to look at.
    private static string LinesOf(string? text) => string.Join('\n', (text ?? string.Empty).ReplaceLineEndings("\n").Split('\n').Select(l => l.TrimEnd()));

    private static IEnumerable<AgentLine> All(string text, DiffChangeKind kind) => text.Length == 0 ? [] : text.Split('\n').Select(l => new AgentLine(l, kind));
}
