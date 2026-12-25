using System.Diagnostics;
using System.Runtime.InteropServices;
using Maswadda.Application.Outlook;
using Microsoft.Extensions.Logging;

namespace Maswadda.Infrastructure.Outlook;

/// <summary>Where the program object of classic Outlook comes from; tests put plain objects here, so Outlook is never touched.</summary>
public interface IOutlookProgram
{
    bool IsInstalled { get; }

    bool IsRunning { get; }

    /// <summary>The <c>Outlook.Application</c> object. It joins a running Outlook, or starts one.</summary>
    object Connect();
}

/// <summary>Classic Outlook through its registered COM class. The new Outlook app does not register one.</summary>
public sealed class ClassicOutlookProgram : IOutlookProgram
{
    private const string ProgramId = "Outlook.Application";

    public bool IsInstalled => OperatingSystem.IsWindows() && Type.GetTypeFromProgID(ProgramId) is not null;

    public bool IsRunning
    {
        get
        {
            Process[] processes = Process.GetProcessesByName("OUTLOOK");
            foreach (Process process in processes)
            {
                process.Dispose();
            }

            return processes.Length > 0;
        }
    }

    public object Connect() =>
        OperatingSystem.IsWindows() && Type.GetTypeFromProgID(ProgramId) is { } type && Activator.CreateInstance(type) is { } program
            ? program
            : throw new COMException("Outlook is not registered.", unchecked((int)0x80040154));
}

/// <summary>
/// The one way into classic Outlook. Each call runs on its own thread of the kind Outlook needs, one at a time, with a
/// time limit, and lets go of every Outlook object at the end. The log gets the kind of failure and never any content.
/// </summary>
public sealed class OutlookSession
{
    private const int ServerRejected = unchecked((int)0x80010001);
    private const int ServerRetryLater = unchecked((int)0x8001010A);
    private const int Aborted = unchecked((int)0x80004004);
    private const int AccessDenied = unchecked((int)0x80070005);
    private const int NotRegistered = unchecked((int)0x80040154);
    private const int MapiLogonFailed = unchecked((int)0x80040111);
    private const int MapiNotFound = unchecked((int)0x8004010F);
    private const int Attempts = 5;
    private static readonly TimeSpan DefaultTurn = TimeSpan.FromSeconds(10);

    private readonly IOutlookProgram _program;
    private readonly ILogger<OutlookSession> _logger;
    private readonly SemaphoreSlim _turns = new(1, 1);
    private readonly TimeSpan _turn;

    /// <param name="turn">How long a call waits for the one before it, so several cards can ask at the same moment.</param>
    public OutlookSession(IOutlookProgram program, ILogger<OutlookSession> logger, TimeSpan? turn = null)
    {
        _turn = turn ?? DefaultTurn;
        _program = program ?? throw new ArgumentNullException(nameof(program));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>Runs <paramref name="work"/> with Outlook's program object.</summary>
    /// <param name="mayStart">False leaves a closed Outlook closed.</param>
    /// <param name="work">Gets the program object, the scope that lets go of what it opens, and whether this call started Outlook.</param>
    public async Task<OutlookResult<T>> RunAsync<T>(bool mayStart, TimeSpan limit, Func<dynamic, OutlookScope, bool, T> work, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        ct.ThrowIfCancellationRequested();
        if (!_program.IsInstalled)
        {
            return new OutlookResult<T>(OutlookState.NotInstalled);
        }

        if (!await _turns.WaitAsync(_turn, ct).ConfigureAwait(false))
        {
            return new OutlookResult<T>(OutlookState.Busy);
        }

        var done = new TaskCompletionSource<OutlookResult<T>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            OutlookResult<T> result;
            try
            {
                result = Run(mayStart, work);
            }
            catch (Exception ex)
            {
                OutlookState state = StateOf(ex);
                _logger.LogWarning("Outlook call ended with {State} ({Kind}, 0x{Code:X8}).", state, ex.GetType().Name, ex.HResult);
                result = new OutlookResult<T>(state);
            }
            finally
            {
                // After a time limit the thread may still wait for Outlook; only its end lets the next call in.
                _turns.Release();
            }

            done.TrySetResult(result);
        })
        { IsBackground = true, Name = "Outlook" };
        if (OperatingSystem.IsWindows())
        {
            thread.SetApartmentState(ApartmentState.STA);
        }

        thread.Start();
        try
        {
            return await done.Task.WaitAsync(limit, ct).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            _logger.LogWarning("Outlook did not answer within {Seconds} s.", limit.TotalSeconds);
            return new OutlookResult<T>(OutlookState.TimedOut);
        }
    }

    private OutlookResult<T> Run<T>(bool mayStart, Func<dynamic, OutlookScope, bool, T> work)
    {
        bool running = _program.IsRunning;
        if (!running && !mayStart)
        {
            return new OutlookResult<T>(OutlookState.NotRunning);
        }

        for (int attempt = 1; ; attempt++)
        {
            using var scope = new OutlookScope();
            try
            {
                return new OutlookResult<T>(OutlookState.Ok, work(scope.Keep(_program.Connect()), scope, !running));
            }
            catch (COMException ex) when (IsBusy(ex) && attempt < Attempts)
            {
                Thread.Sleep(200 * attempt);
            }
        }
    }

    /// <summary>The user or a policy said no to Outlook's security question.</summary>
    internal static bool IsRefusal(COMException ex) => ex.HResult is Aborted or AccessDenied;

    internal static bool IsBusy(COMException ex) => ex.HResult is ServerRejected or ServerRetryLater;

    private static OutlookState StateOf(Exception ex) => ex switch
    {
        UnauthorizedAccessException or OperationCanceledException => OutlookState.Refused,
        COMException com when IsRefusal(com) => OutlookState.Refused,
        KeyNotFoundException => OutlookState.NotFound,
        COMException { HResult: NotRegistered } => OutlookState.NotInstalled,
        COMException { HResult: MapiLogonFailed or MapiNotFound } => OutlookState.NoProfile,
        _ => OutlookState.Failed
    };
}

/// <summary>Remembers the Outlook objects of one call and lets go of them in reverse order.</summary>
public sealed class OutlookScope : IDisposable
{
    private readonly Stack<object> _objects = new();

    public dynamic Keep(object value)
    {
        _objects.Push(value);
        return value;
    }

    public static void Release(object? value)
    {
        if (OperatingSystem.IsWindows() && value is not null && Marshal.IsComObject(value))
        {
            Marshal.ReleaseComObject(value);
        }
    }

    public void Dispose()
    {
        while (_objects.TryPop(out object? value))
        {
            Release(value);
        }
    }
}
