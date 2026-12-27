using System.Text;

namespace Maswadda.App.Terminal;

/// <summary>
/// A VT100/xterm screen model: parses the VT stream a pseudo console produces (cursor movement, erase, scroll
/// regions, insert/delete, SGR colours incl. 256/true colour, alternate screen, deferred wrap, wide characters,
/// OSC title and working-directory reports) into a grid of <see cref="TerminalCell"/>s plus scrollback.
/// UI-free and thread-safe: the reader thread feeds it, the renderer reads it while holding <see cref="SyncRoot"/>.
/// </summary>
public sealed class TerminalScreenBuffer
{
    public const int DefaultMaxScrollback = 5000;
    private const int MaxSequenceLength = 256;
    private const int MaxOscLength = 8192;

    private readonly object _sync = new();
    private readonly int _maxScrollback;
    private readonly int _trimChunk;
    private readonly List<TerminalCell[]> _scrollback = [];
    private readonly StringBuilder _sequence = new();
    private readonly int[] _params = new int[32];
    private readonly StringBuilder _responses = new();

    private TerminalCell[][] _main;
    private TerminalCell[][] _screen;
    private int _cols;
    private int _rows;
    private int _x;
    private int _y;
    private bool _wrapPending;
    private int _top;
    private int _bottom;
    private uint _fg;
    private uint _bg;
    private CellAttributes _attrs;
    private SavedCursor _saved;
    private SavedCursor _otherSaved; // the cursor saved by the screen that is not shown
    private bool _autoWrap = true;
    private bool _insertMode;
    private bool _g0LineDrawing;
    private bool _g1LineDrawing;
    private bool _shiftOut;
    private int _charsetTarget;
    private char _pendingHighSurrogate;
    private int _paramCount;
    private ParserState _state;
    private string? _pendingTitle;
    private string? _pendingDirectory;
    private bool _pendingPrompt;
    private int? _exitCode;
    private int _lastRune = ' ';
    private ushort _link;
    private readonly List<string> _linkAddresses = [];
    private readonly Dictionary<string, ushort> _linkNumbers = new(StringComparer.Ordinal);
    private readonly bool[] _isSubParam = new bool[32];
    private bool _consoleKeyRecords;
    private bool _modifyOtherKeys;
    private List<int> _keyboardFlags = []; // kitty keyboard protocol: the last one counts
    private List<int> _otherKeyboardFlags = [];

    public TerminalScreenBuffer(int columns = 120, int rows = 30, int maxScrollback = DefaultMaxScrollback)
    {
        _cols = Math.Max(2, columns);
        _rows = Math.Max(1, rows);
        _maxScrollback = Math.Max(0, maxScrollback);
        _trimChunk = Math.Max(1, Math.Min(256, _maxScrollback / 8));
        _main = CreateScreen(_cols, _rows);
        _screen = _main;
        _bottom = _rows - 1;
        CursorVisible = true;
    }

    private enum ParserState
    {
        Ground,
        Escape,
        EscapeCharset,
        EscapeSkipOne,
        Csi,
        Osc,
        OscEscape,
        IgnoreString,
        IgnoreStringEscape
    }

    private readonly record struct SavedCursor(int X, int Y, uint Fg, uint Bg, CellAttributes Attrs, bool G0LineDrawing);

    /// <summary>Raised (outside the lock) when the program sets the window title (OSC 0/2).</summary>
    public event Action<string>? TitleChanged;

    /// <summary>Raised (outside the lock) with the raw folder a shell reported (OSC 7, 9;9, 633;P;Cwd, 1337;CurrentDir).</summary>
    public event Action<string>? WorkingDirectoryReported;

    /// <summary>
    /// Raised (outside the lock) when one of our shells shows its prompt, with the exit code of the last program it ran; null when the
    /// shell does not say it. See <see cref="ShellLaunchBuilder"/>.
    /// </summary>
    public event Action<int?>? PromptShown;

    /// <summary>Raised (outside the lock) with bytes the terminal must send back to the program (DSR/DA replies).</summary>
    public event Action<string>? ResponseRequested;

    /// <summary>Lock to hold while reading cells for rendering.</summary>
    public object SyncRoot => _sync;

    public int Columns => _cols;

    public int Rows => _rows;

    public int CursorX => _x;

    public int CursorY => _y;

    public bool CursorVisible { get; private set; }

    public bool ApplicationCursorKeys { get; private set; }

    public bool BracketedPasteMode { get; private set; }

    /// <summary>A program has turned <see cref="BracketedPasteMode"/> on at some point (it may be off again by now).</summary>
    public bool BracketedPasteModeSeen { get; private set; }

    /// <summary>How many times <see cref="BracketedPasteMode"/> was turned on: tells a program that did it now from one before it.</summary>
    public int BracketedPasteModeStarts { get; private set; }

    public bool IsAlternateScreen { get; private set; }

    /// <summary>What the program wants to know about the mouse (DEC modes 1000, 1002, 1003).</summary>
    public TerminalMouseTracking MouseTracking { get; private set; }

    /// <summary>How the program wants mouse reports written (DEC modes 1005, 1006, 1015).</summary>
    public TerminalMouseEncoding MouseEncoding { get; private set; }

    /// <summary>The wheel sends arrow keys in the alternate screen (DEC mode 1007; on until a program turns it off).</summary>
    public bool AlternateScroll { get; private set; } = true;

    /// <summary>The program, or the pseudo console, wants to know when the terminal gets and loses the keyboard (DEC mode 1004).</summary>
    public bool FocusReporting { get; private set; }

    /// <summary>The program is in the middle of drawing a picture that should be shown at once (DEC mode 2026).</summary>
    public bool IsUpdating { get; private set; }

    /// <summary>How keys must be written for the program that runs now.</summary>
    public TerminalKeyModes KeyModes =>
        (ApplicationCursorKeys ? TerminalKeyModes.ApplicationCursor : 0) |
        (_consoleKeyRecords ? TerminalKeyModes.ConsoleRecords : 0) |
        (_modifyOtherKeys ? TerminalKeyModes.ModifyOtherKeys : 0) |
        ((KeyboardFlags & 1) != 0 ? TerminalKeyModes.Disambiguate : 0);

    private int KeyboardFlags => _keyboardFlags.Count > 0 ? _keyboardFlags[^1] : 0;

    public string? Title { get; private set; }

    public int ScrollbackCount => _scrollback.Count;

    /// <summary>Lines ever removed from the front of the scrollback (to keep selections anchored).</summary>
    public long LinesDropped { get; private set; }

