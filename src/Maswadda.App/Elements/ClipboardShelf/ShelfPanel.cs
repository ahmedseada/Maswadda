using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Maswadda.App.Services;

namespace Maswadda.App.Elements;

/// <summary>
/// The part of a Clipboard Shelf that takes dropped texts, links and picture files. What the shelf does not keep goes to the pad,
/// which makes a card of it; the drag of a row goes to the rows.
/// </summary>
public sealed class ShelfPanel : Border
{
    private const string LinkFormat = "UniformResourceLocatorW";

    public static readonly DependencyProperty DropCommandProperty = DependencyProperty.Register(nameof(DropCommand), typeof(ICommand), typeof(ShelfPanel));

    public ShelfPanel()
    {
        AllowDrop = true;
    }

    /// <summary>Gets a <see cref="ShelfDrop"/>.</summary>
    public ICommand? DropCommand
    {
        get => (ICommand?)GetValue(DropCommandProperty);
        set => SetValue(DropCommandProperty, value);
    }

    protected override void OnPreviewDragEnter(DragEventArgs e) => Accept(e);

    protected override void OnPreviewDragOver(DragEventArgs e) => Accept(e);

    protected override void OnPreviewDrop(DragEventArgs e)
    {
        if (Read(e.Data) is { } drop)
        {
            e.Handled = true;
            e.Effects = DragDropEffects.Copy;
            DropCommand?.Execute(drop);
        }
    }

    /// <summary>What the shelf would keep of <paramref name="data"/>; null when that is nothing.</summary>
    public static ShelfDrop? Read(IDataObject data)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (!Takes(data))
        {
            return null;
        }

        if (SensitiveData.IsMarked(data))
        {
            return new ShelfDrop([], IsSensitive: true); // its content is not even read
        }

        if (data.GetData(DataFormats.FileDrop) is string[] files)
        {
            return new ShelfDrop(files);
        }

        string? link = data.GetData(LinkFormat) is Stream stream ? new StreamReader(stream, Encoding.Unicode).ReadToEnd().Split('\0')[0] : null;
        return new ShelfDrop([], string.IsNullOrWhiteSpace(link) ? data.GetData(DataFormats.UnicodeText) as string : link);
    }

    private static bool Takes(IDataObject data) => data.GetDataPresent(DataFormats.FileDrop)
        ? data.GetData(DataFormats.FileDrop) is string[] files && files.Any(ClipboardShelfElementViewModel.IsPicture)
        : data.GetDataPresent(LinkFormat) || data.GetDataPresent(DataFormats.UnicodeText);

    private void Accept(DragEventArgs e)
    {
        if (DropCommand is not null && Takes(e.Data))
        {
            e.Effects = (e.AllowedEffects & DragDropEffects.Copy) != 0 ? DragDropEffects.Copy : DragDropEffects.Link;
            e.Handled = true;
        }
    }
}
