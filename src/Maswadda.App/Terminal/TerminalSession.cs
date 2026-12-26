using System.IO;
using System.Text;
using System.Windows.Input;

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
    private readonly object _gate = new();
    private IPseudoTerminal? _pty;
    private Decoder _decoder = Encoding.UTF8.GetDecoder();
    private char[] _chars = new char[16 * 1024];
    private bool _disposed;

    public TerminalSession(
        ShellProfile profile,
        string workingDirectory,
        IPseudoTerminalFactory factory,
        Func<string, string?>? getEnvironmentVariable = null,
        int columns = 120,
        int rows = 30)
    {
        Profile = profile ?? throw new ArgumentNullException(nameof(profile));
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
        _getEnvironmentVariable = getEnvironmentVariable ?? Environment.GetEnvironmentVariable;
        StartDirectory = workingDirectory;
        WorkingDirectory = workingDirectory;
        GitBranch = GitBranchResolver.TryGetBranch(workingDirectory);
        Buffer = new TerminalScreenBuffer(columns, rows);
        Buffer.WorkingDirectoryReported += OnWorkingDirectoryReported;
        Buffer.ResponseRequested += OnResponseRequested;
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

    /// <summary>Tab caption: shell name and current folder, e.g. "PowerShell · Maswadda".</summary>
    public string Caption => Profile.ShortName + " · " + TerminalPaths.LeafName(WorkingDirectory);

    /// <summary>Raised on the reader thread after new output was parsed into <see cref="Buffer"/>.</summary>
    public event EventHandler? OutputReceived;

    /// <summary>Raised (any thread) when running state, folder or branch changes.</summary>
    public event EventHandler? StateChanged;

    /// <summary>Raised (UI thread) when the screen was wiped for a restart.</summary>
    public event EventHandler? Reset;

    public void Start()
    {
        IPseudoTerminal? pty = null;
        try
        {
            TerminalLaunchSpec spec = ShellLaunchBuilder.Build(Profile, StartDirectory, _getEnvironmentVariable);
            pty = _factory.Start(spec, (short)Math.Min(Buffer.Columns, short.MaxValue), (short)Math.Min(Buffer.Rows, short.MaxValue));
            IPseudoTerminal started = pty;

            lock (_gate)
            {
                if (_disposed)
                {
                    started.Dispose();
                    return;
                }

                _pty = started;
                _decoder = Encoding.UTF8.GetDecoder();
                IsRunning = true;
                ExitCode = null;
            }

            started.OutputReceived += (bytes, count) => OnPtyOutput(started, bytes, count);
            started.Exited += code => OnPtyExited(started, code);
            started.StartReading();
        }
        catch (Exception ex)
        {
            pty?.Dispose();
            Buffer.Feed($"\x1b[31mCould not start {Profile.DisplayName}: {ex.Message}\x1b[0m\r\n");
            string? hint = Profile.Kind switch
            {
                TerminalShellKind.GitBash => "Install Git for Windows to use Git Bash.",
                TerminalShellKind.Wsl => "Enable the Windows Subsystem for Linux and install a distribution (wsl --install).",
                _ => null
            };
            if (hint is not null)
            {
                Buffer.Feed($"\x1b[33m{hint}\x1b[0m\r\n");
            }

            Buffer.Feed("\x1b[90m[Press Enter to try again]\x1b[0m\r\n");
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
        Buffer.Feed($"\r\n\x1b[90m[Process exited with code {code}. Press Enter to restart]\x1b[0m\r\n");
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
        string? directory = TerminalPaths.NormalizeReportedDirectory(raw);
        if (directory is null)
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
    public void RefreshGitBranch()
    {
        if (UpdateGitBranch())
        {
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private bool UpdateGitBranch()
    {
        string? branch = GitBranchResolver.TryGetBranch(WorkingDirectory);
        if (string.Equals(branch, GitBranch, StringComparison.Ordinal))
        {
            return false;
        }

        GitBranch = branch;
        return true;
    }

    /// <summary>Sends keystrokes or pasted text to the shell. Enter on an ended shell starts a new one.</summary>
    public void Write(string data)
    {
        if (string.IsNullOrEmpty(data))
        {
            return;
        }

        IPseudoTerminal? pty;
        bool running;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            pty = _pty;
            running = IsRunning;
        }

        if (!running)
        {
            if (data.Contains('\r'))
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

        try
        {
            pty?.Resize((short)Math.Min(columns, short.MaxValue), (short)Math.Min(rows, short.MaxValue));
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
