using Maswadda.App.ViewModels;
using Maswadda.Application.Automation;
using Maswadda.Application.Elements;
using Maswadda.Application.Services;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>Checklist stored as "[x] text" / "[ ] text" lines.</summary>
public sealed class TaskListElementDefinition : ElementDefinition
{
    public override CanvasItemType Type => CanvasItemType.TaskList;
    public override string DisplayName => "Task List";
    public override string ModeName => "Tasks";
    public override IReadOnlyList<string> OtherNames => ["tasks", "todo", "to do", "to-do", "checklist", "checkbox", "مهمة", "مهام"];
    public override string Description => "Interactive checklist with a done counter";
    public override string BadgeText => "TASKS";
    public override string IconKey => "IconTasks";
    public override ElementCategory Category => ElementCategory.Lists;
    public override int SliderOrder => 10;
    public override IReadOnlyList<CanvasItemType> Modes => StructuredListElementViewModel.Modes;
    public override string NewTitle => "List";
    // Direction: Arabic lists read right-to-left (markers, checkboxes and indents on the right) and the choice is saved (D06/D09).
    public override ElementCapabilities Capabilities => ElementCapabilities.TextFormatting | ElementCapabilities.Direction;
    public override string? ResourceDictionaryPath => "Elements/Lists/ListElement.xaml";

    protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) =>
        new TaskListElementViewModel(this, model, services);
}

public sealed class TaskListElementViewModel : StructuredListElementViewModel
{
    public TaskListElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
    }

    public string TaskListSummary
    {
        get
        {
            int total = FilledRows;
            int done = Rows.Count(r => r.IsChecked && !r.IsBlank);
            return total == 0 ? "0 tasks" : $"{done}/{total} done";
        }
    }

    public override bool HasChecks => true;

    protected override string RowMarkerStyle => "Check";

    /// <summary>Ctrl+Enter in a row ticks or unticks it.</summary>
    public bool ToggleChecked(ListRowViewModel row)
    {
        if (!Rows.Contains(row))
        {
            return false;
        }

        row.IsChecked = !row.IsChecked;
        OnRowsChanged();
        return true;
    }

    /// <summary>The open tasks an agent gets now: those of <paramref name="task"/> and the ones under it, or all.</summary>
    /// <param name="wasGiven">Says of a task, as it stands in a prompt, whether it is still in the prompt.</param>
    public AgentWork WorkFor(ListRowViewModel? task = null, Func<string, bool>? wasGiven = null)
    {
        HashSet<int> under = task is null ? [.. Enumerable.Range(0, Rows.Count)] : [.. RowsUnder(task)];
        List<TaskListRow> rows = [.. Rows.Select((r, i) => new TaskListRow(i, r.Text, r.IsChecked))];
        return AgentWork.On(Id, rows, r => under.Contains(r.RowIndex) && wasGiven?.Invoke(Filled(ToPlainLine(Rows[r.RowIndex]))) != false);
    }

    protected override ParsedListRow? ParseLine(string content, int depth, int lineCount)
    {
        string trimmed = content.TrimStart();
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return null;
        }

        if ((trimmed.StartsWith("- ", StringComparison.Ordinal) || trimmed.StartsWith("* ", StringComparison.Ordinal)) &&
            trimmed[2..].TrimStart().StartsWith('['))
        {
            trimmed = trimmed[2..].TrimStart();
        }

        bool done = trimmed.StartsWith("[x]", StringComparison.OrdinalIgnoreCase);
        string label = done || trimmed.StartsWith("[ ]", StringComparison.Ordinal)
            ? trimmed[3..].TrimStart()
            : StripLeadingBulletMarker(trimmed);
        return new ParsedListRow(label, depth, done);
    }

    protected override string ToMarkdownLine(ListRowViewModel row) => MarkdownBlocks.TaskItem(row.Text, row.IsChecked);

    protected override string ToPlainLine(ListRowViewModel row) => FormatLine(row);

    protected override void OnRowsChanged() => OnPropertyChanged(nameof(TaskListSummary));
}
