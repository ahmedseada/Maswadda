using System.Windows;
using Maswadda.App.Actions;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Elements.Conversion;
using Maswadda.Application.Ports;
using Maswadda.Application.Proposals;
using Maswadda.Application.Services;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;

namespace Maswadda.App.Proposals;

/// <summary>
/// "Break into steps…" (O11). The steps of a checklist row become rows under it. A task that is a whole card has no place
/// for rows, so its steps become a linked Task List card beside it.
/// </summary>
public sealed class TaskStepsProposal(ITaskStepsPort port, ICanvasItemRepository cards, BoardViewModel board, IDateTimeProvider clock)
{
    public const string ActionId = "ai.steps";
    private const string Gone = "That task was deleted or changed, so nothing was added. Close this and try again.";

    /// <summary>False for a task in a phase: it has no rows under it.</summary>
    public static bool IsFor(TaskEntry task) => task is not { Kind: TaskEntryKind.ChecklistRow, ItemType: CanvasItemType.Phases };

    public ProposalRequest For(TaskEntry task)
    {
        ArgumentNullException.ThrowIfNull(task);
        bool isRow = task.Kind == TaskEntryKind.ChecklistRow;
        return new ProposalRequest
        {
            Title = "Break into steps",
            About = task.Text,
            Hint = isRow ? "Tick and edit the steps. They are added under the task." : "Tick and edit the steps. They are added as a task list linked to the card.",
            AcceptLabel = "Add steps",
            ProposeAsync = async (_, ct) =>
            {
                string? context = isRow ? task.CardTitle : (await cards.GetByIdAsync(task.ItemId, ct))?.TextContent;
                AiResult<IReadOnlyList<string>> steps = await port.ProposeStepsAsync(task.Text, context, ct);
                return steps.To(found => (IReadOnlyList<ProposalItem>)[.. found.Select(s => new ProposalItem([new ProposalField("Step", s)]))]);
            },
            AcceptAsync = items => AddAsync(task, [.. items.Select(i => i.Text.ReplaceLineEndings(" "))])
        };
    }

    private async Task<string?> AddAsync(TaskEntry task, IReadOnlyList<string> steps)
    {
        await board.CommitAllEditsAsync();
        if (await cards.GetByIdAsync(task.ItemId) is not { } card)
        {
            return Gone;
        }

        CardGraphEdit? edit = task.Kind == TaskEntryKind.ChecklistRow ? UnderTheRow(card, task, steps) : BesideTheCard(card, steps);
        if (edit is null || await board.CommitGraphEditAsync(edit, syncView: true) is null)
        {
            return Gone;
        }

        board.NotifyTaskStatsChanged();
        return null;
    }

    private CardGraphEdit? UnderTheRow(CanvasItem card, TaskEntry task, IReadOnlyList<string> steps)
    {
        IReadOnlyList<TaskListRow> rows = TaskListText.Parse(card.TextContent);
        if (task.RowIndex >= rows.Count || !string.Equals(rows[task.RowIndex].Text, task.Text.Trim(), StringComparison.Ordinal))
        {
            return null;
        }

        CanvasItem changed = CanvasItemCopy.Clone(card);
        changed.UpdateText(TaskListText.InsertUnder(card.TextContent, task.RowIndex, steps), clock.UtcNow);
        return CardGraphEdit.Of($"Steps of “{task.Text}”", [changed]);
    }

    private CardGraphEdit BesideTheCard(CanvasItem card, IReadOnlyList<string> steps)
    {
        CanvasItem list = NewCards.Create(board, card, CanvasItemType.TaskList, $"Steps: {card.Title}", string.Join('\n', steps.Select(s => $"[ ] {s}")), clock.UtcNow);
        return new CardGraphEdit($"Steps of “{card.Title}”", [list], [], [CanvasConnection.Create(card.BoardId, card.Id, list.Id, clock.UtcNow)], []);
    }
}

/// <summary>"Break into steps…" on a row of a task list.</summary>
public sealed class TaskStepsActions(Action<TaskEntry> open) : IListRowActionProvider
{
    public IEnumerable<ActionDescriptor> GetRowActions(StructuredListElementViewModel list, ListRowViewModel row)
    {
        ArgumentNullException.ThrowIfNull(list);
        ArgumentNullException.ThrowIfNull(row);
        if (list is not TaskListElementViewModel || string.IsNullOrWhiteSpace(row.Text) || list.Host?.CreateActionContext().IsAiEnabled != true)
        {
            return [];
        }

        return
        [
            new ActionDescriptor(TaskStepsProposal.ActionId, "Break into steps…", new RelayCommand(() =>
                open(new TaskEntry(list.Model.BoardId, list.Id, TaskEntryKind.ChecklistRow, list.Rows.IndexOf(row), row.Text.Trim(), list.Title, CanvasItemType.TaskList, row.IsChecked))))
            {
                Group = ActionGroups.Ai,
                RequiresAi = true,
                ToolTip = "Idrak proposes the steps of this task. You tick and edit them before they are added."
            }
        ];
    }
}
