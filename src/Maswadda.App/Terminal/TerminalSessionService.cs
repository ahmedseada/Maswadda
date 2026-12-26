using System.IO;
using Maswadda.App.Services;

namespace Maswadda.App.Terminal;

/// <summary>
/// Owns the integrated terminal's tabs and panel state (open, maximized, height). Tab and panel operations are
/// called from the UI thread; session output and state events arrive on background threads. Disposing it (DI
/// singleton, on app exit) ends every shell and everything they started.
/// </summary>
public sealed class TerminalSessionService : IDisposable
{
    private readonly ShellProfileCatalog _catalog;
    private readonly IPseudoTerminalFactory _factory;
    private readonly Func<string, string?> _getEnvironmentVariable;
    private readonly List<TerminalSession> _sessions = [];
    private bool _disposed;

    public TerminalSessionService(
        ShellProfileCatalog catalog,
        IPseudoTerminalFactory factory,
        Func<string, string?>? getEnvironmentVariable = null)
    {
        _catalog = catalog;
        _factory = factory;
        _getEnvironmentVariable = getEnvironmentVariable ?? Environment.GetEnvironmentVariable;
    }

    public IReadOnlyList<ShellProfile> Profiles => _catalog.Profiles;

    public ShellProfile? DefaultProfile => _catalog.DefaultProfile;

    public IReadOnlyList<TerminalSession> Sessions => _sessions.ToArray();

    public TerminalSession? ActiveSession { get; private set; }

    public bool IsPanelOpen { get; private set; }

    public bool IsMaximized { get; private set; }

    /// <summary>Panel height in DIPs when not maximized (kept when the splitter is dragged).</summary>
    public double PanelHeight { get; set; } = 280;

    /// <summary>Grid size new shells start with (the view's current size, so nothing reflows at startup).</summary>
    public (int Columns, int Rows) DefaultGridSize { get; set; } = (120, 30);

    /// <summary>The open pad's project folder while it exists: new terminals start there when no folder is asked for.</summary>
    public Func<string?>? DefaultFolder { get; set; }

    /// <summary>The folder of a tab opened from the panel's "+": the pad's project folder, else the active tab's folder.</summary>
    public string? NewTabFolder => DefaultFolder?.Invoke() ?? ActiveSession?.WorkingDirectory;

    /// <summary>Raised (UI thread) when tabs, the active tab or the panel state change.</summary>
    public event EventHandler? Changed;

    /// <summary>Raised (any thread) when a session's running state, folder or branch changes.</summary>
    public event EventHandler<TerminalSession>? SessionStateChanged;

    /// <summary>Opens a new tab and shows the panel. Without a shell it uses the default one; without a folder, the pad's project folder, else the user's home folder.</summary>
    public TerminalSession? CreateSession(ShellProfile? profile = null, string? workingDirectory = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        profile ??= DefaultProfile;
        if (profile is null)
        {
            return null;
        }

        var session = new TerminalSession(
            profile,
            ResolveWorkingDirectory(string.IsNullOrWhiteSpace(workingDirectory) ? DefaultFolder?.Invoke() : workingDirectory),
            _factory,
            _getEnvironmentVariable,
            Math.Max(20, DefaultGridSize.Columns),
            Math.Max(3, DefaultGridSize.Rows));
        session.StateChanged += OnSessionStateChanged;
        _sessions.Add(session);
        ActiveSession = session;
        IsPanelOpen = true;
        session.Start();
        RaiseChanged();
        return session;
    }

    /// <summary>Opens a new tab in a folder (a file path opens its containing folder).</summary>
    public TerminalSession? OpenAtFolder(string? path, ShellProfile? profile = null) =>
        CreateSession(profile, path);

    public void Activate(TerminalSession session)
    {
        if (!_sessions.Contains(session))
        {
            return;
        }

        bool changed = !ReferenceEquals(ActiveSession, session) || !IsPanelOpen;
        ActiveSession = session;
        IsPanelOpen = true;
        session.RefreshGitBranch();
        if (changed)
        {
            RaiseChanged();
        }
    }

    /// <summary>Closes a tab and ends its shell (and everything it started). Closing the last tab hides the panel.</summary>
    public void Close(TerminalSession session)
    {
        int index = _sessions.IndexOf(session);
        if (index < 0)
        {
            return;
        }

        session.StateChanged -= OnSessionStateChanged;
        session.Dispose();
        _sessions.RemoveAt(index);

        if (ReferenceEquals(ActiveSession, session))
        {
            ActiveSession = _sessions.Count == 0 ? null : _sessions[Math.Min(index, _sessions.Count - 1)];
        }

        if (_sessions.Count == 0)
        {
            IsPanelOpen = false;
            IsMaximized = false;
        }

        RaiseChanged();
    }

    /// <summary>Shows or hides the panel; showing it with no tabs opens the default shell.</summary>
    public void TogglePanel()
    {
        if (IsPanelOpen)
        {
            HidePanel();
        }
        else
        {
            OpenPanel();
        }
    }

    public void OpenPanel()
    {
        if (_sessions.Count == 0)
        {
            CreateSession();
            return;
        }

        if (!IsPanelOpen)
        {
            IsPanelOpen = true;
            ActiveSession ??= _sessions[^1];
            ActiveSession.RefreshGitBranch();
            RaiseChanged();
        }
    }

    public void HidePanel()
    {
        if (IsPanelOpen)
        {
            IsPanelOpen = false;
            RaiseChanged();
        }
    }

    public void ToggleMaximize()
    {
        IsMaximized = !IsMaximized;
        IsPanelOpen = IsPanelOpen || _sessions.Count > 0;
        RaiseChanged();
    }

    /// <summary>Closes every tab (window closing).</summary>
    public void CloseAll()
    {
        foreach (TerminalSession session in _sessions.ToArray())
        {
            session.StateChanged -= OnSessionStateChanged;
            session.Dispose();
        }

        bool hadSessions = _sessions.Count > 0;
        _sessions.Clear();
        ActiveSession = null;
        IsPanelOpen = false;
        IsMaximized = false;
        if (hadSessions)
        {
            RaiseChanged();
        }
    }

    /// <summary>
    /// The folder a new tab starts in: the folder itself, the containing folder of a file, or the user's home
    /// folder when the path is empty or missing.
    /// </summary>
    public static string ResolveWorkingDirectory(string? path)
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrWhiteSpace(path))
        {
            return home;
        }

        try
        {
            string trimmed = path.Trim().Trim('"');
            if (QuickDisk.FolderExists(trimmed))
            {
                return Path.GetFullPath(trimmed);
            }

            if (QuickDisk.FileExists(trimmed) && Path.GetDirectoryName(Path.GetFullPath(trimmed)) is { } parent)
            {
                return parent;
            }
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException or UnauthorizedAccessException)
        {
            // Unusable path: fall back to home.
        }

        return home;
    }

    private void OnSessionStateChanged(object? sender, EventArgs e)
    {
        if (sender is TerminalSession session)
        {
            SessionStateChanged?.Invoke(this, session);
        }
    }

    private void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        foreach (TerminalSession session in _sessions)
        {
            session.StateChanged -= OnSessionStateChanged;
            session.Dispose();
        }

        _sessions.Clear();
        ActiveSession = null;
    }
}
