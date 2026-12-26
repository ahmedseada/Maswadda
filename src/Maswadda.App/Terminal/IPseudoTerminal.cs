namespace Maswadda.App.Terminal;

/// <summary>What to start in a terminal tab: the full command line, its folder and extra environment variables.</summary>
public sealed record TerminalLaunchSpec(
    string CommandLine,
    string WorkingDirectory,
    IReadOnlyDictionary<string, string>? Environment = null);

/// <summary>A shell process attached to a pseudo console: raw VT output in, keystrokes out.</summary>
public interface IPseudoTerminal : IDisposable
{
    int ProcessId { get; }

    /// <summary>How many programs live in the terminal, with the shell itself.</summary>
    int ProcessCount => 1;

    /// <summary>Raw VT output bytes (raised on a background thread; the buffer is reused after the call).</summary>
    event Action<byte[], int>? OutputReceived;

    /// <summary>Raised once when the shell exits, with its exit code (background thread).</summary>
    event Action<int>? Exited;

    /// <summary>Starts streaming output and watching for exit; subscribe to the events first.</summary>
    void StartReading();

    void Write(byte[] data);

    void Resize(short columns, short rows);
}

/// <summary>Starts pseudo terminals; replaced by a fake in unit tests.</summary>
public interface IPseudoTerminalFactory
{
    IPseudoTerminal Start(TerminalLaunchSpec spec, short columns, short rows);
}

/// <summary>Starts real Windows pseudo consoles (ConPTY), each in its own kill-on-close job object.</summary>
public sealed class ConPtyTerminalFactory : IPseudoTerminalFactory
{
    public IPseudoTerminal Start(TerminalLaunchSpec spec, short columns, short rows) =>
        Native.PseudoConsoleProcess.Start(spec.CommandLine, spec.WorkingDirectory, columns, rows, spec.Environment);
}
