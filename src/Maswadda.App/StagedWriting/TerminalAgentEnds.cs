using Maswadda.App.Terminal;
using Maswadda.Application.Automation;

namespace Maswadda.App.StagedWriting;

/// <summary>
/// Reports the end of an agent that "Send to Agent" started in a terminal tab. An agent there stays open after its work, and
/// Maswadda cannot see when the work is done. What it knows is the end of the program: the shell shows its prompt again and says
/// with which code, or the tab is closed. Nothing is read from the screen, and silence means nothing.
/// </summary>
public sealed class TerminalAgentEnds(AgentRuns runs, TerminalSessionService terminals)
{
    /// <summary>What the user is told where a hook waits for this end.</summary>
    public const string Note = "An agent in a terminal counts as finished when you close it, for example with /exit. Maswadda can't tell earlier that its work is done.";

    /// <summary>Call it right after the prompt was typed: the agent runs, and nothing was sent yet.</summary>
    public AgentRun Follow(TerminalSession session, Guid padId, string agent, IReadOnlyList<AgentWork> work)
    {
        ArgumentNullException.ThrowIfNull(session);
        AgentRun run = runs.Begin(padId, agent, work);
        _ = new Watch(run, runs, terminals, session);
        return run;
    }

    private sealed class Watch
    {
        private readonly object _gate = new();
        private readonly AgentRun _run;
        private readonly AgentRuns _runs;
        private readonly TerminalSessionService _terminals;
        private readonly TerminalSession _session;
        private bool _isSent;
        private bool _isChanged;
        private bool _isInterrupted;
        private bool _afterBackslash;
        private bool _isOver;

        public Watch(AgentRun run, AgentRuns runs, TerminalSessionService terminals, TerminalSession session)
        {
            (_run, _runs, _terminals, _session) = (run, runs, terminals, session);
            session.Written += OnWritten;
            session.Buffer.PromptShown += OnPrompt;
            session.Reset += OnReset;
            terminals.Changed += OnTerminals;
            terminals.SessionStateChanged += OnSession;
            EndWhenGone();
        }

        private void OnWritten(string data)
        {
            lock (_gate)
            {
                bool afterBackslash = _afterBackslash;
                _afterBackslash = data.EndsWith('\\');
                if (data is "\u0003" or "\u001b[99;5u")
                {
                    _isInterrupted |= _isSent;
                    _isChanged |= !_isSent;
                }
                else if (_isSent || data.StartsWith("\u001b[200~", StringComparison.Ordinal))
                {
                    // Pasted text sends nothing; after the first prompt the conversation is the user's own.
                }
                else if (data.Contains('\r') && data[0] != '\u001b')
                {
                    _isSent = !afterBackslash; // a backslash before Enter is a new line in the box
                }
                else
                {
                    _isChanged |= MayErase(data);
                }
            }
        }

        /// <summary>A key that can take away text from the box, so that Enter may send something else than the typed prompt.</summary>
        private static bool MayErase(string data) =>
            data.Length == 0 ? false
            : data[0] != '\u001b' ? data.Any(c => c == '\u007f' || (char.IsControl(c) && c is not ('\t' or '\n')))
            : data.Length <= 2 && data != "\u001b\r"
              || data.StartsWith("\u001b[3~", StringComparison.Ordinal) || data.StartsWith("\u001b[3;", StringComparison.Ordinal)
              || (data[^1] is 'u' or '_' or '~' && data.StartsWith("\u001b[27", StringComparison.Ordinal) && !data.EndsWith(";13~", StringComparison.Ordinal))
              || (data[^1] == 'u' && !data.StartsWith("\u001b[13;", StringComparison.Ordinal));

        // The shell shows its prompt again: the agent's program is over.
        private void OnPrompt(int? code)
        {
            AgentResult result;
            string why;
            lock (_gate)
            {
                (result, why) = !_isSent ? (AgentResult.Stopped, "It was closed before the prompt was sent.")
                    : _isChanged ? (AgentResult.Unknown, "The prompt was changed in the terminal before it was sent.")
                    : _isInterrupted ? (AgentResult.Unknown, "It was ended with Ctrl+C.")
                    : code switch
                    {
                        null => (AgentResult.Unknown, "This shell does not say how a program ended; PowerShell does."),
                        0 => (AgentResult.Good, "It ended normally in the terminal."),
                        _ => (AgentResult.Failed, $"It ended with code {code}.")
                    };
            }

            End(result, why);
        }

        private void OnReset(object? sender, EventArgs e) => End(AgentResult.Stopped, "Its terminal was started again.");

        private void OnTerminals(object? sender, EventArgs e) => EndWhenGone();

        private void OnSession(object? sender, TerminalSession session) => EndWhenGone();

        private void EndWhenGone()
        {
            if (!_session.IsRunning || !_terminals.Sessions.Contains(_session))
            {
                End(AgentResult.Stopped, "Its terminal was closed.");
            }
        }

        private void End(AgentResult result, string why)
        {
            lock (_gate)
            {
                if (_isOver)
                {
                    return;
                }

                _isOver = true;
            }

            _session.Written -= OnWritten;
            _session.Buffer.PromptShown -= OnPrompt;
            _session.Reset -= OnReset;
            _terminals.Changed -= OnTerminals;
            _terminals.SessionStateChanged -= OnSession;
            _runs.End(_run, result, why);
        }
    }
}