    /// <summary>Scrollback plus screen rows.</summary>
    public int TotalLines => _scrollback.Count + _rows;

    /// <summary>Parses a chunk of VT output. Escape sequences and surrogate pairs may be split across calls.</summary>
    public void Feed(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        string? title;
        string? directory;
        string? response;
        bool prompt;
        int? exitCode;
        lock (_sync)
        {
            foreach (char ch in text)
            {
                Process(ch);
            }

            title = _pendingTitle;
            directory = _pendingDirectory;
            response = _responses.Length > 0 ? _responses.ToString() : null;
            prompt = _pendingPrompt;
            exitCode = _exitCode;
            _pendingTitle = null;
            _pendingDirectory = null;
            _pendingPrompt = false;
            _exitCode = prompt ? null : exitCode; // the code comes before the prompt, maybe in an earlier piece
            _responses.Clear();
        }

        if (title is not null)
        {
            TitleChanged?.Invoke(title);
        }

        if (directory is not null)
        {
            WorkingDirectoryReported?.Invoke(directory);
        }

        if (prompt)
        {
            PromptShown?.Invoke(exitCode);
        }

        if (response is not null)
        {
            ResponseRequested?.Invoke(response);
        }
    }

    /// <summary>Resizes the grid, keeping the cursor row visible (rows pushed off the top go to scrollback).</summary>
    public void Resize(int columns, int rows)
    {
        columns = Math.Max(2, columns);
        rows = Math.Max(1, rows);
        lock (_sync)
        {
            if (columns == _cols && rows == _rows)
            {
                return;
            }

            if (IsAlternateScreen)
            {
                // The normal screen keeps the line its cursor will come back to.
                int savedRow = _otherSaved.Y;
                _main = ResizeScreen(_main, columns, rows, ref savedRow, allowHistory: true);
                _otherSaved = _otherSaved with { Y = savedRow };
                _screen = ResizeScreen(_screen, columns, rows, ref _y, allowHistory: false);
            }
            else
            {
                int oldRow = _y;
                _main = ResizeScreen(_main, columns, rows, ref _y, allowHistory: true);
                _saved = _saved with { Y = Math.Max(0, _saved.Y - (oldRow - _y)) };
                _screen = _main;
            }

            _cols = columns;
            _rows = rows;
            _top = 0;
            _bottom = rows - 1;
            _x = Math.Clamp(_x, 0, columns - 1);
            _y = Math.Clamp(_y, 0, rows - 1);
            _wrapPending = false;
        }
    }

    /// <summary>Clears screen and scrollback; the cursor goes home.</summary>
    public void Clear()
    {
        lock (_sync)
        {
            ClearScrollbackCore();
            for (int r = 0; r < _rows; r++)
            {
                _screen[r] = BlankRow(_cols, TerminalColor.Default);
            }

            _x = 0;
            _y = 0;
            _wrapPending = false;
        }
    }

    /// <summary>
    /// The program or shell has ended: what it asked for (mouse, keys, alternate screen, scroll region) ends with it, also
    /// when it crashed. The text stays.
    /// </summary>
    public void EndProgram()
    {
        lock (_sync)
        {
            _state = ParserState.Ground;
            if (IsAlternateScreen)
            {
                SwitchScreen(false);
                _x = 0;
                _y = Math.Max(0, Array.FindLastIndex(_main, row => row.Any(c => !c.IsBlank)));
            }

            SoftReset();
            ResetInputModes();
            FocusReporting = false;
            _consoleKeyRecords = false;
        }
    }

    /// <summary>The web address of <see cref="TerminalCell.Link"/>, or null for a cell without one. Hold <see cref="SyncRoot"/>.</summary>
    public string? GetLinkAddress(ushort link) => link > 0 && link <= _linkAddresses.Count ? _linkAddresses[link - 1] : null;

    public void ClearScrollback()
    {
        lock (_sync)
        {
            ClearScrollbackCore();
        }
    }

    /// <summary>The cells of a line (0 = oldest scrollback line). Scrollback lines may be shorter than <see cref="Columns"/>. Hold <see cref="SyncRoot"/>.</summary>
    public TerminalCell[] GetLineUnsafe(int absoluteRow)
    {
        if (absoluteRow < 0)
        {
            return [];
        }

        if (absoluteRow < _scrollback.Count)
        {
            return _scrollback[absoluteRow];
        }

        int screenRow = absoluteRow - _scrollback.Count;
        return screenRow < _rows ? _screen[screenRow] : [];
    }

    /// <summary>The cell at a position (blank beyond the end of a line). Hold <see cref="SyncRoot"/>.</summary>
    public TerminalCell GetCellUnsafe(int absoluteRow, int column)
    {
        TerminalCell[] line = GetLineUnsafe(absoluteRow);
        return column >= 0 && column < line.Length ? line[column] : TerminalCell.Blank;
    }

    /// <summary>The text of one line, trailing blanks trimmed.</summary>
    public string GetLineText(int absoluteRow)
    {
        lock (_sync)
        {
            return LineToString(GetLineUnsafe(absoluteRow), 0, int.MaxValue).TrimEnd();
        }
    }

    /// <summary>The visible screen as text: one line per row, trailing blanks trimmed.</summary>
    public string GetScreenText()
    {
        lock (_sync)
        {
            var sb = new StringBuilder();
            for (int r = 0; r < _rows; r++)
            {
                if (r > 0)
                {
                    sb.Append('\n');
                }

                sb.Append(LineToString(_screen[r], 0, int.MaxValue).TrimEnd());
            }

            return sb.ToString().TrimEnd('\n');
        }
    }

    /// <summary>The text between two positions (inclusive, any order), lines joined with CRLF.</summary>
    public string GetText(int startRow, int startColumn, int endRow, int endColumn)
    {
        lock (_sync)
        {
            if ((startRow, startColumn).CompareTo((endRow, endColumn)) > 0)
            {
                (startRow, startColumn, endRow, endColumn) = (endRow, endColumn, startRow, startColumn);
            }

            int last = TotalLines - 1;
            startRow = Math.Clamp(startRow, 0, last);
            endRow = Math.Clamp(endRow, 0, last);
            var sb = new StringBuilder();
            for (int r = startRow; r <= endRow; r++)
            {
                int from = r == startRow ? Math.Max(0, startColumn) : 0;
                int to = r == endRow ? endColumn : int.MaxValue;
                sb.Append(LineToString(GetLineUnsafe(r), from, to).TrimEnd());
                if (r < endRow)
                {
                    sb.Append("\r\n");
                }
            }

            return sb.ToString();
        }
    }

