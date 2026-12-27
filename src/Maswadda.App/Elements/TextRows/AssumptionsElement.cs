using System.Windows;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.Proposals;
using Maswadda.App.ViewModels;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Elements;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>Things that are taken as true and not proven yet, each open, true or wrong.</summary>
public sealed class AssumptionsElementDefinition : ElementDefinition
{
    public override CanvasItemType Type => CanvasItemType.Assumptions;
    public override string DisplayName => "Assumptions";
    public override IReadOnlyList<string> OtherNames => ["assumption", "hypothesis", "belief", "unknowns", "risk", "افتراض", "افتراضات", "فرضية", "فرضيات"];
    public override string Description => "What you take as true and have not proven yet: each one open, true or wrong, with what happens if it is wrong";
    public override string BadgeText => "ASSUME";
    public override string BadgeColor => "#B45309";
    public override string IconKey => "IconElementAssumptions";
    public override ElementCategory Category => ElementCategory.Lists;
    public override int SliderOrder => 40;
    public override Size DefaultSize => new(320, 240);
    public override string? ResourceDictionaryPath => "Elements/TextRows/AssumptionsElement.xaml";

    public override IPersistedElementCore? LoadCore(string? storedText) => AssumptionsElementCore.Load(storedText);

    protected override string? CreateInitialContent() => new AssumptionsElementCore().Save();

    protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) => new AssumptionsElementViewModel(this, model, services);
}

public sealed class AssumptionRowViewModel(Assumption row) : TextRowViewModel(row)
{
    public AssumptionState State { get => ((Assumption)Row).State; }

    /// <summary>A sign of its own for each state, so that no state is told by its colour alone.</summary>
    public string StateGlyph => State switch { AssumptionState.True => "✓", AssumptionState.Wrong => "✕", _ => "?" };

    public string StateToolTip => $"{State}. Click for {AssumptionsElementCore.Next(State)} (Ctrl+Enter in the row)";

    internal void NotifyState()
    {
        OnPropertyChanged(nameof(State));
        OnPropertyChanged(nameof(StateGlyph));
        OnPropertyChanged(nameof(StateToolTip));
    }
}

public sealed class AssumptionsElementViewModel : TextRowsElementViewModel<AssumptionsElementCore, AssumptionsData, Assumption>
{
    public AssumptionsElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
        NextStateCommand = RowCommand<AssumptionRowViewModel>("Change Assumption", row => row is not null && SetState(row, AssumptionsElementCore.Next(row.State)));
        MakeTaskCommand = new AsyncRelayCommand<AssumptionRowViewModel>(MakeTaskAsync, onError: ex => Notifications.ReportCrash("Make a Task", ex));
    }

    /// <summary>A click on the sign: open, true, wrong, open.</summary>
    public ICommand NextStateCommand { get; }

    /// <summary>The assumption as an open task: in the task list this card is linked to, or a new one beside it.</summary>
    public ICommand MakeTaskCommand { get; }

    public string Summary
    {
        get;
        private set => SetProperty(ref field, value);
    } = string.Empty;

    public override string RowNoun => "assumption";

    public override string RowHint => "What do you take as true?";

    public override string NoteHint => "If wrong";

    public override string NoteLabel => "If wrong:";

    protected override TextRowViewModel CreateRow(Assumption row) => new AssumptionRowViewModel(row);

    protected override void OnRowsChanged()
    {
        Summary = ElementCore.Summary;
        foreach (AssumptionRowViewModel row in Rows.Cast<AssumptionRowViewModel>())
        {
            row.NotifyState();
        }
    }

    protected override RowEdit? MainKey(TextRowViewModel row)
    {
        var at = (AssumptionRowViewModel)row;
        SetState(at, AssumptionsElementCore.Next(at.State));
        return new RowEdit(null, 0, SaveRowsAsync());
    }

    protected override IEnumerable<ActionDescriptor> OwnRowActions(TextRowViewModel row)
    {
        var at = (AssumptionRowViewModel)row;
        foreach (AssumptionState state in Enum.GetValues<AssumptionState>())
        {
            yield return new ActionDescriptor($"assumption.{state}", state.ToString(), RowCommand<AssumptionRowViewModel>("Change Assumption", r => r is not null && SetState(r, state)), at)
            {
                IsChecked = at.State == state
            };
        }

        if (!at.IsBlank && Host is BoardViewModel { IsGuestPad: false })
        {
            yield return new ActionDescriptor("assumption.task", "Make a task", MakeTaskCommand, at) { ToolTip = "Adds it as an open task to the linked task list, or to a new one" };
        }
    }

    private bool SetState(AssumptionRowViewModel row, AssumptionState state)
    {
        if (row.State == state)
        {
            return false;
        }

        RowOf(row).State = state;
        row.NotifyState();
        return true;
    }

    private async Task MakeTaskAsync(AssumptionRowViewModel? row)
    {
        if (row is null || Host is not BoardViewModel board)
        {
            return;
        }

        string text = row.Text.ReplaceLineEndings(" ").Trim();
        string undo = $"Make a task of “{text}”";
        await CommitEditsAsync();
        if (board.Connections.FirstOrDefault(c => c.Source == this && c.Target is TaskListElementViewModel)?.Target is not { } list)
        {
            await NewCards.AddLinkedAsync(board, Model, undo, [new NewCard(CanvasItemType.TaskList, "Tasks", $"[ ] {text}")], DateTimeOffset.UtcNow);
            return;
        }

        CanvasItem changed = CanvasItemCopy.Clone(list.Model);
        changed.UpdateText($"{list.Model.TextContent?.TrimEnd()}\n[ ] {text}".TrimStart('\n'), DateTimeOffset.UtcNow);
        await board.CommitGraphEditAsync(CardGraphEdit.Of(undo, [changed]), syncView: true);
        board.NotifyTaskStatsChanged();
    }
}
