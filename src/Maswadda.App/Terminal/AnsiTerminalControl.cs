using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Maswadda.App.Emoji;
using Maswadda.App.Services;

namespace Maswadda.App.Terminal;

/// <summary>
/// Lightweight pure-WPF terminal view: draws the attached <see cref="TerminalSession"/>'s screen buffer with
/// <see cref="DrawingContext"/> (no WebView/xterm.js), sends keyboard input to the shell, and mouse input when the program
/// asks for it (Shift keeps the mouse here). Supports mouse selection, copy/paste, links, scrollback and Ctrl+wheel zoom. Colours follow the app theme through the brush properties.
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
    private readonly DispatcherTimer _edgeTimer = new() { Interval = TimeSpan.FromMilliseconds(50) };
    private readonly DispatcherTimer _updateTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly TerminalWheel _lineWheel = new();
    private readonly TerminalWheel _reportWheel = new();
    private readonly TerminalWheel _zoomWheel = new();
    private readonly List<MouseButton> _programButtons = []; // pressed in the program and not released yet
    private (int Column, int Row)? _reportedCell;
    private (TerminalLink Link, long Dropped)? _hoveredLink;
    private bool _wasAlternateScreen;
    private int _renderQueued;
    private volatile bool _isSeen = true;

    public AnsiTerminalControl()
    {
        Focusable = true;
        FocusVisualStyle = null;
        Cursor = Cursors.IBeam;
        ClipToBounds = true;
        SnapsToDevicePixels = true;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality); // emoji
        MeasureCell();
        Loaded += (_, _) =>
        {
            MeasureCell();
            SyncSizeToSession();
        };
        _edgeTimer.Tick += (_, _) => ExtendSelection(Mouse.GetPosition(this), scroll: true);
        _updateTimer.Tick += (_, _) => Refresh(); // a program that never says its picture is ready is shown all the same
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

    /// <summary>The wheel is taken only while the terminal has the keyboard; otherwise it belongs to what lies around it.</summary>
    public bool WheelNeedsKeyboard { get; set; }

    /// <summary>False while nobody can see the terminal: output is kept, and drawn when it is seen again.</summary>
    public bool IsSeen
    {
        get => _isSeen;
        set
        {
            if (_isSeen != value)
            {
                _isSeen = value;
                if (value)
                {
                    Refresh();
                }
            }
        }
    }

    /// <summary>Ctrl+Tab / Ctrl+Shift+Tab inside the terminal: +1 next tab, -1 previous tab.</summary>
    public event EventHandler<int>? TabSwitchRequested;

    /// <summary>Raised after the view may have moved, or have more or fewer lines to move through.</summary>
    public event EventHandler? ViewChanged;

    /// <summary>Ctrl+click on a web address (argument: the address, always http or https).</summary>
    public event EventHandler<string>? LinkClicked;

    /// <summary>The first visible line, how many lines there are above the end, and the lines that fit. Nothing to scroll: End is 0.</summary>
    public (int Top, int End, int Rows) ScrollState
    {
        get
        {
            if (_session is null)
            {
                return default;
            }

            TerminalScreenBuffer buffer = _session.Buffer;
            lock (buffer.SyncRoot)
            {
                return buffer.IsAlternateScreen ? (0, 0, buffer.Rows) : (ViewTopRow(buffer), buffer.ScrollbackCount, buffer.Rows);
            }
        }
    }

    public void ScrollToLine(int top) => ScrollBy(top - ScrollState.Top);

    public void ScrollToEnd()
    {
        FollowOutput();
        Refresh();
    }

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
            ReleaseProgramButtons();
            ReportFocus(false);
        }

        _session = session;
        _viewTopLine = null;
        _wasAlternateScreen = session?.Buffer.IsAlternateScreen == true;
        ClearSelection();

        if (session is not null)
        {
            session.OutputReceived += OnSessionOutput;
            session.Reset += OnSessionReset;
            SyncSizeToSession();
            ReportFocus(IsKeyboardFocused);
        }

        Refresh();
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
        if (_isSeen && Interlocked.Exchange(ref _renderQueued, 1) == 0)
        {
            // Below the keyboard and the mouse: drawn first, a flood of output would keep them waiting for as long as it lasts.
            Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
            {
                Volatile.Write(ref _renderQueued, 0);
                if (_session?.Buffer.IsUpdating == true)
                {
                    _updateTimer.IsEnabled = true;
                    return;
                }

                Refresh();
            });
        }
    }

    /// <summary>Draws again and tells the scroll bar.</summary>
    private void Refresh()
    {
        _updateTimer.Stop();
        if (_session is { Buffer: var buffer })
        {
            if (buffer.IsAlternateScreen != _wasAlternateScreen)
            {
                _wasAlternateScreen = buffer.IsAlternateScreen;
                _viewTopLine = null;
                ClearSelection();
            }

            if (buffer.ScrollbackCount == 0)
            {
                _viewTopLine = null;
            }

            if (buffer.MouseTracking == TerminalMouseTracking.None)
            {
                ReleaseProgramButtons();
            }

            Cursor = _hoveredLink is not null ? Cursors.Hand : ProgramTakesMouse() ? Cursors.Arrow : Cursors.IBeam;
        }

        InvalidateVisual();
        ViewChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnSessionReset(object? sender, EventArgs e)
    {
        _viewTopLine = null;
        ClearSelection();
        Refresh();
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
        Refresh();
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

        Refresh();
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

            DrawHoveredLink(dc, buffer, top);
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

    private void DrawHoveredLink(DrawingContext dc, TerminalScreenBuffer buffer, int top)
    {
        if (_hoveredLink is not var (link, dropped))
        {
            return;
        }

        int moved = (int)(buffer.LinesDropped - dropped) + top;
        for (int row = Math.Max(link.StartRow - moved, 0); row <= Math.Min(link.EndRow - moved, buffer.Rows - 1); row++)
        {
            int from = row == link.StartRow - moved ? link.StartColumn : 0;
            int to = row == link.EndRow - moved ? link.EndColumn : buffer.Columns - 1;
            dc.DrawRectangle(Brush(_palette.Cursor), null, new Rect(PadX + from * _cellWidth, PadY + (row + 1) * _cellHeight - 2, (to - from + 1) * _cellWidth, 1));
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

                if (cell.Rune != 0 && (cell.Attributes & CellAttributes.Hidden) == 0 && !(span == 2 && DrawEmoji(dc, cell.Text, x, y, dip)))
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

    /// <summary>An emoji in colour, inside its two cells; false when the text must be drawn.</summary>
    private bool DrawEmoji(DrawingContext dc, string text, double x, double y, double dip)
    {
        if (!EmojiRules.IsEmoji(text) || EmojiPictures.Get(text, EmojiPictures.SizeFor(TerminalFontSize, dip), this) is not { } picture)
        {
            return false;
        }

        double width = Math.Min(2 * _cellWidth, TerminalFontSize * ColourFont.Width), height = width * ColourFont.Height / ColourFont.Width;
        dc.DrawImage(picture, new Rect(x + (((2 * _cellWidth) - width) / 2), y + ((_cellHeight - height) / 2), width, height));
        return true;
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

    /// <summary>Both ends are inside the selection, so one cell can be selected too. A click alone sets no end.</summary>
    private bool HasSelection => _selectionAnchor is not null && _selectionEnd is not null;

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
        _edgeTimer.Stop();
    }

    /// <summary>What Copy takes; empty when nothing is selected.</summary>
    public string SelectedText
    {
        get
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
    }

    /// <summary>The size of one character at the present zoom, and where the first one starts.</summary>
    public (Size Cell, Point Origin) Grid => (new Size(_cellWidth, _cellHeight), new Point(PadX, PadY));

    private (long Line, int Col) HitTest(Point point)
    {
        TerminalScreenBuffer buffer = _session!.Buffer;
        lock (buffer.SyncRoot)
        {
            (int col, int visible) = CellAt(point);
            int row = ViewTopRow(buffer) + visible;
            if (col > 0 && buffer.GetCellUnsafe(row, col).IsContinuation)
            {
                col--;
            }

            return (row + buffer.LinesDropped, col);
        }
    }

    /// <summary>The visible cell at a point, or the nearest one when it is outside.</summary>
    private (int Column, int Row) CellAt(Point point) =>
        (Math.Clamp((int)Math.Floor((point.X - PadX) / _cellWidth), 0, _session!.Buffer.Columns - 1),
         Math.Clamp((int)Math.Floor((point.Y - PadY) / _cellHeight), 0, _session.Buffer.Rows - 1));

    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnGotKeyboardFocus(e);
        ReportFocus(true);
        InvalidateVisual();
    }

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnLostKeyboardFocus(e);
        ReportFocus(false);
        InvalidateVisual();
    }

    private void ReportFocus(bool focused)
    {
        if (_session is { IsRunning: true, Buffer.FocusReporting: true })
        {
            _session.Write(focused ? "\u001b[I" : "\u001b[O");
        }
    }

    /// <summary>The program asked for the mouse, Shift does not keep it here, and the program's screen is what is visible.</summary>
    private bool ProgramTakesMouse() =>
        _session is { IsRunning: true } session && session.Buffer.MouseTracking != TerminalMouseTracking.None &&
        (Keyboard.Modifiers & ModifierKeys.Shift) == 0 && _viewTopLine is null;

    private void ReportMouse(int button, (int Column, int Row) cell, bool released = false, bool moved = false)
    {
        if (_session is { IsRunning: true, Buffer.MouseTracking: not TerminalMouseTracking.None } &&
            TerminalMouseEncoder.Encode(_session.Buffer.MouseEncoding, button, released, moved, cell.Column, cell.Row, Keyboard.Modifiers) is { } report)
        {
            _session.Write(report);
        }
    }

    private static int ButtonCode(MouseButton button) => button switch { MouseButton.Left => 0, MouseButton.Middle => 1, _ => 2 };

    /// <summary>The program must not believe that a button is still down when its release will never arrive here.</summary>
    private void ReleaseProgramButtons()
    {
        while (_programButtons.Count > 0)
        {
            MouseButton button = _programButtons[^1];
            _programButtons.RemoveAt(_programButtons.Count - 1);
            ReportMouse(ButtonCode(button), _reportedCell ?? default, released: true);
            if (_programButtons.Count == 0)
            {
                ReleaseMouseCapture();
            }
        }
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.ChangedButton is not (MouseButton.Left or MouseButton.Middle or MouseButton.Right))
        {
            return;
        }

        Focus();
        if (_session is null)
        {
            return;
        }

        e.Handled = true;
        Point position = e.GetPosition(this);
        if (e.ChangedButton == MouseButton.Left && (Keyboard.Modifiers & ModifierKeys.Control) != 0 && LinkAt(position) is { } link)
        {
            LinkClicked?.Invoke(this, link.Address);
        }
        else if (ProgramTakesMouse())
        {
            _reportedCell = CellAt(position);
            _programButtons.Remove(e.ChangedButton);
            _programButtons.Add(e.ChangedButton);
            ReportMouse(ButtonCode(e.ChangedButton), _reportedCell.Value);
            CaptureMouse();
        }
        else if (e.ChangedButton == MouseButton.Left)
        {
            StartSelection(HitTest(position), e.ClickCount);
        }
    }

    private void StartSelection((long Line, int Col) hit, int clicks)
    {
        TerminalScreenBuffer buffer = _session!.Buffer;
        ClearSelection();
        if (clicks == 2)
        {
            (int start, int end) = buffer.GetWordBounds((int)(hit.Line - buffer.LinesDropped), hit.Col);
            _selectionAnchor = (hit.Line, start);
            _selectionEnd = (hit.Line, end);
        }
        else if (clicks >= 3)
        {
            _selectionAnchor = (hit.Line, 0);
            _selectionEnd = (hit.Line, buffer.Columns - 1);
        }
        else
        {
            _selectionAnchor = hit;
            _isSelecting = true;
            CaptureMouse();
        }

        InvalidateVisual();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_session is null)
        {
            return;
        }

        Point position = e.GetPosition(this);
        if (_isSelecting)
        {
            // Past the edge the view scrolls for as long as the mouse is held there, moving or not.
            _edgeTimer.IsEnabled = position.Y < 0 || position.Y > ActualHeight;
            ExtendSelection(position, scroll: false);
            return;
        }

        UpdateHoveredLink();
        TerminalMouseTracking tracking = _session.Buffer.MouseTracking;
        bool dragging = _programButtons.Count > 0;
        if (dragging ? tracking < TerminalMouseTracking.Drag : tracking != TerminalMouseTracking.Motion || !ProgramTakesMouse())
        {
            return;
        }

        (int, int) cell = CellAt(position);
        if (cell != _reportedCell)
        {
            _reportedCell = cell;
            ReportMouse(dragging ? ButtonCode(_programButtons[^1]) : TerminalMouseEncoder.NoButton, cell, moved: true);
        }
    }

    private void ExtendSelection(Point position, bool scroll)
    {
        if (!_isSelecting || _session is null)
        {
            _edgeTimer.Stop();
            return;
        }

        if (scroll)
        {
            // Further away is faster.
            double past = position.Y < 0 ? position.Y : Math.Max(0, position.Y - ActualHeight);
            ScrollBy((int)(past < 0 ? Math.Floor(past / _cellHeight) : Math.Ceiling(past / _cellHeight)));
        }

        (long Line, int Col) hit = HitTest(position);
        if (_selectionEnd is not null || hit != _selectionAnchor)
        {
            _selectionEnd = hit;
            InvalidateVisual();
        }
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        base.OnMouseUp(e);
        if (_session is null)
        {
            return;
        }

        if (_programButtons.Remove(e.ChangedButton))
        {
            _reportedCell = CellAt(e.GetPosition(this));
            ReportMouse(ButtonCode(e.ChangedButton), _reportedCell.Value, released: true);
            if (_programButtons.Count == 0)
            {
                ReleaseMouseCapture();
            }

            e.Handled = true;
        }
        else if (e.ChangedButton == MouseButton.Left && _isSelecting)
        {
            EndSelecting();
            ReleaseMouseCapture();
        }
        else if (e.ChangedButton == MouseButton.Right)
        {
            // Copies the selection, or pastes when nothing is selected (Windows Terminal style).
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
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        ReleaseProgramButtons();
        EndSelecting();
    }

    private void EndSelecting()
    {
        _isSelecting = false;
        _edgeTimer.Stop();
        if (!HasSelection)
        {
            ClearSelection();
        }
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        UpdateHoveredLink();
    }

    private TerminalLink? LinkAt(Point position)
    {
        (long line, int col) = HitTest(position);
        return TerminalLinks.Find(_session!.Buffer, (int)(line - _session.Buffer.LinesDropped), col);
    }

    /// <summary>With Ctrl held, the address under the mouse is underlined and a click opens it.</summary>
    private void UpdateHoveredLink()
    {
        TerminalLink? link = _session is not null && IsMouseOver && (Keyboard.Modifiers & ModifierKeys.Control) != 0 ? LinkAt(Mouse.GetPosition(this)) : null;
        if (link != _hoveredLink?.Link)
        {
            _hoveredLink = link is null ? null : (link, _session!.Buffer.LinesDropped);
            Refresh();
        }
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        Wheel(e);
    }

    /// <summary>Also for the wheel over the scroll bar, which lies on top of the terminal.</summary>
    internal void Wheel(MouseWheelEventArgs e)
    {
        if (WheelNeedsKeyboard && !IsKeyboardFocused)
        {
            return;
        }

        e.Handled = true;
        if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            TerminalFontSize = Math.Clamp(TerminalFontSize + _zoomWheel.Add(e.Delta, 1), 9, 28);
            return;
        }

        if (_session is not { Buffer: var buffer })
        {
            return;
        }

        if (ProgramTakesMouse())
        {
            int turns = _reportWheel.Add(e.Delta, 1);
            for (int i = Math.Abs(turns); i > 0; i--)
            {
                ReportMouse(turns > 0 ? TerminalMouseEncoder.WheelUp : TerminalMouseEncoder.WheelDown, CellAt(e.GetPosition(this)));
            }

            return;
        }

        // Windows' setting; -1 stands for a page.
        int perNotch = SystemParameters.WheelScrollLines;
        int lines = _lineWheel.Add(e.Delta, perNotch < 0 ? Math.Max(1, buffer.Rows - 1) : perNotch);
        if (!buffer.IsAlternateScreen)
        {
            ScrollBy(-lines);
        }
        else if (lines != 0 && buffer.AlternateScroll && buffer.MouseTracking == TerminalMouseTracking.None && _session.IsRunning)
        {
            // A program without a mouse, such as a pager, moves by its arrow keys.
            string arrow = TerminalKeyEncoder.Encode(lines > 0 ? Key.Up : Key.Down, ModifierKeys.None, buffer.KeyModes)!;
            _session.Write(string.Concat(Enumerable.Repeat(arrow, Math.Abs(lines))));
        }
    }

    protected override void OnPreviewKeyUp(KeyEventArgs e)
    {
        base.OnPreviewKeyUp(e);
        UpdateHoveredLink();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (_session is null || e.Handled)
        {
            return;
        }

        UpdateHoveredLink();
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        ModifierKeys modifiers = Keyboard.Modifiers;
        bool ctrl = (modifiers & ModifierKeys.Control) != 0;
        bool shift = (modifiers & ModifierKeys.Shift) != 0;

        // The panel's shortcut belongs to the window.
        if (ctrl && key == Key.Oem3)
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

        if (shift && !ctrl && key is Key.PageUp or Key.PageDown && !_session.Buffer.IsAlternateScreen)
        {
            ScrollBy((key == Key.PageUp ? -1 : 1) * Math.Max(1, _session.Buffer.Rows - 1));
            e.Handled = true;
            return;
        }

        string? sequence = TerminalKeyEncoder.Encode(key, modifiers, _session.Buffer.KeyModes);
        if (sequence is not null)
        {
            ClearSelection();
            _session.Write(sequence);
            ScrollToEnd();
            e.Handled = true;
        }
    }

    protected override void OnTextInput(TextCompositionEventArgs e)
    {
        base.OnTextInput(e);
        if (_session is null)
        {
            return;
        }

        // Alt with a sign, such as Alt+. in bash. Letters were already sent by OnPreviewKeyDown; Alt+Space is the window's menu.
        ModifierKeys modifiers = Keyboard.Modifiers;
        if (e.SystemText.Length > 0 && e.SystemText != " " && modifiers == ModifierKeys.Alt)
        {
            _session.Write("\u001b" + e.SystemText);
            ScrollToEnd();
            e.Handled = true;
            return;
        }

        if (string.IsNullOrEmpty(e.Text))
        {
            return;
        }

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
        _session.Write(e.Text);
        ScrollToEnd();
        e.Handled = true;
    }

    private async void CopySelection()
    {
        string text = SelectedText;
        ClearSelection();
        InvalidateVisual();
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        await UseClipboardAsync(() =>
        {
            Clipboard.SetText(text);
            return true;
        });
    }

    private async void PasteFromClipboard()
    {
        TerminalSession? session = _session;
        string? text = session is null ? null : await UseClipboardAsync(() => Clipboard.ContainsText() ? Clipboard.GetText() : null);
        if (!string.IsNullOrEmpty(text))
        {
            session!.Paste(text);
            ScrollToEnd();
        }
    }

    private static async Task<T?> UseClipboardAsync<T>(Func<T?> use)
    {
        try
        {
            return await ClipboardThread.Shared.RunAsync(use);
        }
        catch (Exception ex) when (ex is ExternalException or OutOfMemoryException)
        {
            return default; // another program holds it: nothing is copied or pasted
        }
    }
}