    /// <summary>Column range of the word under a position (for double-click selection).</summary>
    public (int Start, int End) GetWordBounds(int absoluteRow, int column)
    {
        lock (_sync)
        {
            TerminalCell[] line = GetLineUnsafe(absoluteRow);
            if (column < 0 || column >= line.Length || !IsWordRune(line[column].Rune))
            {
                return (column, column);
            }

            int start = column;
            int end = column;
            while (start > 0 && IsWordRune(line[start - 1].Rune))
            {
                start--;
            }

            while (end < line.Length - 1 && IsWordRune(line[end + 1].Rune))
            {
                end++;
            }

            return (start, end);
        }
    }

    private static bool IsWordRune(int rune) =>
        rune == 0 || rune > ' ' && rune is not ('"' or '\'' or '`' or '(' or ')' or '[' or ']' or '{' or '}' or '<' or '>' or '|' or ',' or ';');

    private static string LineToString(TerminalCell[] line, int from, int to)
    {
        var sb = new StringBuilder();
        int end = Math.Min(line.Length - 1, to);
        for (int c = Math.Max(0, from); c <= end; c++)
        {
            if (!line[c].IsContinuation)
            {
                sb.Append(line[c].Text);
            }
        }

        return sb.ToString();
    }

    private void Process(char ch)
    {
        switch (_state)
        {
            case ParserState.Ground:
                ProcessGround(ch);
                break;

            case ParserState.Escape:
                ProcessEscape(ch);
                break;

            case ParserState.EscapeCharset:
                if (_charsetTarget == 0)
                {
                    _g0LineDrawing = ch == '0';
                }
                else if (_charsetTarget == 1)
                {
                    _g1LineDrawing = ch == '0';
                }

                _state = ParserState.Ground;
                break;

            case ParserState.EscapeSkipOne:
                _state = ParserState.Ground;
                break;

            case ParserState.Csi:
                if (ch >= 0x40 && ch <= 0x7E)
                {
                    ExecuteCsi(ch);
                    _state = ParserState.Ground;
                }
                else if (ch == '\x1b')
                {
                    _state = ParserState.Escape;
                }
                else if (ch < 0x20)
                {
                    ExecuteControl(ch);
                }
                else if (_sequence.Length < MaxSequenceLength)
                {
                    _sequence.Append(ch);
                }
                else
                {
                    _state = ParserState.Ground;
                }

                break;

            case ParserState.Osc:
                if (ch == '\a')
                {
                    DispatchOsc();
                    _state = ParserState.Ground;
                }
                else if (ch == '\x1b')
                {
                    _state = ParserState.OscEscape;
                }
                else if (_sequence.Length < MaxOscLength)
                {
                    _sequence.Append(ch);
                }

                break;

            case ParserState.OscEscape:
                DispatchOsc();
                _state = ParserState.Ground;
                if (ch != '\\')
                {
                    _state = ParserState.Escape;
                    ProcessEscape(ch);
                }

                break;

            case ParserState.IgnoreString:
                if (ch == '\x1b')
                {
                    _state = ParserState.IgnoreStringEscape;
                }
                else if (ch == '\a')
                {
                    _state = ParserState.Ground;
                }

                break;

            case ParserState.IgnoreStringEscape:
                _state = ch == '\\' ? ParserState.Ground : ParserState.IgnoreString;
                break;
        }
    }

    private void ProcessGround(char ch)
    {
        if (ch == '\x1b')
        {
            _pendingHighSurrogate = '\0';
            _state = ParserState.Escape;
            return;
        }

        if (ch < 0x20 || ch == 0x7F)
        {
            ExecuteControl(ch);
            return;
        }

        if (char.IsHighSurrogate(ch))
        {
            _pendingHighSurrogate = ch;
            return;
        }

        if (char.IsLowSurrogate(ch))
        {
            if (_pendingHighSurrogate != '\0')
            {
                int rune = char.ConvertToUtf32(_pendingHighSurrogate, ch);
                _pendingHighSurrogate = '\0';
                Print(rune);
            }

            return;
        }

        _pendingHighSurrogate = '\0';
        Print(ch);
    }

    private void ProcessEscape(char ch)
    {
        _state = ParserState.Ground;
        switch (ch)
        {
            case '[':
                _sequence.Clear();
                _state = ParserState.Csi;
                break;
            case ']':
                _sequence.Clear();
                _state = ParserState.Osc;
                break;
            case 'P' or 'X' or '^' or '_':
                _state = ParserState.IgnoreString;
                break;
            case '(':
                _charsetTarget = 0;
                _state = ParserState.EscapeCharset;
                break;
            case ')':
                _charsetTarget = 1;
                _state = ParserState.EscapeCharset;
                break;
            case '*' or '+' or '-' or '.' or '/':
                _charsetTarget = 2;
                _state = ParserState.EscapeCharset;
                break;
            case '#' or ' ' or '%':
                _state = ParserState.EscapeSkipOne;
                break;
            case '7':
                SaveCursor();
                break;
            case '8':
                RestoreCursor();
                break;
            case 'D':
                LineFeed();
                break;
            case 'E':
                _x = 0;
                LineFeed();
                break;
            case 'M':
                ReverseIndex();
                break;
            case 'c':
                FullReset();
                break;
            case '\x1b':
                _state = ParserState.Escape;
                break;
        }
    }

    private void ExecuteControl(char ch)
    {
        switch (ch)
        {
            case '\b':
                if (_x > 0)
                {
                    _x--;
                }

                _wrapPending = false;
                break;
            case '\t':
                TabForward(1);
                break;
            case '\n' or '\v' or '\f':
                LineFeed();
                break;
            case '\r':
                _x = 0;
                _wrapPending = false;
                break;
            case '\x0E':
                _shiftOut = true;
                break;
            case '\x0F':
                _shiftOut = false;
                break;
        }
    }

