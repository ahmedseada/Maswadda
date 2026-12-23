using System.Globalization;

namespace Maswadda.Application.Services.Extras;

/// <summary>A task row of a source card (S-C5).</summary>
public sealed record TemplateTaskItem(string Text, bool Done);

/// <summary>
/// What a template sees of one connected card (S-C5). The element layer fills it from the element's core
/// (<c>IElementCore.ToPlainText()</c> for <see cref="Text"/>, the task/bullet rows for <see cref="Tasks"/> and
/// <see cref="Items"/>), so this builder never parses element JSON itself.
/// </summary>
/// <param name="Title">The card's title.</param>
/// <param name="Type">The element type name (Text, TaskList, Code …).</param>
/// <param name="Text">The card's plain text.</param>
/// <param name="IsTask">Whether the card itself is marked as a task.</param>
/// <param name="IsDone">Whether that task is done.</param>
/// <param name="Tasks">Task rows (TaskList cards).</param>
/// <param name="Items">List rows (BulletList and TreeView cards, tree rows indented with two spaces per level).</param>
/// <param name="Url">The link of a Link card.</param>
/// <param name="Language">The language of a Code card.</param>
public sealed record TemplateSourceCard(
    string Title,
    string Type,
    string Text,
    bool IsTask = false,
    bool IsDone = false,
    IReadOnlyList<TemplateTaskItem>? Tasks = null,
    IReadOnlyList<string>? Items = null,
    string? Url = null,
    string? Language = null);

/// <summary>
/// Builds the variables a Jinja template card renders with (S-C5) from the cards connected to it. Values are plain
/// <c>Dictionary&lt;string, object?&gt;</c>, <c>List&lt;object?&gt;</c>, strings and booleans, which the Idrak Jinja
/// engine reads as dicts, lists and values.
/// </summary>
public static class TemplateContextBuilder
{
    /// <summary>A starter template for the Template mode's empty state.</summary>
    public const string MeetingMinutesExample =
        "# {{ title }} — {{ today }}\n\n" +
        "{% for card in cards %}## {{ card.title }}\n{{ card.text }}\n\n{% endfor %}" +
        "## Open tasks\n{% for t in open_tasks %}- [ ] {{ t.text }} ({{ t.card }})\n{% else %}- none\n{% endfor %}\n" +
        "## Done\n{% for t in done_tasks %}- [x] {{ t.text }}\n{% endfor %}";

    /// <summary>The variables, one per line, for the Template mode's help tooltip.</summary>
    public static IReadOnlyList<string> VariableHelp { get; } =
    [
        "title — this template card's title",
        "board — the pad's name",
        "today, now, weekday — the date (yyyy-MM-dd), date and time, and day name",
        "cards — connected cards: title, type, text, is_task, done, tasks, items, url, language",
        "tasks — every task row of every card: text, done, card",
        "open_tasks, done_tasks — the same, split by state",
    ];

    /// <summary>Builds the variables for a template card titled <paramref name="templateTitle"/>.</summary>
    public static IReadOnlyDictionary<string, object?> Build(
        string templateTitle,
        string? boardName,
        IReadOnlyList<TemplateSourceCard> cards,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(cards);

        var cardList = new List<object?>(cards.Count);
        var allTasks = new List<object?>();
        var openTasks = new List<object?>();
        var doneTasks = new List<object?>();

        foreach (TemplateSourceCard card in cards)
        {
            var taskRows = new List<object?>();
            void AddTask(string text, bool done)
            {
                var row = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["text"] = text,
                    ["done"] = done,
                    ["card"] = card.Title,
                };
                taskRows.Add(row);
                allTasks.Add(row);
                (done ? doneTasks : openTasks).Add(row);
            }

            foreach (TemplateTaskItem task in card.Tasks ?? [])
            {
                AddTask(task.Text, task.Done);
            }

            if (card.IsTask && (card.Tasks is null || card.Tasks.Count == 0))
            {
                AddTask(card.Title, card.IsDone);
            }

            cardList.Add(new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["title"] = card.Title,
                ["type"] = card.Type,
                ["text"] = card.Text,
                ["is_task"] = card.IsTask,
                ["done"] = card.IsDone,
                ["tasks"] = taskRows,
                ["items"] = (card.Items ?? []).Cast<object?>().ToList(),
                ["url"] = card.Url ?? string.Empty,
                ["language"] = card.Language ?? string.Empty,
            });
        }

        return new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["title"] = templateTitle,
            ["board"] = boardName ?? string.Empty,
            ["today"] = now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["now"] = now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
            ["weekday"] = now.ToString("dddd", CultureInfo.InvariantCulture),
            ["cards"] = cardList,
            ["tasks"] = allTasks,
            ["open_tasks"] = openTasks,
            ["done_tasks"] = doneTasks,
        };
    }
}
