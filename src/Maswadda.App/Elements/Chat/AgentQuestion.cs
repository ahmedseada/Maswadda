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

    /// <summary>"Accept all" is not offered for it.</summary>
    public bool AlwaysAsk { get; init; }

    public string AcceptLabel { get; init; } = "Accept";

    /// <param name="storedText">The text of a card as it is stored now.</param>
    public static AgentQuestion For(AgentChange change, Func<Guid, string?> storedText)
    {
        ArgumentNullException.ThrowIfNull(change);
        ArgumentNullException.ThrowIfNull(storedText);
        var lines = new List<AgentLine>();
        string? warning = null, note = null;
        switch (change.Action)
        {
            case AgentAction.Edit or AgentAction.SetTask or AgentAction.Translate when change.Changed is [var (before, after)]:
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

                note = change.Action == AgentAction.Translate ? "The model of the chat wrote it. It takes the place of the text on the card." : null;

                break;
            case AgentAction.Add when change.Added is [var added]:
                lines.AddRange(All(added.Text.Length == 0 ? string.Empty : AgentText.ToStored(added.Type, added.Text), DiffChangeKind.Inserted));
                note = "The new card is put beside this chat.";
                break;
            case AgentAction.Write when change.Added is [var written]:
                lines.AddRange(All(written.Text, DiffChangeKind.Inserted));
                note = "The model of the chat wrote it: check names, days and times. The new note is put beside this chat.";
                break;
            case AgentAction.Translate or AgentAction.Summarize or AgentAction.Explain when change.Added is [var made]:
                lines.AddRange(All(made.Text, DiffChangeKind.Inserted));
                note = $"The model of the chat wrote it. “{change.Source!.Title}” stays as it is; the new note is put beside it, joined by a line.";
                break;
            case AgentAction.CreatePad or AgentAction.OpenPad:
                note = "The pad opens when the agent has answered. This pad stays open in its tab.";
                break;
            case AgentAction.RenamePad:
                lines.AddRange([new(change.Before.Title, DiffChangeKind.Deleted), new(change.Name, DiffChangeKind.Inserted)]);
                note = "Ctrl+Z does not take this back. To put the old name back, rename the pad in the sidebar.";
                break;
            case AgentAction.Timer:
                note = $"It starts when you accept, on a new card beside this chat. {(change.Length == TimeSpan.FromMinutes(1) ? "One minute" : AgentTimes.Span(change.Length))} later it tells you.";
                break;
            case AgentAction.Reminder or AgentAction.Event when change.When is { } when:
                lines.Add(new(AgentTimes.Day(change.Action == AgentAction.Reminder ? when with { HasTime = true } : when), DiffChangeKind.Inserted));
                if (AgentTimes.Repeats(when.Repeat) is { } repeats)
                {
                    lines.Add(new(repeats, DiffChangeKind.Inserted));
                }

                note = change.Action == AgentAction.Reminder
                    ? (when.HasTime ? string.Empty : "You named no hour: a reminder without one comes at 9 in the morning. ") + "The reminder is put on a new card beside this chat."
                    : (when.HasTime ? "It lasts one hour. " : string.Empty) + (change.Source is { } calendar ? $"It goes into the calendar “{calendar.Title}” of this pad." : "This pad has no calendar: a new one is put beside this chat.");
                break;
            case AgentAction.Fold:
                note = change.Named.Any(c => c.Folded) ? "Only the titles stay to be seen. Nothing is lost." : null;
                break;
            case AgentAction.Theme:
                lines.AddRange([new(Capital(AgentTimes.LookOf(change.Before.Theme)), DiffChangeKind.Deleted), new(Capital(AgentTimes.LookOf(change.Name)), DiffChangeKind.Inserted)]);
                note = "For the whole app. Ctrl+Z does not take this back: the look is chosen in the bar at the top, or with Alt+T.";
                break;
            case AgentAction.Export:
                note = "The next window asks where to save the picture. A file that is there already is replaced only if you say so in that window.";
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
        return new AgentQuestion(change.Summary, change.Action == AgentAction.Delete, lines, colors, change.Warning ?? warning, note)
        {
            AlwaysAsk = change.AlwaysAsk,
            AcceptLabel = change.Action switch { AgentAction.Delete => "Delete", AgentAction.Export => "Choose the place…", _ => "Accept" }
        };
    }

    private static string Capital(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    private static string? HexOf(string color) => BoardCommandColors.ResolveHex(color, "background");

    // Spaces at the end of a line are not kept, and are no difference to look at.
    private static string LinesOf(string? text) => string.Join('\n', (text ?? string.Empty).ReplaceLineEndings("\n").Split('\n').Select(l => l.TrimEnd()));

    private static IEnumerable<AgentLine> All(string text, DiffChangeKind kind) => text.Length == 0 ? [] : text.Split('\n').Select(l => new AgentLine(l, kind));
}