    private void Print(int rune)
    {
        if ((_shiftOut ? _g1LineDrawing : _g0LineDrawing) && rune is >= 0x5F and <= 0x7E)
        {
            rune = MapDecSpecialGraphics(rune);
        }

        int width = RuneWidth(rune);
        if (width == 0 || JoinsPrevious(rune))
        {
            AddToPrevious(rune);
            return;
        }

        _lastRune = rune;

        if (width == 2 && _cols < 2)
        {
            width = 1;
        }

        if (_wrapPending)
        {
            _wrapPending = false;
            if (_autoWrap)
            {
                _screen[_y][_cols - 1].Attributes |= CellAttributes.Wrapped;
                _x = 0;
                LineFeed();
            }
        }

        if (width == 2 && _x == _cols - 1 && _autoWrap)
        {
            BreakWideCharAt(_screen[_y], _x);
            _screen[_y][_x] = EraseCell() with { Attributes = CellAttributes.Wrapped };
            _x = 0;
            LineFeed();
        }

        if (_insertMode)
        {
            InsertBlanks(width);
        }

        TerminalCell[] row = _screen[_y];
        BreakWideCharAt(row, _x);
        if (width == 2 && _x + 1 < _cols)
        {
            BreakWideCharAt(row, _x + 1);
        }

        row[_x] = new TerminalCell { Rune = rune, Foreground = _fg, Background = _bg, Attributes = _attrs, Link = _link };
        if (width == 2 && _x + 1 < _cols)
        {
            row[_x + 1] = new TerminalCell { Rune = 0, Foreground = _fg, Background = _bg, Attributes = _attrs, Link = _link };
        }

        if (_x + width >= _cols)
        {
            _x = _cols - 1;
            _wrapPending = _autoWrap;
        }
        else
        {
            _x += width;
        }
    }

    /// <summary>The cell of the character printed last, when the cursor still stands behind it; -1 otherwise.</summary>
    private int PreviousCell()
    {
        int x = _wrapPending ? _x : _x - 1;
        if (x > 0 && _screen[_y][x].IsContinuation)
        {
            x--;
        }

        return x >= 0 && _screen[_y][x].Rune is not (0 or ' ') ? x : -1;
    }

    /// <summary>An emoji made of several: a skin tone, or what follows a zero-width joiner.</summary>
    private bool JoinsPrevious(int rune)
    {
        if (rune < 0x2000 || PreviousCell() is not (>= 0 and int x))
        {
            return false;
        }

        TerminalCell previous = _screen[_y][x];
        return previous.Rune >= TerminalClusters.First && previous.Text[^1] == '\u200D' ||
               rune is >= 0x1F3FB and <= 0x1F3FF && previous.Rune >= 0x2000;
    }

    private void AddToPrevious(int rune)
    {
        int x = PreviousCell();
        if (x < 0 || rune is 0x200B or 0x200E or 0x200F)
        {
            return;
        }

        TerminalCell[] row = _screen[_y];
        row[x].Rune = TerminalClusters.Join(row[x].Rune, rune);

        // "Show as emoji" makes a narrow sign two cells wide.
        if (rune == 0xFE0F && x + 1 < _cols && !row[x + 1].IsContinuation)
        {
            BreakWideCharAt(row, x + 1);
            row[x + 1] = row[x] with { Rune = 0 };
            _wrapPending = x + 2 >= _cols && _autoWrap;
            _x = Math.Min(_cols - 1, x + 2);
        }
    }

    /// <summary>Overwriting one half of a double-width character blanks its other half.</summary>
    private void BreakWideCharAt(TerminalCell[] row, int col)
    {
        if (row[col].IsContinuation && col > 0)
        {
            row[col - 1].Rune = ' ';
        }
        else if (col + 1 < row.Length && row[col + 1].IsContinuation)
        {
            row[col + 1].Rune = ' ';
        }
    }

    private void LineFeed()
    {
        _wrapPending = false;
        if (_y == _bottom)
        {
            ScrollUp(1);
        }
        else if (_y < _rows - 1)
        {
            _y++;
        }
    }

    private void ReverseIndex()
    {
        _wrapPending = false;
        if (_y == _top)
        {
            ScrollDown(1);
        }
        else if (_y > 0)
        {
            _y--;
        }
    }

    private void ScrollUp(int count)
    {
        int height = _bottom - _top + 1;
        count = Math.Clamp(count, 1, height);
        for (int i = 0; i < count; i++)
        {
            if (_top == 0 && !IsAlternateScreen)
            {
                PushToScrollback(_screen[_top + i]);
            }
        }

        Array.Copy(_screen, _top + count, _screen, _top, height - count);
        for (int r = _bottom - count + 1; r <= _bottom; r++)
        {
            _screen[r] = BlankRow(_cols, _bg);
        }
    }

    private void ScrollDown(int count)
    {
        int height = _bottom - _top + 1;
        count = Math.Clamp(count, 1, height);
        Array.Copy(_screen, _top, _screen, _top + count, height - count);
        for (int r = _top; r < _top + count; r++)
        {
            _screen[r] = BlankRow(_cols, _bg);
        }
    }

    private void PushToScrollback(TerminalCell[] row)
    {
        if (_maxScrollback == 0)
        {
            return;
        }

        int last = row.Length - 1;
        while (last >= 0 && row[last].IsBlank)
        {
            last--;
        }

        var copy = new TerminalCell[last + 1];
        Array.Copy(row, copy, last + 1);
        _scrollback.Add(copy);

        if (_scrollback.Count > _maxScrollback + _trimChunk - 1)
        {
            int remove = _scrollback.Count - _maxScrollback;
            _scrollback.RemoveRange(0, remove);
            LinesDropped += remove;
        }
    }

    private void ClearScrollbackCore()
    {
        LinesDropped += _scrollback.Count;
        _scrollback.Clear();
    }

