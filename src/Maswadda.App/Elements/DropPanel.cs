using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Maswadda.App.Elements;

/// <summary>A part of a card that takes one dropped file or folder. Without a command the drop goes to the pad, which makes a card of it.</summary>
public sealed class DropPanel : Border
{
    public static readonly DependencyProperty DropCommandProperty = DependencyProperty.Register(nameof(DropCommand), typeof(ICommand), typeof(DropPanel));

    public DropPanel()
    {
        AllowDrop = true;
    }

    /// <summary>Gets the dropped path; null while nothing is taken.</summary>
    public ICommand? DropCommand
    {
        get => (ICommand?)GetValue(DropCommandProperty);
        set => SetValue(DropCommandProperty, value);
    }

    protected override void OnPreviewDragEnter(DragEventArgs e) => Accept(e);

    protected override void OnPreviewDragOver(DragEventArgs e) => Accept(e);

    protected override void OnPreviewDrop(DragEventArgs e)
    {
        if (DropCommand is not null && e.Data.GetData(DataFormats.FileDrop) is string[] { Length: 1 } dropped)
        {
            e.Handled = true;
            DropCommand.Execute(dropped[0]);
        }
    }

    private void Accept(DragEventArgs e)
    {
        if (DropCommand is not null && e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = (e.AllowedEffects & DragDropEffects.Copy) != 0 ? DragDropEffects.Copy : DragDropEffects.Link;
            e.Handled = true;
        }
    }
}
