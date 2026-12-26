using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Markdig;
using Markdig.Extensions.TaskLists;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using Maswadda.App.Emoji;
using Maswadda.Application.Elements;
using Maswadda.Application.Services;
using MdBlock = Markdig.Syntax.Block;
using MdInline = Markdig.Syntax.Inlines.Inline;
using MdTable = Markdig.Extensions.Tables.Table;
using MdTableCell = Markdig.Extensions.Tables.TableCell;
using MdTableRow = Markdig.Extensions.Tables.TableRow;
using WpfBlock = System.Windows.Documents.Block;
using WpfInline = System.Windows.Documents.Inline;
using WpfTable = System.Windows.Documents.Table;

namespace Maswadda.App.Elements;

/// <summary>
/// Read-only formatted Markdown (headings, emphasis, code, lists, task lists, quotes, tables, links), themed from the
/// surrounding text colour and the card's font. Used by Markdown cards, on the pad and in the popup. Links open in the
/// default browser (http, https and mailto only), or in the app for links to a card (<see cref="CardLink"/>). Usage: <c>&lt;elements:MarkdownView Markdown="{Binding TextContent}"/&gt;</c>.
/// </summary>
public sealed class MarkdownView : FlowDocumentScrollViewer
{
    public static readonly DependencyProperty MarkdownProperty = DependencyProperty.Register(
        nameof(Markdown), typeof(string), typeof(MarkdownView), new PropertyMetadata(null, (d, _) => ((MarkdownView)d).Render()));

    public static readonly DependencyProperty PicturesProperty = DependencyProperty.Register(
        nameof(Pictures), typeof(Func<string, CancellationToken, Task<string?>>), typeof(MarkdownView), new PropertyMetadata(null, (d, _) => ((MarkdownView)d).Render()));

    public static readonly DependencyProperty DirectionProperty = DependencyProperty.Register(
        nameof(Direction), typeof(FlowDirection?), typeof(MarkdownView), new PropertyMetadata(null, (d, _) => ((MarkdownView)d).Render()));

    /// <summary>Run by a double-click. On the pad the card has its own, so it is only set in the popup.</summary>
    public static readonly DependencyProperty DoubleClickCommandProperty = DependencyProperty.Register(
        nameof(DoubleClickCommand), typeof(ICommand), typeof(MarkdownView));

    /// <summary>A shorter text is there at once. A longer one is read away from the UI thread, and more of it is made as it is
    /// scrolled to. A view that does not scroll itself is a part of a list (<see cref="ReaderList"/>) and has its whole height at once.</summary>
    private const int LongText = 12_000;
    private const int PartsInATurn = 4; // laying them out takes longer than making them

    private IEnumerator<Func<WpfBlock?>>? _rest;
    private int _round;
    private bool _isAdding;