    private void ExecuteCsi(char final)
    {
        string raw = _sequence.ToString();
        int start = 0;
        char prefix = '\0';
        if (raw.Length > 0 && raw[0] is '?' or '>' or '<' or '=')
        {
            prefix = raw[0];
            start = 1;
        }

        int end = raw.Length;
        while (end > start && raw[end - 1] >= 0x20 && raw[end - 1] <= 0x2F)
        {
            end--;
        }

        string intermediates = raw[end..];
        ParseParams(raw.AsSpan(start, end - start));

        if (intermediates.Length > 0)
        {
            if (intermediates == "!" && final == 'p')
            {
                SoftReset();
            }

            return;
        }

        if (prefix == '?')
        {
            if (final is 'h' or 'l')
            {
                SetPrivateModes(final == 'h');
            }
            else if (final == 'u')
            {
                _responses.Append("\x1b[?").Append(KeyboardFlags).Append('u');
            }
            else if (final == 'm' && Arg(0, 0) == 4)
            {
                _responses.Append("\x1b[>4;").Append(_modifyOtherKeys ? 2 : 0).Append('m');
            }

            return;
        }

        if (prefix == '>')
        {
            if (final == 'c')
            {
                _responses.Append("\x1b[>0;10;1c");
            }
            else if (final == 'm' && Arg(0, 0) is 0 or 4)
            {
                _modifyOtherKeys = Arg(0, 0) == 4 && Arg(1, 0) > 0;
            }
            else if (final == 'u' && _keyboardFlags.Count < 32)
            {
                _keyboardFlags.Add(Arg(0, 0) & 1); // only "tell keys apart" is supported
            }

            return;
        }

        if (prefix != '\0')
        {
            if (final == 'u')
            {
                ChangeKeyboardFlags(prefix);
            }

            return;
        }

        int n = Math.Max(1, Arg(0, 1));
        switch (final)
        {
            case '@':
                InsertBlanks(n);
                break;
            case 'A':
                _y = Math.Max(_y >= _top ? _top : 0, _y - n);
                _wrapPending = false;
                break;
            case 'B' or 'e':
                _y = Math.Min(_y <= _bottom ? _bottom : _rows - 1, _y + n);
                _wrapPending = false;
                break;
            case 'C' or 'a':
                _x = Math.Min(_cols - 1, _x + n);
                _wrapPending = false;
                break;
            case 'D':
                _x = Math.Max(0, _x - n);
                _wrapPending = false;
                break;
            case 'E':
                _y = Math.Min(_y <= _bottom ? _bottom : _rows - 1, _y + n);
                _x = 0;
                _wrapPending = false;
                break;
            case 'F':
                _y = Math.Max(_y >= _top ? _top : 0, _y - n);
                _x = 0;
                _wrapPending = false;
                break;
            case 'G' or '`':
                _x = Math.Clamp(n - 1, 0, _cols - 1);
                _wrapPending = false;
                break;
            case 'H' or 'f':
                _y = Math.Clamp(Math.Max(1, Arg(0, 1)) - 1, 0, _rows - 1);
                _x = Math.Clamp(Math.Max(1, Arg(1, 1)) - 1, 0, _cols - 1);
                _wrapPending = false;
                break;
            case 'd':
                _y = Math.Clamp(n - 1, 0, _rows - 1);
                _wrapPending = false;
                break;
            case 'I':
                TabForward(n);
                break;
            case 'Z':
                for (int i = 0; i < n && _x > 0; i++)
                {
                    _x = (_x - 1) / 8 * 8;
                }

                _wrapPending = false;
                break;
            case 'J':
                EraseDisplay(Arg(0, 0));
                break;
            case 'K':
                EraseLine(Arg(0, 0));
                break;
            case 'L':
                InsertLines(n);
                break;
            case 'M':
                DeleteLines(n);
                break;
            case 'P':
                DeleteChars(n);
                break;
            case 'X':
                FillRow(_screen[_y], _x, Math.Min(_cols, _x + n));
                break;
            case 'S':
                ScrollUp(n);
                break;
            case 'T':
                if (_paramCount <= 1)
                {
                    ScrollDown(n);
                }

                break;
            case 'b':
                for (int i = Math.Min(n, _cols * _rows); i > 0; i--)
                {
                    Print(_lastRune);
                }

                break;
            case 'm':
                ApplySgr();
                break;
            case 'r':
                SetScrollRegion(Math.Max(1, Arg(0, 1)), Arg(1, _rows) <= 0 ? _rows : Arg(1, _rows));
                break;
            case 's':
                SaveCursor();
                break;
            case 'u':
                RestoreCursor();
                break;
            case 'h' or 'l':
                for (int i = 0; i < _paramCount; i++)
                {
                    if (_params[i] == 4)
                    {
                        _insertMode = final == 'h';
                    }
                }

                break;
            case 'n':
                if (Arg(0, 0) == 5)
                {
                    _responses.Append("\x1b[0n");
                }
                else if (Arg(0, 0) == 6)
                {
                    _responses.Append("\x1b[").Append(_y + 1).Append(';').Append(_x + 1).Append('R');
                }

                break;
            case 'c':
                if (Arg(0, 0) == 0)
                {
                    _responses.Append("\x1b[?1;2c");
                }

                break;
        }
    }

    private void ParseParams(ReadOnlySpan<char> text)
    {
        _paramCount = 0;
        Array.Clear(_isSubParam);
        if (text.IsEmpty)
        {
            return;
        }

        int value = -1;
        foreach (char ch in text)
        {
            if (ch is >= '0' and <= '9')
            {
                value = (value < 0 ? 0 : value) * 10 + (ch - '0');
                if (value > 65535)
                {
                    value = 65535;
                }
            }
            else if (ch is ';' or ':')
            {
                if (_paramCount < _params.Length)
                {
                    _params[_paramCount++] = value;
                }

                value = -1;
                if (ch == ':' && _paramCount < _params.Length)
                {
                    _isSubParam[_paramCount] = true;
                }
            }
        }

        if (_paramCount < _params.Length)
        {
            _params[_paramCount++] = value;
        }
    }

    private int Arg(int index, int defaultValue) =>
        index < _paramCount && _params[index] >= 0 ? _params[index] : defaultValue;

    private void SetPrivateModes(bool enable)
    {
        for (int i = 0; i < _paramCount; i++)
        {
            switch (_params[i])
            {
                case 1:
                    ApplicationCursorKeys = enable;
                    break;
                case 7:
                    _autoWrap = enable;
                    if (!enable)
                    {
                        _wrapPending = false;
                    }

                    break;
                case 25:
                    CursorVisible = enable;
                    break;
                case 47 or 1047:
                    SwitchScreen(enable);
                    break;
                case 1049:
                    if (enable)
                    {
                        SaveCursor();
                        SwitchScreen(true);
                    }
                    else
                    {
                        SwitchScreen(false);
                        RestoreCursor();
                    }

                    break;
                case 1000 or 1002 or 1003:
                    MouseTracking = !enable ? TerminalMouseTracking.None
                        : _params[i] switch { 1000 => TerminalMouseTracking.Buttons, 1002 => TerminalMouseTracking.Drag, _ => TerminalMouseTracking.Motion };
                    break;
                case 1004:
                    FocusReporting = enable;
                    break;
                case 1005 or 1006 or 1015:
                    MouseEncoding = !enable ? TerminalMouseEncoding.Default
                        : _params[i] switch { 1005 => TerminalMouseEncoding.Utf8, 1006 => TerminalMouseEncoding.Sgr, _ => TerminalMouseEncoding.Urxvt };
                    break;
                case 1007:
                    AlternateScroll = enable;
                    break;
                case 1048 when enable:
                    SaveCursor();
                    break;
                case 1048:
                    RestoreCursor();
                    break;
                case 2026:
                    IsUpdating = enable;
                    break;
                case 9001:
                    _consoleKeyRecords = enable; // the pseudo console asks for Windows' own key events
                    break;
                case 2004:
                    BracketedPasteMode = enable;
                    BracketedPasteModeSeen |= enable;
                    BracketedPasteModeStarts += enable ? 1 : 0;
                    break;
            }
        }
    }

