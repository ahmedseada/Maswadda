using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>The mode of the Shortcut element that opens another pad (target pad id in <c>text_content</c>).</summary>
public sealed class BoardPortalElementDefinition : ElementDefinition
{
    /// <summary>Prefix of the automatic portal title ("Pad: Ideas"); such titles follow the target pad's name.</summary>
    public const string AutoTitlePrefix = "Pad: ";

    public override CanvasItemType Type => CanvasItemType.BoardPortal;
    public override string DisplayName => "Pad Portal";
    public override IReadOnlyList<string> OtherNames => ["pad link", "nested pad", "board", "بوابة", "لوحة"];
    public override string Description => "Open another pad from this one";
    public override string BadgeText => "PAD";
    public override string IconKey => "IconPortal";
    public override ElementCategory Category => ElementCategory.Shortcuts;
    public override IReadOnlyList<CanvasItemType> Modes => ShortcutModes.All;
    public override string ModeName => "Pad";
    public override bool ShowInSlider => false;
    public override int SliderOrder => 20;
    public override ElementCapabilities Capabilities => ElementCapabilities.TextFormatting | ElementCapabilities.Direction;
    public override string? ResourceDictionaryPath => "Elements/Structure/BoardPortalElement.xaml";

    protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) =>
        new BoardPortalElementViewModel(this, model, services);
}

