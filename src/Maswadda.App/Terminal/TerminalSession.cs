using System.IO;
using System.Text;
using System.Windows.Input;
using Maswadda.App.Services;

namespace Maswadda.App.Terminal;

/// <summary>
/// One terminal tab: a shell on a pseudo console whose VT output is parsed into its own
/// <see cref="TerminalScreenBuffer"/> (so switching tabs is instant and keeps scrollback). Tracks the shell's
/// working directory (from OSC 9;9 / OSC 7 reports) and the git branch of that folder.
/// </summary>
public sealed class TerminalSession : IDisposable
{
    private readonly IPseudoTerminalFactory _factory;
    private readonly Func<string, string?> _getEnvironmentVariable;
    private readonly TerminalLaunchSpec? _launch;
    private readonly object _gate = new();
    private IPseudoTerminal? _pty;
    private Decoder _decoder = Encoding.UTF8.GetDecoder();
    private char[] _chars = new char[16 * 1024];
    private List<string>? _typedEarly; // while the shell is being started
    private int _start;
    private bool _disposed;
    private bool _awaitsPrompt; // something was entered, and the shell has not asked for more since
    private int _idleProcesses; // of the shell at its prompt: some have a helper of their own. 0: not known yet

    /// <param name="launch">
    /// A program that is no shell, for example ssh. It starts only by <see cref="Start"/>, never by Enter, and what it reports about
    /// folders is ignored: that comes from another computer.
    /// </param>
    public TerminalSession(
        ShellProfile profile,
        string workingDirectory,
        IPseudoTerminalFactory factory,
        Func<string, string?>? getEnvironmentVariable = null,
        int columns = 120,
        int rows = 30,
        TerminalLaunchSpec? launch = null)
    {
        Profile = profile ?? throw new ArgumentNullException(nameof(profile));
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
        _getEnvironmentVariable = getEnvironmentVariable ?? Environment.GetEnvironmentVariable;
        StartDirectory = workingDirectory;
        WorkingDirectory = workingDirectory;
        Buffer = new TerminalScreenBuffer(columns, rows);
        Buffer.ResponseRequested += OnResponseRequested;
        _launch = launch;
        if (launch is null)
        {
            Buffer.WorkingDirectoryReported += OnWorkingDirectoryReported;
            RefreshGitBranch();
        }
    }

    public Guid Id { get; } = Guid.NewGuid();

    public ShellProfile Profile { get; }

    public TerminalScreenBuffer Buffer { get; }

    /// <summary>The folder the shell was started in (used again on restart).</summary>
    public string StartDirectory { get; }

    /// <summary>The shell's current folder, as last reported by its prompt (or the start folder).</summary>
    public string WorkingDirectory { get; private set; }

    /// <summary>Branch (or short commit) of the git repository containing <see cref="WorkingDirectory"/>; null outside a repo.</summary>
    public string? GitBranch { get; private set; }

    public bool IsRunning { get; private set; }

    public int? ExitCode { get; private set; }

    /// <summary>The user typed or pasted something since it began.</summary>
    public bool WasTypedInto { get; private set; }

    /// <summary>
    /// A program still runs in the shell, or something that it started. A shell that does not report its prompt (WSL) counts as
    /// busy as soon as something was entered.
    /// </summary>
    public bool IsBusy
    {
        get
        {
            lock (_gate)
            {
                return IsRunning && (_awaitsPrompt || (_pty is { } pty && _idleProcesses > 0 && pty.ProcessCount > _idleProcesses));
            }
        }
    }

    /// <summary>Tab caption: shell name and current folder, e.g. "PowerShell · Maswadda".</summary>
    public string Caption => Profile.ShortName + " · " + TerminalPaths.LeafName(WorkingDirectory);

    /// <summary>Raised on the reader thread after new output was parsed into <see cref="Buffer"/>.</summary>
    public event EventHandler? OutputReceived;

    /// <summary>Raised (any thread) when running state, folder or branch changes.</summary>
    public event EventHandler? StateChanged;

    /// <summary>Raised with what the user typed or pasted, before it goes to the shell.</summary>
    public event Action<string>? Written;

    /// <summary>Raised (UI thread) when the screen was wiped for a restart.</summary>
    public event EventHandler? Reset;

