using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Threading;
using Maswadda.App.Emoji;

namespace Maswadda.App.Elements;

/// <summary>
/// An answer with its Markdown formatting, as text that can be selected. While the answer is written only the blocks that changed
/// are made again, so what was read stays where it is.
/// </summary>
public sealed class ChatAnswerText : RichTextBox
{
    public static readonly DependencyProperty MarkdownProperty = DependencyProperty.Register(
        nameof(Markdown), typeof(string), typeof(ChatAnswerText), new PropertyMetadata(null, (d, _) => ((ChatAnswerText)d).Show()));

    public static readonly DependencyProperty IsNewestProperty = DependencyProperty.Register(
        nameof(IsNewest), typeof(bool), typeof(ChatAnswerText), new PropertyMetadata(false));

    public static readonly DependencyProperty CopyCommandProperty = DependencyProperty.Register(
        nameof(CopyCommand), typeof(ICommand), typeof(ChatAnswerText), new PropertyMetadata(null));

    private const double LineHeight = 1.55;
    private const double LargestHeading = 1.35;

    private readonly List<string> _shown = [];

    public ChatAnswerText()
    {
        IsReadOnly = true;
        IsDocumentEnabled = true; // links and the copy buttons
        IsUndoEnabled = false;
        IsTabStop = false;
        Document = new FlowDocument { PagePadding = new Thickness(0), TextAlignment = TextAlignment.Left };
        DataObject.AddCopyingHandler(this, (_, e) => EmojiCopy.Fill(e.DataObject, Selection));
    }

    public string? Markdown
    {
        get => (string?)GetValue(MarkdownProperty);
        set => SetValue(MarkdownProperty, value);
    }

    /// <summary>Shown at once. The other answers follow one by one, so a long chat opens without holding up the app.</summary>
    public bool IsNewest
    {
        get => (bool)GetValue(IsNewestProperty);
        set => SetValue(IsNewestProperty, value);
    }

    /// <summary>Copies the code of a block, its parameter.</summary>
    public ICommand? CopyCommand
    {
        get => (ICommand?)GetValue(CopyCommandProperty);
        set => SetValue(CopyCommandProperty, value);
    }

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == FontSizeProperty && _shown is { Count: > 0 })
        {
            CutTo(0);
            Render();
        }
    }

    private void Show()
    {
        if (IsNewest || _shown.Count > 0)
        {
            Render();
        }
        else
        {
            Dispatcher.BeginInvoke(Render, DispatcherPriority.Background);
        }
    }

    private void Render()
    {
        Document.LineHeight = FontSize * LineHeight;
        int at = 0;
        foreach ((string source, Func<Block?> make) in MarkdownFlowDocumentBuilder.Read(Markdown))
        {
            if (at < _shown.Count && _shown[at] == source)
            {
                at++;
                continue;
            }

            CutTo(at++);
            _shown.Add(source);
            Document.Blocks.Add(Fitted(make() ?? new Paragraph()));
        }

        CutTo(at);
    }

    private void CutTo(int count)
    {
        while (_shown.Count > count)
        {
            _shown.RemoveAt(_shown.Count - 1);
            Document.Blocks.Remove(Document.Blocks.LastBlock);
        }
    }

    private Block Fitted(Block block)
    {
        if (block is not Paragraph paragraph)
        {
            return block;
        }

        if (paragraph.FontFamily.Source == MarkdownFlowDocumentBuilder.CodeFont)
        {
            return Code(paragraph);
        }

        if (paragraph.ReadLocalValue(TextElement.FontSizeProperty) is double heading)
        {
            paragraph.FontSize = Math.Min(heading, FontSize * LargestHeading);
        }

        return block;
    }

    /// <summary>The code with its copy button; code is read from the left in every language.</summary>
    private Section Code(Paragraph code)
    {
        string text = new TextRange(code.ContentStart, code.ContentEnd).Text;
        var copy = new Button { CommandParameter = text, ToolTip = "Copy this code", Style = TryFindResource("ChatCodeCopyStyle") as Style };
        copy.SetBinding(System.Windows.Controls.Primitives.ButtonBase.CommandProperty, new Binding(nameof(CopyCommand)) { Source = this });
        AutomationProperties.SetName(copy, "Copy this code");
        var section = new Section { Background = code.Background, Padding = new Thickness(10, 4, 4, 8), Margin = new Thickness(0, 4, 0, 10), FlowDirection = FlowDirection.LeftToRight };
        code.Background = null;
        code.Padding = new Thickness(0);
        code.Margin = new Thickness(0);
        code.LineHeight = FontSize * 1.4;
        section.Blocks.Add(new BlockUIContainer(copy) { Margin = new Thickness(0), LineHeight = 1 });
        section.Blocks.Add(code);
        return section;
    }
}
