using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Maswadda.App.Terminal;

/// <summary>
/// Lightweight pure-WPF terminal view: draws the attached <see cref="TerminalSession"/>'s screen buffer with
/// <see cref="DrawingContext"/> (no WebView/xterm.js), sends keyboard input to the shell, and supports mouse
/// selection, copy/paste, scrollback and Ctrl+wheel zoom. Colours follow the app theme through the brush properties.
/// </summary>
public sealed class AnsiTerminalControl : FrameworkElement
{
    private const double PadX = 8;
    private const double PadY = 4;

    public static readonly DependencyProperty TerminalBackgroundProperty = DependencyProperty.Register(
        nameof(TerminalBackground), typeof(Brush), typeof(AnsiTerminalControl),
        new FrameworkPropertyMetadata(Brushes.Black, FrameworkPropertyMetadataOptions.AffectsRender, OnPaletteBrushChanged));

    public static readonly DependencyProperty TerminalForegroundProperty = DependencyProperty.Register(
        nameof(TerminalForeground), typeof(Brush), typeof(AnsiTerminalControl),
        new FrameworkPropertyMetadata(Brushes.Gainsboro, FrameworkPropertyMetadataOptions.AffectsRender, OnPaletteBrushChanged));

    public static readonly DependencyProperty CursorBrushProperty = DependencyProperty.Register(
        nameof(CursorBrush), typeof(Brush), typeof(AnsiTerminalControl),
        new FrameworkPropertyMetadata(Brushes.DodgerBlue, FrameworkPropertyMetadataOptions.AffectsRender, OnPaletteBrushChanged));

    public static readonly DependencyProperty SelectionBrushProperty = DependencyProperty.Register(
        nameof(SelectionBrush), typeof(Brush), typeof(AnsiTerminalControl),
        new FrameworkPropertyMetadata(Brushes.SteelBlue, FrameworkPropertyMetadataOptions.AffectsRender, OnPaletteBrushChanged));

    public static readonly DependencyProperty TerminalFontSizeProperty = DependencyProperty.Register(
        nameof(TerminalFontSize), typeof(double), typeof(AnsiTerminalControl),
        new FrameworkPropertyMetadata(13.0, FrameworkPropertyMetadataOptions.AffectsRender, OnFontChanged));

    private static readonly FontFamily MonoFamily = new("Cascadia Mono, Cascadia Code, Consolas, Courier New");

    private readonly Dictionary<uint, SolidColorBrush> _brushes = [];
    private readonly StringBuilder _run = new();
    private readonly Typeface _regular = new(MonoFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private readonly Typeface _bold = new(MonoFamily, FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
    private readonly Typeface _italic = new(MonoFamily, FontStyles.Italic, FontWeights.Normal, FontStretches.Normal);
    private readonly Typeface _boldItalic = new(MonoFamily, FontStyles.Italic, FontWeights.Bold, FontStretches.Normal);

    private TerminalSession? _session;
    private TerminalPalette _palette = TerminalPalette.DefaultDark;
    private double _cellWidth = 7.8;
    private double _cellHeight = 16;
    private long? _viewTopLine;
    private (long Line, int Col)? _selectionAnchor;
    private (long Line, int Col)? _selectionEnd;
    private bool _isSelecting;
    private int _renderQueued;

    public AnsiTerminalControl()
    {
        Focusable = true;
        FocusVisualStyle = null;
        Cursor = Cursors.IBeam;
        ClipToBounds = true;
        SnapsToDevicePixels = true;
        MeasureCell();
        Loaded += (_, _) =>
        {
            MeasureCell();
            SyncSizeToSession();
        };
    }

    public Brush TerminalBackground
    {
        get => (Brush)GetValue(TerminalBackgroundProperty);
        set => SetValue(TerminalBackgroundProperty, value);
    }

    public Brush TerminalForeground
    {
        get => (Brush)GetValue(TerminalForegroundProperty);
        set => SetValue(TerminalForegroundProperty, value);
    }

    public Brush CursorBrush
    {
        get => (Brush)GetValue(CursorBrushProperty);
        set => SetValue(CursorBrushProperty, value);
    }

    public Brush SelectionBrush
    {
        get => (Brush)GetValue(SelectionBrushProperty);
        set => SetValue(SelectionBrushProperty, value);
    }

    public double TerminalFontSize
    {
        get => (double)GetValue(TerminalFontSizeProperty);
        set => SetValue(TerminalFontSizeProperty, value);
    }

    public TerminalSession? Session => _session;

    /// <summary>Ctrl+Tab / Ctrl+Shift+Tab inside the terminal: +1 next tab, -1 previous tab.</summary>
    public event EventHandler<int>? TabSwitchRequested;

    public void Attach(TerminalSession? session)
    {
        if (ReferenceEquals(_session, session))
        {
            return;
        }

        if (_session is not null)
        {
            _session.OutputReceived -= OnSessionOutput;
            _session.Reset -= OnSessionReset;
        }

        _session = session;
        _viewTopLine = null;
        ClearSelection();

        if (session is not null)
        {
            session.OutputReceived += OnSessionOutput;
            session.Reset += OnSessionReset;
            SyncSizeToSession();
        }

        InvalidateVisual();
    }

    private static void OnPaletteBrushChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var control = (AnsiTerminalControl)d;
        control._palette = new TerminalPalette(
            ToArgb(control.TerminalForeground, 0xFFCCCCCC),
            ToArgb(control.TerminalBackground, 0xFF1E1E1E),
            ToArgb(control.CursorBrush, 0xFF3794FF),
            ToArgb(control.SelectionBrush, 0xFF264F78));
    }

    private static void OnFontChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var control = (AnsiTerminalControl)d;
        control.MeasureCell();
        control.SyncSizeToSession();
    }

