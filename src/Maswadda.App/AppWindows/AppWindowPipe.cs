using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Maswadda.App.AppWindows;

/// <summary>
/// A second start of Maswadda (a shortcut of a card or pad) hands its wish to the Maswadda that runs already, and ends. Only
/// programs of the same Windows user reach the pipe, and they can only name an existing card or pad, or ask for the full window.
/// </summary>
public static class AppWindowPipe
{
    /// <summary>Asks for the full window instead of a card or pad.</summary>
    public const string FullWindow = "full";

    private const byte Yes = (byte)'y';
    private const byte No = (byte)'n';
    private const byte End = (byte)'\n';

    /// <summary>
    /// Marks this start as the one that runs for <paramref name="dataDirectory"/>. Null when another one runs or starts now. Keep
    /// it until the program ends.
    /// </summary>
    public static EventWaitHandle? TryBeFirst(string dataDirectory)
    {
        try
        {
            var mark = new EventWaitHandle(false, EventResetMode.ManualReset, @"Local\" + NameFor("Running", dataDirectory), out bool isFirst);
            if (isFirst)
            {
                return mark;
            }

            mark.Dispose();
        }
        catch (UnauthorizedAccessException)
        {
            // An exported app that runs as administrator has it, and this start is an ordinary one.
        }

        return null;
    }

    /// <summary>Hands the wish over; false when nobody took it before <paramref name="patience"/> was over.</summary>
    public static async Task<bool> HandOverAsync(AppTarget? target, string dataDirectory, TimeSpan patience, CancellationToken ct = default)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(patience);
        while (true)
        {
            try
            {
                await using var pipe = new NamedPipeClientStream(".", NameFor("App", dataDirectory), PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.ConnectAsync(limit.Token);

                // Windows lets a program come to the front only when the one the user just started allows it.
                if (GetNamedPipeServerProcessId(pipe.SafePipeHandle, out uint server))
                {
                    _ = AllowSetForegroundWindow(server);
                }

                await pipe.WriteAsync(Encoding.ASCII.GetBytes((target?.ToString() ?? FullWindow) + "\n"), limit.Token);
                byte[] answer = new byte[1];
                return await pipe.ReadAsync(answer, limit.Token) == 1 && answer[0] == Yes;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                return false; // somebody else's pipe
            }
            catch (IOException)
            {
                try
                {
                    await Task.Delay(100, limit.Token);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    return false;
                }
            }
        }
    }

    /// <summary>Answers other starts until <paramref name="ct"/>. <paramref name="open"/> gets null for the full window and says whether it was done.</summary>
    public static async Task ListenAsync(string dataDirectory, Func<AppTarget?, Task<bool>> open, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(open);
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await using var pipe = new NamedPipeServerStream(NameFor("App", dataDirectory), PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, 256, 256);
                await pipe.WaitForConnectionAsync(ct).ConfigureAwait(false);
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
                limit.CancelAfter(TimeSpan.FromSeconds(5));
                Wish? wish = await ReadAsync(pipe, limit.Token).ConfigureAwait(false);
                limit.CancelAfter(Timeout.InfiniteTimeSpan);
                bool done = wish is not null && await open(wish.Target).ConfigureAwait(false);
                limit.CancelAfter(TimeSpan.FromSeconds(5)); // opening may have taken its time
                await pipe.WriteAsync(new[] { done ? Yes : No }, limit.Token).ConfigureAwait(false);
                await pipe.FlushAsync(limit.Token).ConfigureAwait(false);
                byte[] rest = new byte[256];
                while (await pipe.ReadAsync(rest, limit.Token).ConfigureAwait(false) > 0)
                {
                    // Until the other side has the answer and goes; whatever else it says is not looked at.
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or UnauthorizedAccessException)
            {
                // Another copy of Maswadda has the pipe, or the sender went away or said nothing.
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(1), ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }
    }

    /// <summary>One line, no longer than a target; null for anything else.</summary>
    private static async Task<Wish?> ReadAsync(Stream pipe, CancellationToken ct)
    {
        byte[] bytes = new byte[AppTarget.MaxLength + 1];
        int length = 0;
        while (length < bytes.Length)
        {
            int read = await pipe.ReadAsync(bytes.AsMemory(length), ct).ConfigureAwait(false);
            length += read;
            if (read == 0 || bytes[length - 1] == End)
            {
                break;
            }
        }

        if (length == 0 || bytes[length - 1] != End)
        {
            return null;
        }

        string line = Encoding.ASCII.GetString(bytes, 0, length - 1);
        return line == FullWindow ? new Wish(null) : AppTarget.Parse(line) is { } target ? new Wish(target) : null;
    }

    /// <summary>One per data folder, so that a copy started for a test does not answer for the real one.</summary>
    public static string NameFor(string use, string dataDirectory) =>
        $"Maswadda.{use}." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.TrimEndingDirectorySeparator(Path.GetFullPath(dataDirectory)).ToUpperInvariant())))[..16];

    private sealed record Wish(AppTarget? Target);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint process);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(uint process);
}
