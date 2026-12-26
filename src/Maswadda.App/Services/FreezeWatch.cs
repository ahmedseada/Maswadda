using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Extensions.Logging;

namespace Maswadda.App.Services;

/// <summary>
/// Notices when the window does not answer: a thread of its own asks the window's thread for a sign ten times a second. When
/// the sign takes longer than <see cref="Limit"/>, one warning goes to the log once the window answers again: how long it took
/// and what the user did last (see <see cref="LastUserAction"/>). Nothing is shown.
/// </summary>
/// <remarks>
/// There is no stack in the warning: reading another thread's stack means stopping that thread, and it could hold a lock that
/// the reader needs.
/// </remarks>
public sealed class FreezeWatch : IDisposable
{
    public static readonly TimeSpan Limit = TimeSpan.FromMilliseconds(250);

    private static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(100);

    // The watch waits for the sign in short steps. A step that takes this much longer means that the whole app stood still
    // (sleep, hibernation, a stopped virtual machine), not the window.
    private const long StoodStillMs = 1_000;

    private readonly Dispatcher _window;
    private readonly ILogger _logger;
    private readonly Func<bool> _isDebugged;
    private readonly AutoResetEvent _answered = new(false);
    private readonly ManualResetEventSlim _stopped = new();
    private readonly Thread _thread;
    private readonly InputManager? _input;

    /// <summary>Call on the window's thread.</summary>
    public FreezeWatch(Dispatcher window, ILogger logger, Func<bool>? isDebugged = null)
    {
        _window = window;
        _logger = logger;
        _isDebugged = isDebugged ?? (() => Debugger.IsAttached);
        if (window.CheckAccess())
        {
            _input = InputManager.Current;
            _input.PreProcessInput += OnInput;
        }

        _thread = new Thread(Watch) { IsBackground = true, Name = "Freeze watch", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    private void Watch()
    {
        Action answer = () => _answered.Set();
        while (!_stopped.Wait(Pause))
        {
            if (_window.HasShutdownStarted)
            {
                return;
            }

            long asked = Awake();
            long since = Environment.TickCount64;
            _ = _window.InvokeAsync(answer, DispatcherPriority.Input);
            bool counts = !_isDebugged();
            for (long step = asked; !_answered.WaitOne(Pause); step = Awake())
            {
                if (_stopped.IsSet || _window.HasShutdownStarted)
                {
                    return;
                }

                counts &= Awake() - step < StoodStillMs && !_isDebugged();
            }

            long took = Awake() - asked;
            if (counts && took > Limit.TotalMilliseconds)
            {
                _logger.LogWarning("The window did not answer for {Milliseconds} ms ({Doing}).", took, LastUserAction.Describe(since));
            }
        }
    }

    // Mouse moves say nothing about what the user wanted, and there are hundreds a second.
    private static void OnInput(object sender, PreProcessInputEventArgs e)
    {
        if (e.StagingItem.Input.RoutedEvent is { } kind && (kind == Keyboard.PreviewKeyDownEvent || kind == Mouse.PreviewMouseDownEvent
            || kind == Mouse.PreviewMouseUpEvent || kind == Mouse.PreviewMouseWheelEvent || kind == TextCompositionManager.PreviewTextInputEvent))
        {
            LastUserAction.NoteInput(kind.Name);
        }
    }

    /// <summary>Milliseconds that the computer was awake: time asleep does not count.</summary>
    private static long Awake() => QueryUnbiasedInterruptTime(out ulong time) ? (long)(time / 10_000) : Environment.TickCount64;

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryUnbiasedInterruptTime(out ulong unbiasedTime);

    public void Dispose()
    {
        if (_stopped.IsSet)
        {
            return;
        }

        _stopped.Set();
        if (_input is not null)
        {
            _input.PreProcessInput -= OnInput;
        }
    }
}