    private void SwitchScreen(bool alternate)
    {
        if (alternate == IsAlternateScreen)
        {
            return;
        }

        IsAlternateScreen = alternate;
        _screen = alternate ? CreateScreen(_cols, _rows) : _main;
        _top = 0;
        _bottom = _rows - 1;
        _wrapPending = false;
        (_saved, _otherSaved) = (_otherSaved, _saved);
        (_keyboardFlags, _otherKeyboardFlags) = (_otherKeyboardFlags, _keyboardFlags);
    }

    /// <summary>CSI &lt; n u takes the last keyboard flags away, CSI = flags ; how u changes them.</summary>
    private void ChangeKeyboardFlags(char prefix)
    {
        if (prefix == '<')
        {
            int count = Math.Min(Math.Max(1, Arg(0, 1)), _keyboardFlags.Count);
            _keyboardFlags.RemoveRange(_keyboardFlags.Count - count, count);
        }
        else if (prefix == '=')
        {
            int flags = Arg(0, 0) & 1;
            flags = Arg(1, 1) switch { 2 => KeyboardFlags | flags, 3 => KeyboardFlags & ~flags, _ => flags };
            if (_keyboardFlags.Count == 0)
            {
                _keyboardFlags.Add(flags);
            }

            _keyboardFlags[^1] = flags;
        }
    }

    /// <summary>
    /// The shell shows its prompt, so the program before it has ended. One that crashed left the mouse, the keys and the
    /// alternate screen as they were. The pseudo console still draws in that screen, so its text becomes the normal one
    /// and what was there before goes to the scrollback.
    /// </summary>
    private void OnShellPrompt()
    {
        ResetInputModes();
        CursorVisible = true;
        if (!IsAlternateScreen)
        {
            return;
        }

        int last = Array.FindLastIndex(_main, row => row.Any(c => !c.IsBlank));
        IsAlternateScreen = false;
        for (int r = 0; r <= last; r++)
        {
            PushToScrollback(_main[r]);
        }

        _main = _screen;
    }

    private void ResetInputModes()
    {
        MouseTracking = TerminalMouseTracking.None;
        MouseEncoding = TerminalMouseEncoding.Default;
        AlternateScroll = true;
        IsUpdating = false;
        ApplicationCursorKeys = false;
        BracketedPasteMode = false;
        _modifyOtherKeys = false;
        _keyboardFlags.Clear();
        _otherKeyboardFlags.Clear();
        _link = 0;
    }

    private void EraseDisplay(int mode)
    {
        switch (mode)
        {
            case 0:
                FillRow(_screen[_y], _x, _cols);
                for (int r = _y + 1; r < _rows; r++)
                {
                    FillRow(_screen[r], 0, _cols);
                }

                break;
            case 1:
                for (int r = 0; r < _y; r++)
                {
                    FillRow(_screen[r], 0, _cols);
                }

                FillRow(_screen[_y], 0, _x + 1);
                break;
            case 2:
                for (int r = 0; r < _rows; r++)
                {
                    FillRow(_screen[r], 0, _cols);
                }

                break;
            case 3:
                ClearScrollbackCore();
                break;
        }
    }

    private void EraseLine(int mode)
    {
        TerminalCell[] row = _screen[_y];
        switch (mode)
        {
            case 0:
                FillRow(row, _x, _cols);
                break;
            case 1:
                FillRow(row, 0, _x + 1);
                break;
            case 2:
                FillRow(row, 0, _cols);
                break;
        }
    }

    private void InsertLines(int count)
    {
        if (_y < _top || _y > _bottom)
        {
            return;
        }

        int height = _bottom - _y + 1;
        count = Math.Min(count, height);
        Array.Copy(_screen, _y, _screen, _y + count, height - count);
        for (int r = _y; r < _y + count; r++)
        {
            _screen[r] = BlankRow(_cols, _bg);
        }

        _x = 0;
        _wrapPending = false;
    }

    private void DeleteLines(int count)
    {
        if (_y < _top || _y > _bottom)
        {
            return;
        }

        int height = _bottom - _y + 1;
        count = Math.Min(count, height);
        Array.Copy(_screen, _y + count, _screen, _y, height - count);
        for (int r = _bottom - count + 1; r <= _bottom; r++)
        {
            _screen[r] = BlankRow(_cols, _bg);
        }

        _x = 0;
        _wrapPending = false;
    }

    private void InsertBlanks(int count)
    {
        TerminalCell[] row = _screen[_y];
        count = Math.Min(count, _cols - _x);
        Array.Copy(row, _x, row, _x + count, _cols - _x - count);
        FillRow(row, _x, _x + count);
        _wrapPending = false;
    }

    private void DeleteChars(int count)
    {
        TerminalCell[] row = _screen[_y];
        count = Math.Min(count, _cols - _x);
        Array.Copy(row, _x + count, row, _x, _cols - _x - count);
        FillRow(row, _cols - count, _cols);
        _wrapPending = false;
    }

    private void TabForward(int count)
    {
        for (int i = 0; i < count; i++)
        {
            _x = Math.Min(_cols - 1, (_x / 8 + 1) * 8);
        }

        _wrapPending = false;
    }

    private void SetScrollRegion(int top, int bottom)
    {
        top = Math.Clamp(top, 1, _rows) - 1;
        bottom = Math.Clamp(bottom, 1, _rows) - 1;
        if (bottom <= top)
        {
            top = 0;
            bottom = _rows - 1;
        }

        _top = top;
        _bottom = bottom;
        _x = 0;
        _y = 0;
        _wrapPending = false;
    }

