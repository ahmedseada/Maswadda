using System.Windows;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Application.PadAgent;
using Maswadda.Application.Services;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>Panel: a titled box that holds other cards. Drag cards in or out; it moves, copies and folds with them.</summary>
public sealed class PanelElementDefinition : ElementDefinition
{
    public override CanvasItemType Type => CanvasItemType.Panel;
    public override string DisplayName => "Panel";
    public override IReadOnlyList<string> OtherNames => ["group", "box", "container", "section", "frame", "لوح", "مجموعة", "إطار"];
    public override string Description => "Holds other cards: drag them in or out; it moves and folds with them";
    public override string BadgeText => "PANEL";
    public override string BadgeColor => "#475569";
    public override string IconKey => "IconElementPanel";
    public override ElementCategory Category => ElementCategory.Structure;
    public override int SliderOrder => 5;
    public override Size DefaultSize => new(520, 340);
    public override ElementCapabilities Capabilities => ElementCapabilities.Direction;
    public override string? ResourceDictionaryPath => "Elements/Panel/PanelElement.xaml";

    public override IPersistedElementCore? LoadCore(string? storedContent) => PanelElementCore.Load(storedContent);

    protected override string? CreateInitialContent() => new PanelElementCore().Save();

    protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) => new PanelElementViewModel(this, model, services);
}

/// <summary>
/// The Panel card. The cards in it are normal cards of the pad, drawn above it; the board tells it which ones they are. Folding only
/// hides them, so what runs in them goes on.
/// </summary>
public sealed class PanelElementViewModel : CoreElementViewModel<PanelElementCore>
{
    private readonly List<CanvasItemViewModel> _cards = [];

