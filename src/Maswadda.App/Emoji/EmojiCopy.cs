using System.IO;
using System.Windows;
using System.Windows.Documents;

namespace Maswadda.App.Emoji;

/// <summary>Text that is selected and copied from a formatted document keeps its emoji: WPF leaves pictures out of a copy.</summary>
internal static class EmojiCopy
{
    private static readonly string[] Rich = [DataFormats.Rtf, DataFormats.Xaml, DataFormats.XamlPackage];

    /// <summary>Puts the selection into <paramref name="data"/> again, with letters in place of the pictures.</summary>
    public static void Fill(IDataObject data, TextSelection? selection)
    {
        if (selection is null || Pictures(selection) is not { Count: > 0 } pictures)
        {
            return;
        }

        // The letters stand in the document only while it is read; nothing is drawn in between.
        TextPointer top = selection.Start.DocumentStart;
        (int from, int to) = (top.GetOffsetToPosition(selection.Start), top.GetOffsetToPosition(selection.End));
        List<(InlineUIContainer Picture, Run Letters)> swapped = [.. pictures.Select(p => (p, new Run(((EmojiPicture)p.Child).Emoji)))];
        foreach ((InlineUIContainer picture, Run letters) in swapped)
        {
            Swap(picture, letters);
        }

        try
        {
            TextPointer first = swapped[0].Letters.ElementStart, last = swapped[^1].Letters.ElementEnd;
            Read(data, new TextRange(first.CompareTo(selection.Start) < 0 ? first : selection.Start, last.CompareTo(selection.End) > 0 ? last : selection.End));
        }
        finally
        {
            foreach ((InlineUIContainer picture, Run letters) in swapped)
            {
                Swap(letters, picture);
            }

            selection.Select(top.GetPositionAtOffset(from), top.GetPositionAtOffset(to));
        }
    }

    private static List<InlineUIContainer> Pictures(TextSelection selection)
    {
        var found = new List<InlineUIContainer>();
        for (TextPointer? at = selection.Start; at is not null && at.CompareTo(selection.End) < 0; at = at.GetNextContextPosition(LogicalDirection.Forward))
        {
            if (at.GetAdjacentElement(LogicalDirection.Forward) is EmojiPicture && at.Parent is InlineUIContainer picture)
            {
                found.Add(picture);
            }
        }

        return found;
    }

    private static void Swap(Inline old, Inline next)
    {
        InlineCollection line = old.SiblingInlines;
        line.InsertBefore(old, next);
        line.Remove(old);
    }

    private static void Read(IDataObject data, TextRange range)
    {
        foreach (string format in Rich.Where(f => data.GetDataPresent(f, autoConvert: false)))
        {
            var stream = new MemoryStream();
            range.Save(stream, format);
            stream.Position = 0;
            data.SetData(format, format == DataFormats.XamlPackage ? stream : new StreamReader(stream).ReadToEnd(), autoConvert: false);
        }

        data.SetData(DataFormats.UnicodeText, range.Text);
        data.SetData(DataFormats.Text, range.Text);
    }
}
