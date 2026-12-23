using System.Windows;
using System.Windows.Controls;
using Maswadda.App.ViewModels;

namespace Maswadda.App.Actions;

/// <summary>Picks how a popover slot is drawn: separator, colour swatch, "▾" dropdown, icon button or text button.</summary>
public sealed class PopoverSlotTemplateSelector : DataTemplateSelector
{
    public DataTemplate? SeparatorTemplate { get; set; }
    public DataTemplate? ButtonTemplate { get; set; }
    public DataTemplate? IconTemplate { get; set; }
    public DataTemplate? DropDownTemplate { get; set; }
    public DataTemplate? ColorTemplate { get; set; }

    public override DataTemplate? SelectTemplate(object item, DependencyObject container) => item switch
    {
        PopoverSlot { Action: null } => SeparatorTemplate,
        PopoverSlot { Action.Presentation: ActionPresentation.ColorPicker } => ColorTemplate,
        PopoverSlot { Action.HasChildren: true } => DropDownTemplate,
        PopoverSlot { Action: { Presentation: ActionPresentation.Icon, IconKey: not null } } => IconTemplate,
        PopoverSlot => ButtonTemplate,
        _ => base.SelectTemplate(item, container)
    };
}