    public MarkdownView()
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        IsToolBarVisible = false;
        MinZoom = MaxZoom = 100; // Ctrl+wheel must not make the text of one card bigger
        Focusable = false;
        DataObject.AddCopyingHandler(this, (_, e) => EmojiCopy.Fill(e.DataObject, Selection));
        AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, _) => AddSoon()));
    }

    public string? Markdown
    {
        get => (string?)GetValue(MarkdownProperty);
        set => SetValue(MarkdownProperty, value);
    }

    /// <summary>Gives the file of a picture's address, or null. Without it, a picture is shown as its name.</summary>
    public Func<string, CancellationToken, Task<string?>>? Pictures
    {
        get => (Func<string, CancellationToken, Task<string?>>?)GetValue(PicturesProperty);
        set => SetValue(PicturesProperty, value);
    }

    /// <summary>The direction of a longer text that this is a part of; null takes it from the words here.</summary>
    public FlowDirection? Direction
    {
        get => (FlowDirection?)GetValue(DirectionProperty);
        set => SetValue(DirectionProperty, value);
    }

    public ICommand? DoubleClickCommand
    {
        get => (ICommand?)GetValue(DoubleClickCommandProperty);
        set => SetValue(DoubleClickCommandProperty, value);
    }

    protected override void OnMouseDoubleClick(MouseButtonEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        if (e.ChangedButton == MouseButton.Left)
        {
            DoubleClickCommand?.Execute(true);
        }
    }

    private void Render()
    {
        _round++;
        _rest = null;
        string markdown = Markdown ?? string.Empty;
        if (markdown.Length > LongText && VerticalScrollBarVisibility != ScrollBarVisibility.Disabled)
        {
            _ = RenderLongAsync(markdown, _round);
            return;
        }

        FlowDocument document = MarkdownFlowDocumentBuilder.Build(markdown, Pictures);
        Show(document, new TextRange(document.ContentStart, document.ContentEnd).Text);
    }

    private async Task RenderLongAsync(string markdown, int round)
    {
        Func<string, CancellationToken, Task<string?>>? pictures = Pictures;
        List<Func<WpfBlock?>> parts = await Task.Run(() => MarkdownFlowDocumentBuilder.ReadParts(markdown, pictures).ToList());
        if (round != _round)
        {
            return;
        }

        _rest = parts.GetEnumerator();
        FlowDocument document = MarkdownFlowDocumentBuilder.NewDocument();
        AddSome(document);
        Show(document, markdown[..LongText]);
        AddSoon();
    }

    private void AddSoon()
    {
        if (_rest is not null && !_isAdding)
        {
            _isAdding = true;
            Dispatcher.BeginInvoke(AddMore, DispatcherPriority.Background); // behind input and painting
        }
    }

    /// <summary>Goes on until there is enough below the part that shows; scrolling asks again.</summary>
    private void AddMore()
    {
        _isAdding = false;
        if (_rest is not null && Document is { } document && Template?.FindName("PART_ContentHost", this) is ScrollViewer { ViewportHeight: > 0 } scroll &&
            scroll.ExtentHeight - scroll.VerticalOffset < scroll.ViewportHeight * 4)
        {
            AddSome(document);
            AddSoon();
        }
    }

    private void AddSome(FlowDocument document)
    {
        for (int part = 0; part < PartsInATurn && _rest is not null; part++)
        {
            if (!_rest.MoveNext())
            {
                _rest = null;
            }
            else if (_rest.Current() is { } block)
            {
                document.Blocks.Add(block);
            }
        }
    }

    private void Show(FlowDocument document, string text)
    {
        document.SetBinding(FlowDocument.FontFamilyProperty, new System.Windows.Data.Binding(nameof(FontFamily)) { Source = this });
        document.SetBinding(FlowDocument.FontSizeProperty, new System.Windows.Data.Binding(nameof(FontSize)) { Source = this });
        document.FlowDirection = Direction ?? (ScriptDriftGuard.IsPrimarilyArabic(text)
            ? FlowDirection.RightToLeft
            : FlowDirection.LeftToRight);
        document.SetBinding(FlowDocument.ForegroundProperty, new System.Windows.Data.Binding(nameof(Foreground)) { Source = this });
        Document = document;
    }
}

/// <summary>Where a clicked link to a card goes: the app opens the pad and the card.</summary>
public static class CardLinks
{
    public static Action<Guid, Guid>? Open { get; set; }
}