    private void ApplySgr()
    {
        if (_paramCount == 0)
        {
            ResetAttributes();
            return;
        }

        for (int i = 0; i < _paramCount; i++)
        {
            int code = Math.Max(0, _params[i]);
            if (code == 4 && i + 1 < _paramCount && _isSubParam[i + 1])
            {
                // 4:0 is no underline; the other kinds (double, wavy) are drawn as a plain one.
                code = _params[i + 1] == 0 ? 24 : 4;
                i++;
            }

            switch (code)
            {
                case 0:
                    ResetAttributes();
                    break;
                case 1:
                    _attrs |= CellAttributes.Bold;
                    break;
                case 2:
                    _attrs |= CellAttributes.Dim;
                    break;
                case 3:
                    _attrs |= CellAttributes.Italic;
                    break;
                case 4 or 21:
                    _attrs |= CellAttributes.Underline;
                    break;
                case 7:
                    _attrs |= CellAttributes.Inverse;
                    break;
                case 8:
                    _attrs |= CellAttributes.Hidden;
                    break;
                case 9:
                    _attrs |= CellAttributes.Strikethrough;
                    break;
                case 22:
                    _attrs &= ~(CellAttributes.Bold | CellAttributes.Dim);
                    break;
                case 23:
                    _attrs &= ~CellAttributes.Italic;
                    break;
                case 24:
                    _attrs &= ~CellAttributes.Underline;
                    break;
                case 27:
                    _attrs &= ~CellAttributes.Inverse;
                    break;
                case 28:
                    _attrs &= ~CellAttributes.Hidden;
                    break;
                case 29:
                    _attrs &= ~CellAttributes.Strikethrough;
                    break;
                case >= 30 and <= 37:
                    _fg = TerminalColor.Indexed(code - 30);
                    break;
                case 39:
                    _fg = TerminalColor.Default;
                    break;
                case >= 40 and <= 47:
                    _bg = TerminalColor.Indexed(code - 40);
                    break;
                case 49:
                    _bg = TerminalColor.Default;
                    break;
                case >= 90 and <= 97:
                    _fg = TerminalColor.Indexed(code - 90 + 8);
                    break;
                case >= 100 and <= 107:
                    _bg = TerminalColor.Indexed(code - 100 + 8);
                    break;
                case 38 or 48 or 58:
                    uint? color = ReadExtendedColor(ref i);
                    if (color is { } value)
                    {
                        if (code == 38)
                        {
                            _fg = value;
                        }
                        else if (code == 48)
                        {
                            _bg = value;
                        }
                    }

                    break;
            }
        }
    }

    private uint? ReadExtendedColor(ref int i)
    {
        if (i + 1 >= _paramCount)
        {
            return null;
        }

        int mode = _params[i + 1];
        if (mode == 5 && i + 2 < _paramCount)
        {
            int index = Math.Max(0, _params[i + 2]);
            i += 2;
            return TerminalColor.Indexed(index);
        }

        if (mode == 2 && i + 4 < _paramCount)
        {
            if (i + 5 < _paramCount && _isSubParam[i + 5])
            {
                i++; // 38:2:<colour space>:r:g:b
            }

            uint rgb = TerminalColor.Rgb(Math.Max(0, _params[i + 2]), Math.Max(0, _params[i + 3]), Math.Max(0, _params[i + 4]));
            i += 4;
            return rgb;
        }

        i = _paramCount;
        return null;
    }

    private void ResetAttributes()
    {
        _fg = TerminalColor.Default;
        _bg = TerminalColor.Default;
        _attrs = CellAttributes.None;
    }

    private void SaveCursor() =>
        _saved = new SavedCursor(_x, _y, _fg, _bg, _attrs, _g0LineDrawing);

    private void RestoreCursor()
    {
        _x = Math.Clamp(_saved.X, 0, _cols - 1);
        _y = Math.Clamp(_saved.Y, 0, _rows - 1);
        _fg = _saved.Fg;
        _bg = _saved.Bg;
        _attrs = _saved.Attrs;
        _g0LineDrawing = _saved.G0LineDrawing;
        _wrapPending = false;
    }

    private void SoftReset()
    {
        ResetAttributes();
        CursorVisible = true;
        _autoWrap = true;
        _insertMode = false;
        ApplicationCursorKeys = false;
        _top = 0;
        _bottom = _rows - 1;
        _g0LineDrawing = false;
        _g1LineDrawing = false;
        _shiftOut = false;
        _wrapPending = false;
    }

    private void FullReset()
    {
        SoftReset();
        ResetInputModes();
        FocusReporting = false;
        _consoleKeyRecords = false; // the pseudo console asks for both again after a reset
        IsAlternateScreen = false;
        _main = CreateScreen(_cols, _rows);
        _screen = _main;
        _x = 0;
        _y = 0;
        _saved = default;
    }

    private void DispatchOsc()
    {
        string payload = _sequence.ToString();
        _sequence.Clear();
        int semi = payload.IndexOf(';');
        string code = semi < 0 ? payload : payload[..semi];
        string argument = semi < 0 ? string.Empty : payload[(semi + 1)..];

        switch (code)
        {
            case "0" or "2":
                Title = argument;
                _pendingTitle = argument;
                break;
            case "7":
                _pendingDirectory = argument;
                break;
            case "9" when argument.StartsWith("9;", StringComparison.Ordinal):
                _pendingDirectory = argument[2..];
                _pendingPrompt = true;
                OnShellPrompt(); // our shells send this with every prompt, see ShellLaunchBuilder
                break;
            case "133" when argument.StartsWith("D;", StringComparison.Ordinal):
                _exitCode = int.TryParse(argument.AsSpan(2), System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out int exit) ? exit : null;
                break;
            case "8":
                int address = argument.IndexOf(';');
                _link = address < 0 ? (ushort)0 : LinkNumber(argument[(address + 1)..]);
                break;
            case "633" when argument.StartsWith("P;Cwd=", StringComparison.Ordinal):
                _pendingDirectory = argument["P;Cwd=".Length..];
                break;
            case "1337" when argument.StartsWith("CurrentDir=", StringComparison.Ordinal):
                _pendingDirectory = argument["CurrentDir=".Length..];
                break;
        }
    }

    private ushort LinkNumber(string address)
    {
        if (!TerminalLinks.IsWebAddress(address))
        {
            return 0;
        }

        if (!_linkNumbers.TryGetValue(address, out ushort number) && _linkAddresses.Count < ushort.MaxValue)
        {
            _linkAddresses.Add(address);
            _linkNumbers[address] = number = (ushort)_linkAddresses.Count;
        }

        return number;
    }

    private TerminalCell EraseCell() => new() { Rune = ' ', Background = _bg };

    private void FillRow(TerminalCell[] row, int from, int to)
    {
        TerminalCell blank = EraseCell();
        if (from > 0 && from < row.Length && row[from].IsContinuation)
        {
            row[from - 1].Rune = ' ';
        }

        if (to > 0 && to < row.Length && row[to].IsContinuation)
        {
            row[to].Rune = ' ';
        }

        for (int c = Math.Max(0, from); c < Math.Min(to, row.Length); c++)
        {
            row[c] = blank;
        }

        _wrapPending = false;
    }

