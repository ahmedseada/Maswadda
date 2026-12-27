using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.Elements;
using Maswadda.Application.Elements;
using Maswadda.Application.Elements.Conversion;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;

namespace Maswadda.App.ViewModels;

/// <summary>
/// The switch of an element with modes (List: Bullets, Tasks, Tree). A mode is the card's stored type, so older versions, shared
/// pads and agents know every card. What a mode cannot show waits in the card's metadata and comes back with its mode.
/// </summary>
public abstract partial class CanvasItemViewModel
{
    private ICommand? _switchModeCommand;

    /// <summary>A guest's card has no switch: the owner's side takes no other kind of card for it.</summary>
    public virtual bool CanSwitchMode => Definition.Modes.Count > 1 && (Host as BoardViewModel)?.IsGuestPad != true;

    /// <summary>Parameter: the mode's type.</summary>
    public ICommand SwitchModeCommand => _switchModeCommand ??= new AsyncRelayCommand<object>(
        mode => mode is CanvasItemType type && Host is { } host ? host.SwitchElementModeAsync(this, type) : Task.CompletedTask,
        onError: ex => Notifications.ReportCrash($"Switch {Definition.DisplayName}", ex));

    /// <summary>The modes, for the switch on the card and the menu.</summary>
    public virtual IReadOnlyList<ActionDescriptor> ModeActions => [.. Definition.Modes.Select(ElementRegistry.Default.Get).Select(d =>
        new ActionDescriptor($"card.mode.{d.Type}", d.ModeName, SwitchModeCommand, d.Type) { IsChecked = d.Type == ItemType, ToolTip = d.Description })];

    /// <summary>Reads what the scheduler wrote for a mode that is not shown.</summary>
    internal void RefreshMetadata() => ApplyMetadata(CardMetadata.Parse(Model.Metadata));

    /// <summary>This card in another of its modes. The host saves it as one undo step.</summary>
    internal virtual CanvasItem InMode(CanvasItemType mode, DateTimeOffset now)
    {
        ElementDefinition next = ElementRegistry.Default.Get(mode);
        (string? text, CardMetadata metadata) = ContentInMode(mode);
        CanvasItemFields fields = CanvasItemFields.From(Model);
        CanvasRect bounds = fields.Bounds;
        return (fields with
        {
            ItemType = mode,
            Title = fields.Title == Definition.NewTitle ? next.NewTitle : fields.Title,
            TextContent = text,
            Metadata = metadata.ToJson(),
            Bounds = SizeInMode(next) is var size && size == new System.Windows.Size(bounds.Width, bounds.Height) ? bounds : CanvasRect.Create(bounds.X, bounds.Y, size.Width, size.Height),
            UpdatedAt = now
        }).ToCanvasItem();
    }

    /// <summary>
    /// The text and metadata in another mode. Here each mode has content of its own: this one's is kept in the metadata, and the
    /// other's comes from there or is a new card's.
    /// </summary>
    protected virtual (string? Text, CardMetadata Metadata) ContentInMode(CanvasItemType mode)
    {
        (string here, string there) = (ModeContent.NameOf(ItemType), ModeContent.NameOf(mode));
        if (here == there)
        {
            return (Model.TextContent, Metadata);
        }

        CardMetadata kept = Metadata.WithText(here, HasModeContent ? ModeText : null);
        return kept.GetText(there) is { } text
            ? (text, kept.WithText(there, null))
            : (ElementRegistry.Default.Get(mode).InitialContent, mode == CanvasItemType.Reminder ? ModeContent.AsNew(kept, DateTimeOffset.UtcNow) : kept);
    }

    /// <summary>What another mode keeps of this one.</summary>
    protected virtual string? ModeText => Model.TextContent;

    /// <summary>Whether something would be missing when the card came back to this mode; also a choice of what to show.</summary>
    protected virtual bool HasModeContent => !SameContent(ModeText, Definition.InitialContent);

    /// <summary>A card with the size of a new one gets the other mode's; any other only grows, where other content needs room.</summary>
    private System.Windows.Size SizeInMode(ElementDefinition next)
    {
        CanvasRect now = Model.Bounds;
        System.Windows.Size wanted = next.DefaultSize;
        return Definition.DefaultSize == new System.Windows.Size(now.Width, now.Height) ? wanted
            : ModeContent.NameOf(next.Type) == ModeContent.NameOf(ItemType) ? new System.Windows.Size(now.Width, now.Height)
            : new System.Windows.Size(Math.Max(now.Width, wanted.Width), Math.Max(now.Height, wanted.Height));
    }
}