/// <summary>Builds a WPF FlowDocument from Markdown through Markdig's syntax tree (no HTML in between).</summary>
public static class MarkdownFlowDocumentBuilder
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UsePipeTables()
        .UseTaskLists()
        .UseEmphasisExtras()
        .UseAutoLinks()
        .Build();

    private static readonly Brush CodeBackground = Freeze(new SolidColorBrush(Color.FromArgb(0x22, 0x80, 0x80, 0x80)));
    private static readonly Brush RuleBrush = Freeze(new SolidColorBrush(Color.FromArgb(0x55, 0x80, 0x80, 0x80)));
    internal const string CodeFont = "Consolas, Cascadia Mono";

    private static readonly FontFamily Mono = new(CodeFont);

    // Both boxes in one font, or one of them comes from the emoji font.
    private static readonly FontFamily Symbols = new("Segoe UI Symbol");

    public static FlowDocument Build(string markdown, Func<string, CancellationToken, Task<string?>>? pictures = null)
    {
        FlowDocument document = NewDocument();
        foreach ((_, Func<WpfBlock?> make) in Read(markdown, pictures))
        {
            if (make() is { } converted)
            {
                document.Blocks.Add(converted);
            }
        }

        return document;
    }

    internal static FlowDocument NewDocument() => new() { PagePadding = new Thickness(2), TextAlignment = TextAlignment.Left };

    /// <summary>As <see cref="Read"/>, for a long text: a long list, table, piece of code or paragraph comes in several parts, so that none takes long to draw.</summary>
    internal static IEnumerable<Func<WpfBlock?>> ReadParts(string text, Func<string, CancellationToken, Task<string?>>? pictures = null)
    {
        const int Lines = 60;
        const int Characters = 4_000;
        foreach (MdBlock block in Parse(text, pictures))
        {
            switch (block)
            {
                case ListBlock { Count: > Lines } or MdTable { Count: > Lines }:
                {
                    var whole = (ContainerBlock)block;
                    for (int from = 0; from < whole.Count; from += Lines)
                    {
                        (int first, int count) = (from, Math.Min(Lines, whole.Count - from));
                        yield return () => whole is ListBlock list ? ConvertList(list, first, count) : ConvertTable((MdTable)whole, first, count);
                    }

                    break;
                }

                case CodeBlock code when code.Lines.Count > Lines || code.Span.Length > Characters:
                    foreach (string piece in Pieces(code.Lines.ToString().TrimEnd('\n', '\r'), Lines, Characters))
                    {
                        yield return () => ConvertCode(piece, isPart: true);
                    }

                    break;

                // Nobody writes a paragraph this long. It is shown as it is.
                case LeafBlock when block.Span.Length > Characters:
                    foreach (string piece in Pieces(text.Substring(block.Span.Start, block.Span.Length), Lines, Characters))
                    {
                        yield return () => new Paragraph(EmojiText.ToInline(piece)) { Margin = new Thickness(0) };
                    }

                    break;

                default:
                    yield return () => Convert(block);
                    break;
            }
        }
    }

    private static IEnumerable<string> Pieces(string text, int lines, int characters)
    {
        int start = 0;
        while (start < text.Length)
        {
            int end = start;
            for (int line = 0; line < lines && end < text.Length && end - start < characters; line++)
            {
                int next = text.IndexOf('\n', end);
                end = Math.Min(next < 0 ? text.Length : next + 1, start + characters);
            }

            if (end < text.Length && char.IsHighSurrogate(text[end - 1]))
            {
                end--;
            }

            yield return text[start..end].TrimEnd('\n', '\r');
            start = end;
        }
    }

    /// <summary>The outer blocks with their source text, for a view that makes only the ones that changed.</summary>
    internal static IEnumerable<(string Source, Func<WpfBlock?> Make)> Read(string? markdown, Func<string, CancellationToken, Task<string?>>? pictures = null)
    {
        string text = markdown ?? string.Empty;
        foreach (MdBlock block in Parse(text, pictures))
        {
            int end = Math.Min(block.Span.End + 1, text.Length);
            yield return (text[Math.Min(block.Span.Start, end)..end], () => Convert(block));
        }
    }

    private static MarkdownDocument Parse(string text, Func<string, CancellationToken, Task<string?>>? pictures)
    {
        MarkdownDocument parsed = Markdig.Markdown.Parse(text, Pipeline);
        foreach (LinkInline image in parsed.Descendants<LinkInline>().Where(l => l.IsImage && pictures is not null))
        {
            image.SetData(typeof(MarkdownPicture), pictures!);
        }

        return parsed;
    }

    private static WpfBlock? Convert(MdBlock block)
    {
        switch (block)
        {
            case HeadingBlock heading:
            {
                var paragraph = new Paragraph
                {
                    FontWeight = FontWeights.Bold,
                    FontSize = heading.Level switch { 1 => 22, 2 => 18, 3 => 15.5, _ => 13.5 },
                    Margin = new Thickness(0, heading.Level <= 2 ? 10 : 6, 0, 4)
                };
                AddInlines(paragraph.Inlines, heading.Inline);
                return paragraph;
            }

            case ParagraphBlock text:
            {
                var paragraph = new Paragraph { Margin = new Thickness(0, 0, 0, 7) };
                AddInlines(paragraph.Inlines, text.Inline);
                return paragraph;
            }

            case CodeBlock code:
                return ConvertCode(code.Lines.ToString().TrimEnd('\n', '\r'));

            case QuoteBlock quote:
            {
                var section = new Section
                {
                    BorderBrush = RuleBrush,
                    BorderThickness = new Thickness(3, 0, 0, 0),
                    Padding = new Thickness(10, 0, 0, 0),
                    Margin = new Thickness(0, 2, 0, 8),
                    FontStyle = FontStyles.Italic
                };
                foreach (MdBlock child in quote)
                {
                    if (Convert(child) is { } converted)
                    {
                        section.Blocks.Add(converted);
                    }
                }

                return section;
            }

            case ListBlock list:
                return ConvertList(list, 0, list.Count);

            case ThematicBreakBlock:
                return new BlockUIContainer(new Border { Height = 1, Background = RuleBrush, Margin = new Thickness(0, 6, 0, 6) });

            case MdTable table:
                return ConvertTable(table, 0, table.Count);

            case HtmlBlock html:
                return new Paragraph(new Run(html.Lines.ToString())) { FontFamily = Mono, FontSize = 11.5, Foreground = Brushes.Gray };

            case LeafBlock leaf when leaf.Inline is not null:
            {
                var paragraph = new Paragraph();
                AddInlines(paragraph.Inlines, leaf.Inline);
                return paragraph;
            }

            case ContainerBlock container:
            {
                var section = new Section();
                foreach (MdBlock child in container)
                {
                    if (Convert(child) is { } converted)
                    {
                        section.Blocks.Add(converted);
                    }
                }

                return section;
            }

            default:
                return null;
        }
    }

    private static Paragraph ConvertCode(string code, bool isPart = false) => new(new Run(code))
    {
        FontFamily = Mono,
        FlowDirection = FlowDirection.LeftToRight,
        FontSize = 12,
        Background = CodeBackground,
        Padding = isPart ? new Thickness(8, 0, 8, 0) : new Thickness(8, 6, 8, 6),
        Margin = isPart ? new Thickness(0) : new Thickness(0, 2, 0, 8)
    };

    private static List ConvertList(ListBlock list, int first, int count)
    {
        var result = new List
        {
            MarkerStyle = list.IsOrdered ? TextMarkerStyle.Decimal : TextMarkerStyle.Disc,
            Margin = new Thickness(0, 0, 0, 7),
            Padding = new Thickness(18, 0, 0, 0)
        };
        if (list.IsOrdered)
        {
            result.StartIndex = Math.Max(1, int.TryParse(list.OrderedStart, out int start) ? start : 1) + first;
        }

        bool isTaskList = list.OfType<ListItemBlock>().Any(item => item.Descendants<TaskList>().Any());
        if (isTaskList)
        {
            result.MarkerStyle = TextMarkerStyle.None;
            result.Padding = new Thickness(4, 0, 0, 0);
        }

        foreach (ListItemBlock item in list.Skip(first).Take(count).OfType<ListItemBlock>())
        {
            var listItem = new ListItem();
            foreach (MdBlock child in item)
            {
                if (Convert(child) is { } converted)
                {
                    if (converted is Paragraph paragraph)
                    {
                        paragraph.Margin = new Thickness(0, 0, 0, 2);
                    }

                    listItem.Blocks.Add(converted);
                }
            }

            result.ListItems.Add(listItem);
        }

        return result;
    }

    private static WpfTable ConvertTable(MdTable table, int first, int count)
    {
        var result = new WpfTable { CellSpacing = 0, Margin = new Thickness(0, 2, 0, 8), BorderBrush = RuleBrush, BorderThickness = new Thickness(1, 1, 0, 0) };
        int columns = table.OfType<MdTableRow>().Select(r => r.Count).DefaultIfEmpty(0).Max();
        for (int i = 0; i < columns; i++)
        {
            result.Columns.Add(new TableColumn());
        }

        var group = new TableRowGroup();
        // Markdown has no table without a heading row, so a table that has none gives an empty one.
        foreach (MdTableRow row in table.Skip(first).Take(count).OfType<MdTableRow>().Where(r => !r.IsHeader || r.Descendants<LeafInline>().Any()))
        {
            var tableRow = new System.Windows.Documents.TableRow();
            foreach (MdTableCell cell in row.OfType<MdTableCell>())
            {
                var tableCell = new System.Windows.Documents.TableCell
                {
                    BorderBrush = RuleBrush,
                    BorderThickness = new Thickness(0, 0, 1, 1),
                    Padding = new Thickness(6, 3, 6, 3)
                };
                if (row.IsHeader)
                {
                    tableCell.FontWeight = FontWeights.SemiBold;
                    tableCell.Background = CodeBackground;
                }

                foreach (MdBlock child in cell)
                {
                    if (Convert(child) is { } converted)
                    {
                        if (converted is Paragraph paragraph)
                        {
                            paragraph.Margin = new Thickness(0);
                        }

                        tableCell.Blocks.Add(converted);
                    }
                }

                tableRow.Cells.Add(tableCell);
            }

            group.Rows.Add(tableRow);
        }

        result.RowGroups.Add(group);
        return result;
    }

    private static void AddInlines(InlineCollection target, ContainerInline? container)
    {
        if (container is null)
        {
            return;
        }

        foreach (MdInline inline in container)
        {
            if (ConvertInline(inline) is { } converted)
            {
                target.Add(converted);
            }
        }
    }

    private static WpfInline? ConvertInline(MdInline inline)
    {
        switch (inline)
        {
            case LiteralInline literal:
                return EmojiText.ToInline(literal.Content.ToString());

            case EmphasisInline emphasis:
            {
                var span = new Span();
                if (emphasis.DelimiterChar is '~')
                {
                    span.TextDecorations = TextDecorations.Strikethrough;
                }
                else if (emphasis.DelimiterCount >= 2)
                {
                    span.FontWeight = FontWeights.Bold;
                }
                else
                {
                    span.FontStyle = FontStyles.Italic;
                }

                AddInlines(span.Inlines, emphasis);
                return span;
            }

            case CodeInline code:
                return new Run(code.Content) { FontFamily = Mono, Background = CodeBackground };

            case LinkInline { IsImage: true, Url: { } address } image when image.GetData(typeof(MarkdownPicture)) is Func<string, CancellationToken, Task<string?>> pictures:
                return new InlineUIContainer(new MarkdownPicture(address, PlainText(image), pictures));

            case LinkInline { IsImage: true } image:
                return new Run($"[image: {PlainText(image)}]") { FontStyle = FontStyles.Italic };

            case LinkInline link:
            {
                var hyperlink = new Hyperlink { ToolTip = link.Url };
                AddInlines(hyperlink.Inlines, link);
                if (hyperlink.Inlines.Count == 0)
                {
                    hyperlink.Inlines.Add(new Run(link.Url));
                }

                AttachOpen(hyperlink, link.Url);
                return hyperlink;
            }

            case AutolinkInline auto:
            {
                var hyperlink = new Hyperlink(new Run(auto.Url)) { ToolTip = auto.Url };
                AttachOpen(hyperlink, auto.IsEmail ? "mailto:" + auto.Url : auto.Url);
                return hyperlink;
            }

            case TaskList task:
                return new Run(task.Checked ? "☑ " : "☐ ") { FontFamily = Symbols };

            case LineBreakInline lineBreak:
                return lineBreak.IsHard ? new LineBreak() : new Run(" ");

            case HtmlEntityInline entity:
                return EmojiText.ToInline(entity.Transcoded.ToString());

            case HtmlInline html:
                return new Run(html.Tag) { Foreground = Brushes.Gray };

            case ContainerInline container:
            {
                var span = new Span();
                AddInlines(span.Inlines, container);
                return span;
            }

            default:
                return null;
        }
    }

    private static string PlainText(ContainerInline container) =>
        string.Concat(container.Descendants<LiteralInline>().Select(l => l.Content.ToString()));

    private static void AttachOpen(Hyperlink hyperlink, string? url)
    {
        hyperlink.SetResourceReference(TextElement.ForegroundProperty, "AccentBrush"); // the default blue is hard to read on a dark card
        if (CardLink.TryParse(url, out Guid boardId, out Guid cardId))
        {
            hyperlink.ToolTip = "Open this card";
            hyperlink.Click += (_, e) =>
            {
                e.Handled = true;
                CardLinks.Open?.Invoke(boardId, cardId);
            };
            return;
        }

        if (string.IsNullOrWhiteSpace(url) ||
            !(url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
              url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
              url.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        hyperlink.Click += (_, e) =>
        {
            e.Handled = true;
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                // No default browser: nothing to open.
            }
        };
    }

    private static T Freeze<T>(T freezable)
        where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }
}
