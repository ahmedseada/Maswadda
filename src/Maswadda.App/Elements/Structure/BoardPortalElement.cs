using Maswadda.App.Actions;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>Portal to another pad (target pad id in <c>text_content</c>).</summary>
public sealed class BoardPortalElementDefinition : ElementDefinition
{
    public override CanvasItemType Type => CanvasItemType.BoardPortal;
    public override string DisplayName => "Pad Portal";
    public override string Description => "Nested scratchpad portal (pad-in-pad navigation)";
    public override string BadgeText => "PAD";
    public override string IconKey => "IconPortal";
    public override ElementCategory Category => ElementCategory.Structure;
    public override int SliderOrder => 10;
    public override ElementCapabilities Capabilities => ElementCapabilities.TextFormatting | ElementCapabilities.Direction;
    public override string? ResourceDictionaryPath => "Elements/Structure/BoardPortalElement.xaml";

    protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) =>
        new BoardPortalElementViewModel(this, model, services);

    public override async Task<CanvasItemViewModel?> CreateNewAsync(ElementCreationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        ElementBoardChoice? target = await context.Services.PickBoardAsync("Link Another Scratchpad");
        if (target is null)
        {
            return null;
        }

        System.Windows.Point origin = context.TopLeftFor(DefaultSize);
        return await context.Board.CreateElementAtAsync(
            Type,
            origin.X,
            origin.Y,
            title: $"Pad: {target.Title}",
            textContent: target.BoardId.ToString("D"),
            borderColor: "#8B5CF6",
            enterEditMode: false,
            size: DefaultSize);
    }
}

public sealed class BoardPortalElementViewModel : CanvasItemViewModel
{
    public BoardPortalElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
    }

    /// <summary>The linked pad id, when the stored text is one.</summary>
    public Guid? TargetBoardId => Guid.TryParse(TextContent, out Guid id) ? id : null;

    /// <summary>The body hosts the open button; there is nothing richer to preview.</summary>
    public override bool CanPreviewInApp => false;

    public override string ToPlainText() => Title;

    public override string ToMarkdown() => MarkdownBlocks.Heading(Title);

    public override string SearchText => Title;

    public override ActionDescriptor? GetPrimaryAction(ElementActionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return new ActionDescriptor("portal.open", "Open Scratchpad", context.Board.OpenPortalCommand, this);
    }

    protected override void ContributeActions(ActionList actions, ElementActionContext context)
    {
        base.ContributeActions(actions, context);
        actions.Add("portal.open", "Open Scratchpad →", context.Board.OpenPortalCommand, ActionGroups.Open, 5,
            ActionPlacement.Popover | ActionPlacement.ContextMenu | ActionPlacement.CommandPalette, parameter: this, iconKey: "IconPortal");
    }
}
