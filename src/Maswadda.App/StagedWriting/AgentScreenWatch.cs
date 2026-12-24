using Maswadda.App.Terminal;
using Maswadda.Application.ClaudeCode;
using Maswadda.Application.StagedWriting;

namespace Maswadda.App.StagedWriting;

/// <summary>
/// Tells when an agent whose screens Maswadda does not know is ready for text. It has no input box to recognise, so it must
/// have turned paste mode on itself, since it was started, and its screen must have stayed the same for a moment.
/// </summary>
internal sealed class AgentScreenWatch : IDisposable
{
    private readonly TerminalSession _session;
    private readonly string _agent;
    private readonly TimeSpan _settleTime;
    private int _shellPrompts;
    private int _promptsAllowed;
    private int _pasteModeStarts;
    private string _lastScreen = string.Empty;
    private DateTime _lastChange = DateTime.UtcNow;

    public AgentScreenWatch(TerminalSession session, string agent, TimeSpan settleTime)
    {
        _session = session;
        _agent = agent;
        _settleTime = settleTime;
        session.Buffer.WorkingDirectoryReported += OnShellPrompt; // the shell reports its folder with every prompt
    }

    /// <summary>The shell shows its prompt again: whatever is typed now would go to the shell.</summary>
    public bool HasEnded => !_session.IsRunning || Volatile.Read(ref _shellPrompts) > _promptsAllowed;

    /// <summary>Call right before the start command is written: what the shell did until then does not count.</summary>
    public void AgentStarts()
    {
        // A slow shell may still have to draw its first prompt.
        _promptsAllowed = Math.Max(1, Volatile.Read(ref _shellPrompts));
        _pasteModeStarts = _session.Buffer.BracketedPasteModeStarts;
    }

    public ClaudeScreenState Read()
    {
        string screen = _session.Buffer.GetScreenText();
        if (screen != _lastScreen)
        {
            _lastScreen = screen;
            _lastChange = DateTime.UtcNow;
        }

        if (CliAgentScreen.IsNotFound(screen, _agent))
        {
            return ClaudeScreenState.CommandNotFound;
        }

        if (CliAgentScreen.AsksFirst(screen))
        {
            return ClaudeScreenState.TrustPrompt;
        }

        bool takesText = _session.Buffer.BracketedPasteMode && _session.Buffer.BracketedPasteModeStarts > _pasteModeStarts && !HasEnded;
        return takesText && !string.IsNullOrWhiteSpace(screen) && DateTime.UtcNow - _lastChange >= _settleTime
            ? ClaudeScreenState.Ready
            : ClaudeScreenState.Starting;
    }

    public void Dispose() => _session.Buffer.WorkingDirectoryReported -= OnShellPrompt;

    private void OnShellPrompt(string folder) => Interlocked.Increment(ref _shellPrompts);
}
