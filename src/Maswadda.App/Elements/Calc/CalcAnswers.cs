using System.Globalization;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Maswadda.Application.Elements;

namespace Maswadda.App.Elements;

/// <summary>
/// Draws each answer level with its line in a text box that scrolls itself, only for the lines that show (as
/// <see cref="CodeGutter"/> does with line numbers). A click on an answer copies it.
/// </summary>
public sealed class CalcAnswers : FrameworkElement
{
    private const double Gap = 10;
    private const string Copied = "Copied";

    public static readonly DependencyProperty EditorProperty = DependencyProperty.Register(
        nameof(Editor), typeof(TextBox), typeof(CalcAnswers), new PropertyMetadata(null, (d, e) => ((CalcAnswers)d).OnEditorChanged((TextBox?)e.OldValue, (TextBox?)e.NewValue)));

    public static readonly DependencyProperty AnswersProperty = DependencyProperty.Register(
        nameof(Answers), typeof(IReadOnlyList<CalcLine>), typeof(CalcAnswers),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender, (d, _) => ((CalcAnswers)d).FollowSoon()));

    public static readonly DependencyProperty CopiedLineProperty = DependencyProperty.Register(
        nameof(CopiedLine), typeof(int), typeof(CalcAnswers), new FrameworkPropertyMetadata(-1, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty CopyCommandProperty = DependencyProperty.Register(nameof(CopyCommand), typeof(ICommand), typeof(CalcAnswers));

    public static readonly DependencyProperty HoverBrushProperty = DependencyProperty.Register(nameof(HoverBrush), typeof(Brush), typeof(CalcAnswers));

    public static readonly DependencyProperty ForegroundProperty = TextElement.ForegroundProperty.AddOwner(
        typeof(CalcAnswers), new FrameworkPropertyMetadata(Brushes.Black, FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsRender));

    private readonly record struct Row(int Line, double Top, double Height);

    private List<Row> _rows = [];
    private int _hovered = -1;
    private bool _isPending;

    public TextBox? Editor { get => (TextBox?)GetValue(EditorProperty); set => SetValue(EditorProperty, value); }

    public IReadOnlyList<CalcLine>? Answers { get => (IReadOnlyList<CalcLine>?)GetValue(AnswersProperty); set => SetValue(AnswersProperty, value); }

    public int CopiedLine { get => (int)GetValue(CopiedLineProperty); set => SetValue(CopiedLineProperty, value); }

    public ICommand? CopyCommand { get => (ICommand?)GetValue(CopyCommandProperty); set => SetValue(CopyCommandProperty, value); }

    public Brush? HoverBrush { get => (Brush?)GetValue(HoverBrushProperty); set => SetValue(HoverBrushProperty, value); }

    public Brush Foreground { get => (Brush)GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }

    /// <summary>The lines whose answers are drawn now, with their place, for tests.</summary>
    public IReadOnlyList<(int Line, double Top, double Height)> Shown => [.. _rows.Select(r => (r.Line, r.Top, r.Height))];

    // ---------------------------------------------------------------- following the box

    private void OnEditorChanged(TextBox? old, TextBox? now)
    {
        if (old is not null)
        {
            old.TextChanged -= OnEditorMoved;
            old.SizeChanged -= OnEditorMoved;
            old.Loaded -= OnEditorMoved;
            old.IsVisibleChanged -= OnEditorShown;
            old.RemoveHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(OnEditorMoved));
        }

        if (now is not null)
        {
            now.TextChanged += OnEditorMoved;
            now.SizeChanged += OnEditorMoved;
            now.Loaded += OnEditorMoved;
            now.IsVisibleChanged += OnEditorShown;
            now.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(OnEditorMoved));
        }

        FollowSoon();
    }

    private void OnEditorMoved(object sender, RoutedEventArgs e) => FollowSoon();

    private void OnEditorShown(object sender, DependencyPropertyChangedEventArgs e) => FollowSoon();

    /// <summary>Once the box has laid its text out.</summary>
    private void FollowSoon()
    {
        if (!_isPending)
        {
            _isPending = true;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
            {
                _isPending = false;
                Follow();
            });
        }
    }

    private void Follow()
    {
        List<Row> rows = [];
        if (Editor is { ActualHeight: > 0 } box && Answers is { Count: > 0 } answers && box.IsDescendantOf((Visual)Parent))
        {
            string text = box.Text;
            double top = box.TranslatePoint(default, (UIElement)Parent).Y - TranslatePoint(default, (UIElement)Parent).Y;
            int counted = 0;
            int line = 0;

            // By place and not by row index, for the reason that CodeGutter gives.
            for (double y = 1; y < box.ViewportHeight + box.Padding.Top;)
            {
                int index = box.GetCharacterIndexFromPoint(new Point(0, y), snapToText: true);
                if (index < counted || box.GetRectFromCharacterIndex(index) is not { Height: > 0 } row || row.Bottom <= y)
                {
                    break;
                }

                line += text.AsSpan(counted, index - counted).Count('\n');
                counted = index;
                if (line < answers.Count && answers[line].Kind != CalcLineKind.Text && (rows.Count == 0 || rows[^1].Line != line) && (index == 0 || text[index - 1] == '\n'))
                {
                    rows.Add(new Row(line, top + row.Top, row.Height));
                }

                y = row.Bottom + 1;
            }
        }

        if (!rows.SequenceEqual(_rows))
        {
            _rows = rows;
            InvalidateVisual();
        }
    }

    // ---------------------------------------------------------------- drawing

    protected override Size MeasureOverride(Size availableSize)
    {
        string? widest = null;
        foreach (CalcLine answer in Answers ?? [])
        {
            widest = answer.Shown.Length > (widest?.Length ?? 0) ? answer.Shown : widest;
        }

        if (widest is null)
        {
            return default;
        }

        double width = Math.Max(TextOf(widest).WidthIncludingTrailingWhitespace, TextOf(Copied).Width) + (2 * Gap);
        return new Size(Math.Ceiling(Math.Min(width, availableSize.Width / 2)), 0);
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        drawingContext.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize)); // so that the mouse finds it
        drawingContext.PushClip(new RectangleGeometry(new Rect(RenderSize)));
        bool isRightToLeft = Editor?.FlowDirection == FlowDirection.RightToLeft;
        foreach (Row row in _rows)
        {
            if (Answers is not { } answers || row.Line >= answers.Count)
            {
                continue;
            }

            CalcLine answer = answers[row.Line];
            bool isCopied = row.Line == CopiedLine;
            FormattedText text = TextOf(isCopied ? Copied : answer.Shown);
            text.MaxTextWidth = Math.Max(1, ActualWidth - (2 * Gap) + 1);
            double x = isRightToLeft ? Gap : ActualWidth - Gap - text.Width;
            if (row.Line == _hovered && answer.IsAnswer)
            {
                drawingContext.DrawRoundedRectangle(HoverBrush, null, new Rect(x - 5, row.Top, text.Width + 10, row.Height), 4, 4);
            }

            drawingContext.PushOpacity(isCopied ? 0.7 : answer.IsAnswer ? 1 : 0.45);
            drawingContext.DrawText(text, new Point(x, row.Top + ((row.Height - text.Height) / 2)));
            drawingContext.Pop();
        }

        drawingContext.Pop();
    }

    private FormattedText TextOf(string text)
    {
        var typeface = new Typeface(Editor?.FontFamily ?? SystemFonts.MessageFontFamily, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        return new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, Editor?.FontSize ?? 13, Foreground, VisualTreeHelper.GetDpi(this).PixelsPerDip)
        {
            MaxLineCount = 1,
            Trimming = TextTrimming.CharacterEllipsis
        };
    }

    // ---------------------------------------------------------------- mouse

    private int LineAt(double y) => _rows.FindIndex(r => y >= r.Top && y < r.Top + r.Height) is >= 0 and int at ? _rows[at].Line : -1;

    private CalcLine AnswerOf(int line) => line >= 0 && Answers is { } answers && line < answers.Count ? answers[line] : CalcLine.OfText;

    private void Hover(int line)
    {
        if (line == _hovered)
        {
            return;
        }

        _hovered = line;
        CalcLine answer = AnswerOf(line);
        Cursor = answer.IsAnswer ? Cursors.Hand : null;
        ToolTip = answer.IsAnswer ? $"Copy {answer.Plain}" : answer.Kind == CalcLineKind.Hint ? answer.Shown : null;
        InvalidateVisual();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        Hover(LineAt(e.GetPosition(this).Y));
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        Hover(-1);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        e.Handled = CopyAt(e.GetPosition(this)); // elsewhere the card is dragged, as always
    }

    public bool CopyAt(Point place)
    {
        int line = LineAt(place.Y);
        if (!AnswerOf(line).IsAnswer)
        {
            return false;
        }

        CopyCommand?.Execute(line);
        return true;
    }

    // ---------------------------------------------------------------- screen readers

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    private sealed class Peer(CalcAnswers owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Text;

        protected override string GetClassNameCore() => nameof(CalcAnswers);

        protected override string GetNameCore()
        {
            var view = (CalcAnswers)Owner;
            return "Answers: " + string.Join("; ", view._rows.Select(r => view.AnswerOf(r.Line)).Where(a => a.IsAnswer).Select(a => a.Shown));
        }
    }
}