    /// <summary>Starts the shell. That can take long, so after a moment it goes on in the background; what is typed until then waits for it.</summary>
    public void Start()
    {
        int start;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            start = ++_start;
            IsRunning = true;
            ExitCode = null;
            _typedEarly = [];
            _awaitsPrompt = false;
            _idleProcesses = 0;
        }

        QuickDisk.RunQuickly(() => StartShell(start));
    }

    private void StartShell(int start)
    {
        IPseudoTerminal? pty = null;
        try
        {
            (int columns, int rows) = (Buffer.Columns, Buffer.Rows);
            TerminalLaunchSpec spec = _launch ?? ShellLaunchBuilder.Build(Profile, StartDirectory, _getEnvironmentVariable);
            pty = _factory.Start(spec, (short)Math.Min(columns, short.MaxValue), (short)Math.Min(rows, short.MaxValue));
            IPseudoTerminal started = pty;
            started.OutputReceived += (bytes, count) => OnPtyOutput(started, bytes, count);
            started.Exited += code => OnPtyExited(started, code);

            lock (_gate)
            {
                if (_disposed || start != _start)
                {
                    started.Dispose();
                    return;
                }

                _pty = started;
                _decoder = Encoding.UTF8.GetDecoder();
                foreach (string data in _typedEarly ?? [])
                {
                    started.Write(Encoding.UTF8.GetBytes(data));
                }

                _typedEarly = null;
            }

            if (columns != Buffer.Columns || rows != Buffer.Rows)
            {
                ResizeShell(started, Buffer.Columns, Buffer.Rows);
            }

            started.StartReading();
        }
        catch (Exception ex)
        {
            pty?.Dispose();
            lock (_gate)
            {
                if (_disposed || start != _start)
                {
                    return;
                }

                _pty = null;
                _typedEarly = null;
                IsRunning = false;
            }

            Buffer.Feed($"\x1b[31mCould not start {Profile.DisplayName}: {ex.Message}\x1b[0m\r\n");
            string? hint = Profile.Kind switch
            {
                TerminalShellKind.GitBash => "Install Git for Windows to use Git Bash.",
                TerminalShellKind.Wsl => "Enable the Windows Subsystem for Linux and install a distribution (wsl --install).",
                _ => null
            };
            if (hint is not null && _launch is null)
            {
                Buffer.Feed($"\x1b[33m{hint}\x1b[0m\r\n");
            }

            if (_launch is null)
            {
                Buffer.Feed("\x1b[90m[Press Enter to try again]\x1b[0m\r\n");
            }

            OutputReceived?.Invoke(this, EventArgs.Empty);
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnPtyOutput(IPseudoTerminal source, byte[] bytes, int count)
    {
        string text;
        lock (_gate)
        {
            if (!ReferenceEquals(source, _pty))
            {
                return; // late output of a shell that was restarted or closed
            }

            int needed = _decoder.GetCharCount(bytes, 0, count);
            if (needed > _chars.Length)
            {
                _chars = new char[needed];
            }

            int n = _decoder.GetChars(bytes, 0, count, _chars, 0);
            if (n == 0)
            {
                return;
            }

            text = new string(_chars, 0, n);
        }

        Buffer.Feed(text);
        OutputReceived?.Invoke(this, EventArgs.Empty);
    }

    private void OnPtyExited(IPseudoTerminal source, int code)
    {
        lock (_gate)
        {
            if (!ReferenceEquals(source, _pty))
            {
                return;
            }

            IsRunning = false;
            ExitCode = code;
        }

        Buffer.EndProgram();
        Buffer.Feed($"\r\n\x1b[90m[{(_launch is null ? $"Process exited with code {code}. Press Enter to restart" : "Ended")}]\x1b[0m\r\n");
        OutputReceived?.Invoke(this, EventArgs.Empty);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnResponseRequested(string response)
    {
        IPseudoTerminal? pty;
        lock (_gate)
        {
            pty = IsRunning ? _pty : null;
        }

        pty?.Write(Encoding.UTF8.GetBytes(response));
    }

    private void OnWorkingDirectoryReported(string raw)
    {
        lock (_gate)
        {
            _awaitsPrompt = false;
            int processes = _pty?.ProcessCount ?? 0;
            _idleProcesses = _idleProcesses == 0 ? processes : Math.Min(_idleProcesses, processes);
        }

        string? directory = TerminalPaths.NormalizeReportedDirectory(raw);
        if (directory is null || TerminalPaths.IsOtherComputer(directory, StartDirectory))
        {
            return;
        }

        bool exists;
        try
        {
            exists = Directory.Exists(directory);
        }
        catch
        {
            exists = false;
        }

        if (!exists)
        {
            return;
        }

        bool changed = !string.Equals(directory, WorkingDirectory, StringComparison.OrdinalIgnoreCase);
        WorkingDirectory = directory;

        // Each prompt re-reads HEAD, so a checkout in the same folder updates the badge too.
        changed |= UpdateGitBranch();
        if (changed)
        {
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Re-reads the git branch of the current folder; raises <see cref="StateChanged"/> when it changed.</summary>
    public void RefreshGitBranch() => QuickDisk.RunQuickly(() =>
    {
        if (UpdateGitBranch())
        {
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
    });

    private bool UpdateGitBranch()
    {
        string folder = WorkingDirectory;
        string? branch = GitBranchResolver.TryGetBranch(folder);
        if (folder != WorkingDirectory || string.Equals(branch, GitBranch, StringComparison.Ordinal))
        {
            return false;
        }

        GitBranch = branch;
        return true;
    }

    /// <summary>Sends keystrokes or pasted text to the shell. Enter on an ended shell starts a new one, but never a program of a card (its launch).</summary>
    public void Write(string data)
    {
        if (string.IsNullOrEmpty(data))
        {
            return;
        }

        Written?.Invoke(data);
        IPseudoTerminal? pty;
        bool running;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _awaitsPrompt |= data.Contains('\r');
            WasTypedInto = true;
            if (IsRunning && _typedEarly is not null)
            {
                _typedEarly.Add(data);
                return;
            }

            pty = _pty;
            running = IsRunning;
        }

        if (!running)
        {
            if (data.Contains('\r') && _launch is null)
            {
                Restart();
            }

            return;
        }

        pty?.Write(Encoding.UTF8.GetBytes(data));
    }

    /// <summary>Pastes text: normalizes line breaks and wraps it in bracketed-paste markers when the program asked for them.</summary>
    public void Paste(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        string normalized = text.Replace("\r\n", "\r").Replace('\n', '\r');
        Write(Buffer.BracketedPasteMode ? "\x1b[200~" + normalized + "\x1b[201~" : normalized);
    }

    public void Resize(int columns, int rows)
    {
        if (columns <= 0 || rows <= 0)
        {
            return;
        }

        if (columns == Buffer.Columns && rows == Buffer.Rows)
        {
            return;
        }

        Buffer.Resize(columns, rows);
        IPseudoTerminal? pty;
        lock (_gate)
        {
            pty = _pty;
        }

        if (pty is not null)
        {
            ResizeShell(pty, columns, rows);
        }
    }

    private static void ResizeShell(IPseudoTerminal pty, int columns, int rows)
    {
        try
        {
            pty.Resize((short)Math.Min(columns, short.MaxValue), (short)Math.Min(rows, short.MaxValue));
        }
        catch
        {
            // The shell is ending.
        }
    }

    /// <summary>Clears the screen and scrollback, then asks the shell to redraw its prompt at the top.</summary>
    public void Clear()
    {
        Buffer.Clear();
        OutputReceived?.Invoke(this, EventArgs.Empty);
        if (!IsRunning)
        {
            return;
        }

        // Shells repaint via ConPTY; asking them keeps ConPTY's idea of the cursor in sync with ours.
        switch (Profile.Kind)
        {
            case TerminalShellKind.Cmd:
                Write(TerminalKeyEncoder.Encode(Key.Escape, ModifierKeys.None, Buffer.KeyModes) + "cls\r");
                break;
            default:
                Write("\x0c");
                break;
        }
    }

    public void Restart()
    {
        Kill();
        Buffer.EndProgram();
        Buffer.Clear();
        Reset?.Invoke(this, EventArgs.Empty);
        Start();
    }

    public void Kill()
    {
        IPseudoTerminal? pty;
        lock (_gate)
        {
            pty = _pty;
            _pty = null;
            _typedEarly = null;
            _start++; // a shell that is still being started is not wanted any more
            IsRunning = false;
        }

        try
        {
            pty?.Dispose();
        }
        catch
        {
            // Already gone.
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        Buffer.WorkingDirectoryReported -= OnWorkingDirectoryReported;
        Buffer.ResponseRequested -= OnResponseRequested;
        Kill();
    }
}