    private static uint ToArgb(Brush? brush, uint fallback)
    {
        if (brush is SolidColorBrush solid)
        {
            Color c = solid.Color;
            return ((uint)c.A << 24) | ((uint)c.R << 16) | ((uint)c.G << 8) | c.B;
        }

        return fallback;
    }

    private void OnSessionOutput(object? sender, EventArgs e)
    {
        if (Interlocked.Exchange(ref _renderQueued, 1) == 0)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Render, () =>
            {
                Volatile.Write(ref _renderQueued, 0);
                InvalidateVisual();
            });
        }
    }

    private void OnSessionReset(object? sender, EventArgs e)
    {
        _viewTopLine = null;
        ClearSelection();
        InvalidateVisual();
    }

    private void MeasureCell()
    {
        double dip = PixelsPerDip();
        var probe = new FormattedText("MMMMMMMMMM", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            _regular, TerminalFontSize, Brushes.White, dip);
        double width = probe.WidthIncludingTrailingWhitespace / 10.0;
        _cellWidth = double.IsFinite(width) && width > 2 ? width : TerminalFontSize * 0.6;
        _cellHeight = double.IsFinite(probe.Height) && probe.Height > 4 ? Math.Ceiling(probe.Height) : Math.Ceiling(TerminalFontSize * 1.3);
    }

    private double PixelsPerDip()
    {
        try
        {
            return VisualTreeHelper.GetDpi(this).PixelsPerDip;
        }
        catch (InvalidOperationException)
        {
            return 1.0;
        }
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        SyncSizeToSession();
    }

    /// <summary>Columns and rows that fit the current size, or null before layout.</summary>
    public (int Columns, int Rows)? ComputeGridSize()
    {
        if (ActualWidth < 40 || ActualHeight < 20)
        {
            return null;
        }

        int columns = Math.Max(20, (int)((ActualWidth - PadX * 2) / _cellWidth));
        int rows = Math.Max(3, (int)((ActualHeight - PadY * 2) / _cellHeight));
        return (columns, rows);
    }

    private void SyncSizeToSession()
    {
        if (_session is null || ComputeGridSize() is not { } size)
        {
            return;
        }

        _session.Resize(size.Columns, size.Rows);
        InvalidateVisual();
    }

    private int ViewTopRow(TerminalScreenBuffer buffer)
    {
        if (_viewTopLine is null || buffer.IsAlternateScreen)
        {
            return buffer.ScrollbackCount;
        }

        long row = _viewTopLine.Value - buffer.LinesDropped;
        return (int)Math.Clamp(row, 0, buffer.ScrollbackCount);
    }

    private void ScrollBy(int lines)
    {
        if (_session is null)
        {
            return;
        }

        TerminalScreenBuffer buffer = _session.Buffer;
        lock (buffer.SyncRoot)
        {
            int top = ViewTopRow(buffer) + lines;
            if (top >= buffer.ScrollbackCount || buffer.IsAlternateScreen)
            {
                _viewTopLine = null;
            }
            else
            {
                _viewTopLine = Math.Max(0, top) + buffer.LinesDropped;
            }
        }

        InvalidateVisual();
    }

    private void FollowOutput() => _viewTopLine = null;

    protected override void OnRender(DrawingContext dc)
    {
        double width = ActualWidth;
        double height = ActualHeight;
        if (width <= 0 || height <= 0)
        {
            return;
        }

        dc.DrawRectangle(Brush(_palette.Background), null, new Rect(0, 0, width, height));
        if (_session is null)
        {
            return;
        }

        double dip = PixelsPerDip();
        TerminalScreenBuffer buffer = _session.Buffer;
        lock (buffer.SyncRoot)
        {
            int rows = buffer.Rows;
            int columns = buffer.Columns;
            int top = ViewTopRow(buffer);
            for (int visible = 0; visible < rows; visible++)
            {
                int absolute = top + visible;
                if (absolute >= buffer.TotalLines)
                {
                    break;
                }

                DrawLine(dc, buffer.GetLineUnsafe(absolute), absolute + buffer.LinesDropped, columns, PadY + visible * _cellHeight, dip);
            }

            bool following = top == buffer.ScrollbackCount;
            if (following && buffer.CursorVisible && _session.IsRunning)
            {
                double cx = PadX + buffer.CursorX * _cellWidth;
                double cy = PadY + buffer.CursorY * _cellHeight;
                if (IsKeyboardFocused)
                {
                    dc.DrawRectangle(Brush(_palette.Cursor), null, new Rect(cx, cy, 2, _cellHeight));
                }
                else
                {
                    dc.DrawRectangle(null, new Pen(Brush(_palette.Cursor), 1), new Rect(cx + 0.5, cy + 0.5, _cellWidth - 1, _cellHeight - 1));
                }
            }
        }
    }

    private void DrawLine(DrawingContext dc, TerminalCell[] line, long lineId, int columns, double y, double dip)
    {
        int col = 0;
        while (col < columns)
        {
            TerminalCell cell = col < line.Length ? line[col] : TerminalCell.Blank;
            bool selected = IsSelected(lineId, col);
            uint fg = _palette.ResolveForeground(cell);
            uint bg = selected ? _palette.Selection : _palette.ResolveBackground(cell);
            double x = PadX + col * _cellWidth;

            // Non-ASCII characters (Arabic, CJK, emoji, box drawing) are placed one per cell so font fallback
            // and bidi never shift the grid.
            if (cell.Rune is 0 or > 0x7E)
            {
                int span = col + 1 < columns && col + 1 < line.Length && line[col + 1].IsContinuation ? 2 : 1;
                if (bg != _palette.Background)
                {
                    dc.DrawRectangle(Brush(bg), null, new Rect(x, y, span * _cellWidth + 0.5, _cellHeight));
                }

                if (cell.Rune != 0 && (cell.Attributes & CellAttributes.Hidden) == 0)
                {
                    DrawText(dc, cell.Text, cell.Attributes, fg, x, y, dip);
                }

                col += span;
                continue;
            }

            int start = col;
            _run.Clear();
            CellAttributes attributes = cell.Attributes;
            while (col < columns)
            {
                TerminalCell next = col < line.Length ? line[col] : TerminalCell.Blank;
                if (next.Rune is 0 or > 0x7E || next.Attributes != attributes)
                {
                    break;
                }

                bool nextSelected = IsSelected(lineId, col);
                uint nextBg = nextSelected ? _palette.Selection : _palette.ResolveBackground(next);
                if (nextBg != bg || _palette.ResolveForeground(next) != fg)
                {
                    break;
                }

                _run.Append((char)next.Rune);
                col++;
            }

            if (bg != _palette.Background)
            {
                dc.DrawRectangle(Brush(bg), null, new Rect(x, y, (col - start) * _cellWidth + 0.5, _cellHeight));
            }

            if ((attributes & CellAttributes.Hidden) == 0 && !IsAllSpaces(_run, attributes))
            {
                DrawText(dc, _run.ToString(), attributes, fg, x, y, dip);
            }
        }
    }

    private static bool IsAllSpaces(StringBuilder run, CellAttributes attributes)
    {
        if ((attributes & (CellAttributes.Underline | CellAttributes.Strikethrough)) != 0)
        {
            return false;
        }

        for (int i = 0; i < run.Length; i++)
        {
            if (run[i] != ' ')
            {
                return false;
            }
        }

        return true;
    }

    private void DrawText(DrawingContext dc, string text, CellAttributes attributes, uint fg, double x, double y, double dip)
    {
        bool bold = (attributes & CellAttributes.Bold) != 0;
        bool italic = (attributes & CellAttributes.Italic) != 0;
        Typeface typeface = bold ? (italic ? _boldItalic : _bold) : (italic ? _italic : _regular);
        var formatted = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            typeface, TerminalFontSize, Brush(fg), dip);
        if ((attributes & CellAttributes.Underline) != 0)
        {
            formatted.SetTextDecorations(TextDecorations.Underline);
        }

        if ((attributes & CellAttributes.Strikethrough) != 0)
        {
            formatted.SetTextDecorations(TextDecorations.Strikethrough);
        }

        dc.DrawText(formatted, new Point(x, y));
    }

    private SolidColorBrush Brush(uint argb)
    {
        if (_brushes.TryGetValue(argb, out SolidColorBrush? brush))
        {
            return brush;
        }

        if (_brushes.Count > 2048)
        {
            _brushes.Clear();
        }

        brush = new SolidColorBrush(Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb));
        brush.Freeze();
        _brushes[argb] = brush;
        return brush;
    }

    private bool HasSelection =>
        _selectionAnchor is not null && _selectionEnd is not null && _selectionAnchor != _selectionEnd;

    private bool IsSelected(long lineId, int col)
    {
        if (!HasSelection)
        {
            return false;
        }

        (long Line, int Col) a = _selectionAnchor!.Value;
        (long Line, int Col) b = _selectionEnd!.Value;
        if (a.CompareTo(b) > 0)
        {
            (a, b) = (b, a);
        }

        if (lineId < a.Line || lineId > b.Line)
        {
            return false;
        }

        return (lineId != a.Line || col >= a.Col) && (lineId != b.Line || col <= b.Col);
    }

    private void ClearSelection()
    {
        _selectionAnchor = null;
        _selectionEnd = null;
        _isSelecting = false;
    }

    private string GetSelectedText()
    {
        if (!HasSelection || _session is null)
        {
            return string.Empty;
        }

        TerminalScreenBuffer buffer = _session.Buffer;
        long dropped = buffer.LinesDropped;
        (long Line, int Col) a = _selectionAnchor!.Value;
        (long Line, int Col) b = _selectionEnd!.Value;
        return buffer.GetText((int)Math.Max(0, a.Line - dropped), a.Col, (int)Math.Max(0, b.Line - dropped), b.Col);
    }

    private (long Line, int Col) HitTest(Point point)
    {
        TerminalScreenBuffer buffer = _session!.Buffer;
        lock (buffer.SyncRoot)
        {
            int visible = Math.Clamp((int)Math.Floor((point.Y - PadY) / _cellHeight), 0, buffer.Rows - 1);
            int col = Math.Clamp((int)Math.Floor((point.X - PadX) / _cellWidth), 0, buffer.Columns - 1);
            return (ViewTopRow(buffer) + visible + buffer.LinesDropped, col);
        }
    }

    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnGotKeyboardFocus(e);
        InvalidateVisual();
    }

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnLostKeyboardFocus(e);
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        if (_session is null)
        {
            return;
        }

        (long Line, int Col) hit = HitTest(e.GetPosition(this));
        if (e.ClickCount == 2)
        {
            long dropped = _session.Buffer.LinesDropped;
            (int start, int end) = _session.Buffer.GetWordBounds((int)(hit.Line - dropped), hit.Col);
            _selectionAnchor = (hit.Line, start);
            _selectionEnd = (hit.Line, end + (start == end ? 1 : 0));
        }
        else if (e.ClickCount >= 3)
        {
            _selectionAnchor = (hit.Line, 0);
            _selectionEnd = (hit.Line, _session.Buffer.Columns - 1);
        }
        else
        {
            _selectionAnchor = hit;
            _selectionEnd = hit;
            _isSelecting = true;
            CaptureMouse();
        }

        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_isSelecting || _session is null || e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }

        Point position = e.GetPosition(this);
        if (position.Y < 0)
        {
            ScrollBy(-1);
        }
        else if (position.Y > ActualHeight)
        {
            ScrollBy(1);
        }

        _selectionEnd = HitTest(position);
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_isSelecting)
        {
            _isSelecting = false;
            ReleaseMouseCapture();
            if (!HasSelection)
            {
                ClearSelection();
                InvalidateVisual();
            }
        }
    }

    /// <summary>Right click copies the selection, or pastes when nothing is selected (Windows Terminal style).</summary>
    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonUp(e);
        Focus();
        if (HasSelection)
        {
            CopySelection();
        }
        else
        {
            PasteFromClipboard();
        }

        e.Handled = true;
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            TerminalFontSize = Math.Clamp(TerminalFontSize + (e.Delta > 0 ? 1 : -1), 9, 28);
        }
        else
        {
            ScrollBy(e.Delta > 0 ? -3 : 3);
        }

        e.Handled = true;
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (_session is null || e.Handled)
        {
            return;
        }

        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        ModifierKeys modifiers = Keyboard.Modifiers;
        bool ctrl = (modifiers & ModifierKeys.Control) != 0;
        bool shift = (modifiers & ModifierKeys.Shift) != 0;

        // Panel shortcuts belong to the window.
        if (ctrl && key is Key.Oem3 or Key.J)
        {
            return;
        }

        if (ctrl && key == Key.Tab)
        {
            TabSwitchRequested?.Invoke(this, shift ? -1 : 1);
            e.Handled = true;
            return;
        }

        if ((ctrl && shift && key == Key.C) || (ctrl && !shift && key == Key.Insert) || (ctrl && key == Key.C && HasSelection))
        {
            CopySelection();
            e.Handled = true;
            return;
        }

        if ((ctrl && key == Key.V) || (shift && !ctrl && key == Key.Insert))
        {
            PasteFromClipboard();
            e.Handled = true;
            return;
        }

        if (shift && !ctrl && key is Key.PageUp or Key.PageDown)
        {
            ScrollBy((key == Key.PageUp ? -1 : 1) * Math.Max(1, _session.Buffer.Rows - 1));
            e.Handled = true;
            return;
        }

        string? sequence = TerminalKeyEncoder.Encode(key, modifiers, _session.Buffer.ApplicationCursorKeys);
        if (sequence is not null)
        {
            ClearSelection();
            FollowOutput();
            _session.Write(sequence);
            InvalidateVisual();
            e.Handled = true;
        }
    }

    protected override void OnTextInput(TextCompositionEventArgs e)
    {
        base.OnTextInput(e);
        if (_session is null || string.IsNullOrEmpty(e.Text))
        {
            return;
        }

        ModifierKeys modifiers = Keyboard.Modifiers;
        if ((modifiers & ModifierKeys.Control) != 0 && (modifiers & ModifierKeys.Alt) == 0)
        {
            return;
        }

        // Control characters were already sent by OnPreviewKeyDown.
        if (e.Text.All(char.IsControl))
        {
            e.Handled = true;
            return;
        }

        ClearSelection();
        FollowOutput();
        _session.Write(e.Text);
        e.Handled = true;
    }

    private void CopySelection()
    {
        string text = GetSelectedText();
        ClearSelection();
        InvalidateVisual();
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        for (int attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                Clipboard.SetText(text);
                return;
            }
            catch (COMException)
            {
                Thread.Sleep(20);
            }
        }
    }

    private void PasteFromClipboard()
    {
        if (_session is null)
        {
            return;
        }

        string? text = null;
        for (int attempt = 0; attempt < 5 && text is null; attempt++)
        {
            try
            {
                text = Clipboard.ContainsText() ? Clipboard.GetText() : string.Empty;
            }
            catch (COMException)
            {
                Thread.Sleep(20);
            }
        }

        if (!string.IsNullOrEmpty(text))
        {
            FollowOutput();
            _session.Paste(text);
        }
    }
}