    public PanelElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
        ArrangeCommand = new AsyncRelayCommand<object>(
            arrange => arrange is PanelArrange next && Host is BoardViewModel board ? board.ArrangePanelAsync(this, next) : Task.CompletedTask,
            onError: ex => Notifications.ReportCrash("Arrange Panel", ex));
        DeleteWithCardsCommand = new AsyncRelayCommand(
            () => Host is BoardViewModel board ? board.DeletePanelWithCardsAsync(this) : Task.CompletedTask, onError: ex => Notifications.ReportCrash("Delete Panel", ex));
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(IsCollapsed) || (IsCollapsed && e.PropertyName is nameof(X) or nameof(Y) or nameof(Width)))
            {
                _cards.ForEach(c => c.NotifyPanelShown());
            }

            if (e.PropertyName is nameof(Title) && !HasChosenDirection)
            {
                SetDirection(DetectInitialDirection(Title, null), persist: false);
            }
        };
    }

    public ICommand ArrangeCommand { get; }

    public ICommand DeleteWithCardsCommand { get; }

    public PanelArrange Arrange => ElementCore.Arrange;

    /// <summary>The cards in it, as they are read.</summary>
    public IReadOnlyList<CanvasItemViewModel> Cards => [.. _cards.OrderBy(c => c.Y).ThenBy(c => c.X)];

    /// <summary>On another person's pad, cards that are not shown to guests are not counted.</summary>
    private int Count => _cards.Count(c => !c.IsFixed);

    public bool IsEmpty => Count == 0;

    /// <summary>"6 cards", after the title while it is folded.</summary>
    public string CountText => Count is var count && count == 1 ? "1 card" : $"{count} cards";

    public override bool CanPreviewInApp => false;

    // The saved text says only how it arranges.
    protected override FlowDirection DetectInitialDirection(string? title, string? content) => base.DetectInitialDirection(title, null);

    /// <summary>It has nothing of its own but its title. A Clear could only mean the cards in it, and those are never taken by it.</summary>
    public override bool CanClear => false;

    internal void Add(CanvasItemViewModel card)
    {
        _cards.Add(card);
        NotifyCards();
    }

    internal void Remove(CanvasItemViewModel card)
    {
        _cards.Remove(card);
        NotifyCards();
    }

    internal void NotifyCards() => Notify(nameof(IsEmpty), nameof(CountText));

    /// <summary>The titles of its cards. Those that AI features and guests do not see are not named.</summary>
    public override string ToPlainText() =>
        string.Join('\n', Cards.Where(c => !c.IsFixed && AgentText.IsReadable(c.ItemType)).Select(c => c.Title).Where(t => t.Length > 0));

    public override string ToMarkdown() =>
        MarkdownBlocks.Heading(Title) + string.Join('\n', ToPlainText().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(t => "- " + t));

    /// <summary>A search for a card finds the card, not its panel too.</summary>
    public override string SearchText => Title;

    /// <summary>A double click on a folded panel opens it.</summary>
    public override ActionDescriptor? GetPrimaryAction(ElementActionContext context) =>
        IsCollapsed ? new ActionDescriptor("card.fold", "Fold / Unfold", context.Board.TogglePrimaryFoldCommand) : null;

    protected override void OnCoreReloaded() => OnPropertyChanged(nameof(Arrange));

    protected override void ContributeActions(ActionList actions, ElementActionContext context)
    {
        base.ContributeActions(actions, context);
        actions.Add(new ActionDescriptor("panel.arrange", "Arrange Cards")
        {
            Group = ActionGroups.Element, Order = 0, Placement = ActionPlacement.ContextMenu, ToolTip = "Where the cards in this panel go",
            Children =
            [
                Choice("free", "Free", PanelArrange.Free, "Every card stays where you put it"),
                Choice("columns", "Columns", PanelArrange.Columns, "Cards below each other, in columns next to each other"),
                Choice("grid", "Grid", PanelArrange.Grid, "Rows of cells of one width")
            ]
        });
        actions.Add(new ActionDescriptor("card.delete", "Delete Panel", context.Board.DeleteSelectedCommand)
        {
            Group = ActionGroups.Danger, Order = 0, Placement = ActionPlacement.Popover | ActionPlacement.MenuAndPalette, IsDestructive = true, Shortcut = "Del", IconKey = "IconTrash",
            ToolTip = "Delete the panel; its cards stay on the pad (Ctrl+Z brings it back)"
        });
        actions.Add(new ActionDescriptor("panel.deleteWithCards", "Delete with Its Cards…", DeleteWithCardsCommand)
        {
            Group = ActionGroups.Danger, Order = 1, Placement = ActionPlacement.MenuAndPalette, IsDestructive = true, IconKey = "IconTrash", IsEnabled = _cards.Count > 0,
            ToolTip = _cards.Count > 0 ? "Delete the panel and every card in it (Ctrl+Z brings them back)" : "There is no card in this panel"
        });

        ActionDescriptor Choice(string id, string label, PanelArrange arrange, string tip) =>
            Child("panel.arrange." + id, label, ArrangeCommand, arrange, isChecked: Arrange == arrange) with { ToolTip = tip };
    }

    /// <summary>Changes how it arranges in its model; the board saves it, which moves the cards.</summary>
    internal void SetArrange(PanelArrange arrange, DateTimeOffset now)
    {
        ElementCore.SetArrange(arrange);
        WriteElementData();
        Model.UpdateText(TextContent, now);

        // The arrangement is worked out where the panel cannot be seen, so the side it starts from is stored.
        string direction = IsRtl || (_cards.Count > 0 && _cards.Count(c => c.IsRtl) > _cards.Count / 2) ? CardMetadata.RightToLeft : CardMetadata.LeftToRight;
        if (arrange != PanelArrange.Free && Metadata.Direction is null && direction == CardMetadata.RightToLeft)
        {
            Model.SetMetadata((Metadata with { Direction = direction }).ToJson(), now);
            ApplyMetadata(CardMetadata.Parse(Model.Metadata));
        }

        OnPropertyChanged(nameof(Arrange));
    }
}
