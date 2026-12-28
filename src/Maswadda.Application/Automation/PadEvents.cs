using Maswadda.Application.Calendar;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Elements;
using Maswadda.Application.Services;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.Application.Automation;

/// <summary>
/// What one step on a pad means for the Event cards of that pad. One step is one event, however many cards it changed.
/// Steps are what the user, an agent or a hook did here; undo, redo, moving, resizing and the changes of guests are not events.
/// </summary>
public static class PadEvents
{
    private const int MaxNamed = 20;

    /// <summary>Cards whose content is private: an event about one gives its title only.</summary>
    private static readonly HashSet<CanvasItemType> Private =
    [
        .. Enum.GetValues<CanvasItemType>().Where(PrivateCards.Has), CanvasItemType.Mail, CanvasItemType.Database, CanvasItemType.ApiRequest,
        CanvasItemType.Environment, CanvasItemType.Contact, CanvasItemType.McpTool, CanvasItemType.ExplainError
    ];

    /// <summary>The event of <paramref name="kind"/> in <paramref name="change"/>: its title and text, or null when it did not happen.</summary>
    /// <param name="card">Only this card counts; null for all of the pad.</param>
    /// <param name="row">Only the task with this text counts.</param>
    /// <param name="counts">Says of a card whether it counts; null for all.</param>
    public static (string Title, string Text)? Of(CanvasChangeSet change, Guid padId, EventKind kind, Guid? card = null, string? row = null, Func<CanvasItem, bool>? counts = null)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (kind is not (EventKind.CardAdded or EventKind.CardChanged or EventKind.CardDeleted or EventKind.TaskTicked or EventKind.ListDone or EventKind.PhaseStarted or EventKind.PhaseFinished))
        {
            return null;
        }

        Dictionary<Guid, CanvasItem> before = change.ItemsBefore.Where(IsMeant).ToDictionary(i => i.Id);
        Dictionary<Guid, CanvasItem> after = change.ItemsAfter.Where(IsMeant).ToDictionary(i => i.Id);
        IEnumerable<(CanvasItem Before, CanvasItem After)> both = after.Values.Where(a => before.ContainsKey(a.Id)).Select(a => (before[a.Id], a));
        return kind switch
        {
            EventKind.CardAdded => Cards([.. after.Values.Where(a => !before.ContainsKey(a.Id))], "added"),
            EventKind.CardDeleted => Cards([.. before.Values.Where(b => !after.ContainsKey(b.Id))], "deleted"),
            EventKind.CardChanged => Cards([.. both.Where(p => Differs(p.Before, p.After)).Select(p => p.After)], "changed"),
            EventKind.TaskTicked => Ticked([.. both.SelectMany(p => NewlyDone(p.Before, p.After)).Where(label => row is null || label.Trim() == row)]),
            EventKind.PhaseStarted => Phases([.. PhaseMoves().SelectMany(m => m.Started)], "started"),
            EventKind.PhaseFinished => Phases([.. PhaseMoves().SelectMany(m => m.Finished)], "finished"),
            _ => ListsDone([.. both.Where(p => IsDone(p.After) && !IsDone(p.Before)).Select(p => p.After)])
        };

        IEnumerable<PhaseMoves> PhaseMoves() => both.Where(p => p.Before.ItemType == CanvasItemType.Phases && p.After.ItemType == CanvasItemType.Phases)
            .Select(p => PhasesElementCore.Moves(p.Before.TextContent, p.After.TextContent));

        bool IsMeant(CanvasItem item) => item.BoardId == padId && Counts(item) && (card is null || item.Id == card) && counts?.Invoke(item) != false;
    }

    private static bool Counts(CanvasItem item) => item.ItemType is not (CanvasItemType.Event or CanvasItemType.Hook);

    private static bool Differs(CanvasItem a, CanvasItem b) =>
        a.TextContent != b.TextContent || a.Title != b.Title || a.IsTask != b.IsTask || a.IsTaskDone != b.IsTaskDone || a.FilePath != b.FilePath
        || a.AccentColor != b.AccentColor || a.BackgroundColor != b.BackgroundColor || a.CodeLanguage != b.CodeLanguage;

    private static (string, string)? Cards(IReadOnlyList<CanvasItem> cards, string what) => cards.Count switch
    {
        0 => null,
        1 => ($"{Name(cards[0])} {what}", TextOf(cards)),
        _ => ($"{cards.Count} cards {what}", TextOf(cards))
    };

    private static (string, string)? Ticked(IReadOnlyList<string> labels) => labels.Count switch
    {
        0 => null,
        1 => ($"“{Short(labels[0])}” ticked", labels[0]),
        _ => ($"{labels.Count} tasks ticked", string.Join('\n', labels.Take(MaxNamed)))
    };

    private static (string, string)? Phases(IReadOnlyList<string> names, string what) => names.Count switch
    {
        0 => null,
        1 => (names[0].Trim().Length == 0 ? $"A phase {what}" : $"“{Short(names[0])}” {what}", names[0]),
        _ => ($"{names.Count} phases {what}", string.Join('\n', names.Take(MaxNamed)))
    };

    private static (string, string)? ListsDone(IReadOnlyList<CanvasItem> lists) => lists.Count switch
    {
        0 => null,
        1 => ($"All of {Name(lists[0])} done", TextOf(lists)),
        _ => ($"{lists.Count} lists done", TextOf(lists))
    };

    private static IEnumerable<string> NewlyDone(CanvasItem before, CanvasItem after)
    {
        if (after is { IsTask: true, IsTaskDone: true } && !before.IsTaskDone)
        {
            yield return after.Title;
        }

        if (after.ItemType is CanvasItemType.TaskList or CanvasItemType.Phases && before.ItemType == after.ItemType && after.TextContent != before.TextContent)
        {
            // Rows have no ids: a row counts when its words were there before and more of them are done now.
            Dictionary<string, int> doneBefore = Tasks(before).Where(r => r.IsDone).GroupBy(r => r.Text).ToDictionary(g => g.Key, g => g.Count());
            foreach (var group in Tasks(after).Where(r => r.IsDone && r.Text.Trim().Length > 0).GroupBy(r => r.Text))
            {
                if (group.Count() > doneBefore.GetValueOrDefault(group.Key))
                {
                    yield return group.Key;
                }
            }
        }
    }

    private static IReadOnlyList<TaskListRow> Tasks(CanvasItem card) =>
        card.ItemType == CanvasItemType.Phases ? PhasesElementCore.TasksIn(card.TextContent) : TaskListText.Parse(card.TextContent);

    private static bool IsDone(CanvasItem item) =>
        item.ItemType == CanvasItemType.TaskList && TaskListText.Parse(item.TextContent).Where(r => r.Text.Trim().Length > 0).ToList() is { Count: > 0 } rows && rows.All(r => r.IsDone);

    private static string Name(CanvasItem card) => $"“{Short(card.Title)}”";

    private static string Short(string text)
    {
        string line = OutsideText.Clean(text, 81);
        return line.Length > 80 ? line[..79] + "…" : line;
    }

    private static string TextOf(IReadOnlyList<CanvasItem> cards)
    {
        IEnumerable<string> texts = cards.Take(MaxNamed)
            .Select(c => Private.Contains(c.ItemType) ? c.Title : DefaultCardPlainTextProvider.Instance.GetPlainText(c) ?? c.Title);
        return OutsideText.Clean(string.Join("\n\n", texts), EventOccurrence.MaxText, keepLines: true);
    }
}