/// <summary>
/// Pad Portal: shows the target pad's live name (renames follow, deleted pads are flagged), opens it on double-click
/// or with its button, and can be pointed at another pad through the list picker ("Change Target Pad…").
/// </summary>
public sealed class BoardPortalElementViewModel : CanvasItemViewModel
{
    public BoardPortalElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
        ChangeTargetCommand = new AsyncRelayCommand(ChangeTargetAsync, onError: ex => Notifications.ReportCrash("Change Portal Target", ex));
    }

    /// <summary>Picks another pad for this portal (the list picker).</summary>
    public ICommand ChangeTargetCommand { get; }

    /// <summary>The linked pad id, when the stored text is one.</summary>
    public Guid? TargetBoardId => Guid.TryParse(TextContent, out Guid id) ? id : null;

    /// <summary>The target pad's current name, or null when it is unknown (deleted, or no board attached).</summary>
    public string? TargetTitle => Host?.CreateActionContext().Board.ResolveBoardTitle(TargetBoardId);

    /// <summary>True when the board knows its pads and the target is not among them (deleted).</summary>
    public bool IsTargetMissing => !NeedsTarget && Host?.CreateActionContext().Board.BoardTitleResolver is not null && TargetTitle is null;

    protected override bool NeedsTarget => string.IsNullOrWhiteSpace(TextContent);

    protected override bool TakesDrop => false;

    public override string ChooseLabel => "Choose pad…";

    protected override Task ChooseAsync() => ChangeTargetAsync();

    internal override CanvasItem InMode(CanvasItemType mode, DateTimeOffset now)
    {
        CanvasItem card = base.InMode(mode, now);
        return ShortcutModes.PointAt(card, card.TextContent, HasAutomaticTitle, Host as BoardViewModel);
    }

    private bool HasAutomaticTitle => Title == Definition.NewTitle || Title.StartsWith(BoardPortalElementDefinition.AutoTitlePrefix, StringComparison.Ordinal);

    public bool CanOpenTarget => !IsTargetMissing;

    /// <summary>What the body shows: the live pad name, or what went wrong.</summary>
    public string TargetLabel => TargetTitle ?? (IsTargetMissing ? "The linked pad was deleted" : Title);

    /// <summary>The body hosts the open button; there is nothing richer to preview.</summary>
    public override bool CanPreviewInApp => false;

    public override string ToPlainText() => TargetTitle is { } target ? $"{Title} → {target}" : Title;

    public override string ToMarkdown() => MarkdownBlocks.Heading(Title) + (TargetTitle is { } target ? $"→ {target}" : string.Empty);

    public override string SearchText => string.Join('\n', new[] { Title, TargetTitle }.Where(s => !string.IsNullOrWhiteSpace(s)));

    public override ActionDescriptor? GetPrimaryAction(ElementActionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return AsksForTarget
            ? new ActionDescriptor("card.choose", ChooseLabel, ChooseCommand)
            : new ActionDescriptor("portal.open", "Open Scratchpad", context.Board.OpenPortalCommand, this);
    }

    /// <summary>
    /// Re-reads the target's name; an automatic title ("Pad: old name") follows the pad's new name and is saved, a
    /// title the user typed is kept.
    /// </summary>
    public async Task SyncTargetTitleAsync()
    {
        NotifyPad();
        if (TargetTitle is not { } target || !Title.StartsWith(BoardPortalElementDefinition.AutoTitlePrefix, StringComparison.Ordinal))
        {
            return;
        }

        string expected = BoardPortalElementDefinition.AutoTitlePrefix + target;
        if (!string.Equals(Title, expected, StringComparison.Ordinal))
        {
            Title = expected;
            if (Host is not null)
            {
                await Host.SaveElementTitleAsync(this);
            }
        }
    }

    /// <summary>The card is only a door to its pad.</summary>
    public override bool CanClear => false;

    protected override void ContributeActions(ActionList actions, ElementActionContext context)
    {
        base.ContributeActions(actions, context);
        AddChooseAction(actions);
        if (NeedsTarget)
        {
            return;
        }

        const ActionPlacement Everywhere = ActionPlacement.Popover | ActionPlacement.ContextMenu | ActionPlacement.CommandPalette;
        actions.Add(new ActionDescriptor("portal.open", "Open Scratchpad →", context.Board.OpenPortalCommand, this)
        {
            Group = ActionGroups.Open,
            Order = 5,
            Placement = Everywhere,
            IconKey = "IconPortal",
            IsEnabled = !IsTargetMissing,
            ToolTip = IsTargetMissing ? "The linked pad was deleted; use Change Target Pad…" : $"Open \"{TargetLabel}\""
        });
        actions.Add("card.edit", "Change Target Pad…", ChangeTargetCommand, ActionGroups.Open, 10, Everywhere, iconKey: "IconEdit",
            toolTip: "Point this portal at another pad (pick from the list)");
    }

    protected override void OnTextContentChanged()
    {
        base.OnTextContentChanged();
        NotifyPad();
    }

    protected override void OnModelRefreshed() => NotifyPad();

    private void NotifyPad()
    {
        OnPropertyChanged(nameof(TargetBoardId));
        OnPropertyChanged(nameof(TargetTitle));
        OnPropertyChanged(nameof(IsTargetMissing));
        OnPropertyChanged(nameof(CanOpenTarget));
        OnPropertyChanged(nameof(TargetLabel));
        NotifyTarget();
    }

    private async Task ChangeTargetAsync()
    {
        if (Host?.CreateActionContext().Board is not { CreationServices: { } services })
        {
            return;
        }

        if (!IsSelected)
        {
            Host.SelectElement(this);
        }

        ElementBoardChoice? target = await services.PickBoardAsync("Change Portal Target");
        if (target is null || target.BoardId == TargetBoardId)
        {
            return;
        }

        bool isAutomatic = HasAutomaticTitle || IsTargetMissing;
        string title = isAutomatic ? BoardPortalElementDefinition.AutoTitlePrefix + target.Title : Title;
        await Host.CreateActionContext().Board.RunAsOneStepAsync($"Open “{target.Title}” from here", async () =>
        {
            TextContent = target.BoardId.ToString("D");
            await Host.CommitElementEditAsync(this);
            if (title != Title)
            {
                Title = title;
                await Host.SaveElementTitleAsync(this);
            }
        });

        NotifyPad();
    }
}