    private static TerminalCell[] BlankRow(int columns, uint background)
    {
        var row = new TerminalCell[columns];
        var blank = new TerminalCell { Rune = ' ', Background = background };
        Array.Fill(row, blank);
        return row;
    }

    private static TerminalCell[][] CreateScreen(int columns, int rows)
    {
        var screen = new TerminalCell[rows][];
        for (int r = 0; r < rows; r++)
        {
            screen[r] = BlankRow(columns, TerminalColor.Default);
        }

        return screen;
    }

    private TerminalCell[][] ResizeScreen(TerminalCell[][] screen, int columns, int rows, ref int cursorRow, bool allowHistory)
    {
        int oldRows = screen.Length;
        int dropFromTop = 0;
        if (rows < oldRows)
        {
            int needed = oldRows - rows;
            int lastUsed = Math.Max(cursorRow, Array.FindLastIndex(screen, row => row.Any(c => !c.IsBlank)));
            int removableAtBottom = oldRows - 1 - lastUsed;
            dropFromTop = needed - Math.Min(needed, removableAtBottom);
        }

        var result = new TerminalCell[rows][];
        for (int r = 0; r < rows; r++)
        {
            int source = r + dropFromTop;
            result[r] = source < oldRows ? ResizeRow(screen[source], columns) : BlankRow(columns, TerminalColor.Default);
        }

        for (int r = 0; r < dropFromTop; r++)
        {
            if (allowHistory)
            {
                PushToScrollback(screen[r]);
            }
        }

        cursorRow = Math.Max(0, cursorRow - dropFromTop);
        return result;
    }

    private static TerminalCell[] ResizeRow(TerminalCell[] row, int columns)
    {
        if (row.Length == columns)
        {
            return row;
        }

        TerminalCell[] next = BlankRow(columns, TerminalColor.Default);
        int copy = Math.Min(columns, row.Length);
        Array.Copy(row, next, copy);
        if (copy < row.Length && copy > 0 && row[copy].IsContinuation)
        {
            next[copy - 1].Rune = ' ';
        }

        return next;
    }

    /// <summary>DEC Special Graphics (ESC ( 0) line-drawing characters.</summary>
    private static int MapDecSpecialGraphics(int rune) => rune switch
    {
        '`' => '\u25C6',
        'a' => '\u2592',
        'f' => '\u00B0',
        'g' => '\u00B1',
        'j' => '\u2518',
        'k' => '\u2510',
        'l' => '\u250C',
        'm' => '\u2514',
        'n' => '\u253C',
        'q' => '\u2500',
        't' => '\u251C',
        'u' => '\u2524',
        'v' => '\u2534',
        'w' => '\u252C',
        'x' => '\u2502',
        'y' => '\u2264',
        'z' => '\u2265',
        '~' => '\u00B7',
        _ => rune
    };

    private static readonly (int Start, int End)[] ZeroWidthRanges =
    [
        (0x0300, 0x036F), (0x0483, 0x0489), (0x0591, 0x05BD), (0x0610, 0x061A), (0x064B, 0x065F), (0x0670, 0x0670),
        (0x06D6, 0x06DC), (0x06DF, 0x06E4), (0x0E31, 0x0E31), (0x0E34, 0x0E3A), (0x1AB0, 0x1AFF), (0x1DC0, 0x1DFF),
        (0x200B, 0x200F), (0x20D0, 0x20FF), (0xFE00, 0xFE0F), (0xFE20, 0xFE2F), (0xE0100, 0xE01EF)
    ];

    private static readonly (int Start, int End)[] WideRanges =
    [
        (0x1100, 0x115F), (0x231A, 0x231B), (0x2329, 0x232A), (0x23E9, 0x23EC), (0x23F0, 0x23F0), (0x23F3, 0x23F3),
        (0x25FD, 0x25FE), (0x2614, 0x2615), (0x2648, 0x2653), (0x267F, 0x267F), (0x2693, 0x2693), (0x26A1, 0x26A1),
        (0x26AA, 0x26AB), (0x26BD, 0x26BE), (0x26C4, 0x26C5), (0x26CE, 0x26CE), (0x26D4, 0x26D4), (0x26EA, 0x26EA),
        (0x26F2, 0x26F3), (0x26F5, 0x26F5), (0x26FA, 0x26FA), (0x26FD, 0x26FD), (0x2705, 0x2705), (0x270A, 0x270B),
        (0x2728, 0x2728), (0x274C, 0x274C), (0x274E, 0x274E), (0x2753, 0x2755), (0x2757, 0x2757), (0x2795, 0x2797),
        (0x27B0, 0x27B0), (0x27BF, 0x27BF), (0x2B1B, 0x2B1C), (0x2B50, 0x2B50), (0x2B55, 0x2B55), (0x2E80, 0x303E),
        (0x3041, 0x33FF), (0x3400, 0x4DBF), (0x4E00, 0x9FFF), (0xA000, 0xA4CF), (0xA960, 0xA97F), (0xAC00, 0xD7A3),
        (0xF900, 0xFAFF), (0xFE10, 0xFE19), (0xFE30, 0xFE6F), (0xFF00, 0xFF60), (0xFFE0, 0xFFE6), (0x1F004, 0x1F004),
        (0x1F0CF, 0x1F0CF), (0x1F18E, 0x1F18E), (0x1F191, 0x1F19A), (0x1F200, 0x1F2FF), (0x1F300, 0x1F64F),
        (0x1F680, 0x1F6FF), (0x1F7E0, 0x1F7EB), (0x1F900, 0x1F9FF), (0x1FA70, 0x1FAFF), (0x20000, 0x3FFFD)
    ];

    /// <summary>Cells a character occupies: 0 for combining marks, 2 for East Asian wide and emoji, else 1.</summary>
    public static int RuneWidth(int rune)
    {
        if (rune < 0x0300)
        {
            return 1;
        }

        if (InRanges(rune, ZeroWidthRanges))
        {
            return 0;
        }

        return InRanges(rune, WideRanges) ? 2 : 1;
    }

    private static bool InRanges(int rune, (int Start, int End)[] ranges)
    {
        int lo = 0;
        int hi = ranges.Length - 1;
        while (lo <= hi)
        {
            int mid = (lo + hi) >> 1;
            if (rune < ranges[mid].Start)
            {
                hi = mid - 1;
            }
            else if (rune > ranges[mid].End)
            {
                lo = mid + 1;
            }
            else
            {
                return true;
            }
        }

        return false;
    }
}
