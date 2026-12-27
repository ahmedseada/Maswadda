using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Maswadda.Tests.LoadTests;

/// <summary>A small web server on a free port of this computer. It counts requests, how many it had at the same time, and connections that are still open.</summary>
internal sealed class LoadSite : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _closing = new();
    private readonly Func<int, string, CancellationToken, Task<string>> _answer;
    private int _requests, _now, _most, _open;

    /// <param name="answer">Gets the number of the request and its first line, and gives the whole answer; see <see cref="Ok"/>.</param>
    public LoadSite(Func<int, string, CancellationToken, Task<string>> answer)
    {
        _answer = answer;
        _listener.Start();
        _ = Task.Run(ListenAsync); // never on the window's thread, whose pauses some tests measure
    }

    public LoadSite()
        : this((_, _, _) => Task.FromResult(Ok()))
    {
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public string Address => $"http://localhost:{Port}/";

    public int Requests => Volatile.Read(ref _requests);

    public int MostAtOnce => Volatile.Read(ref _most);

    public int Open => Volatile.Read(ref _open);

    /// <summary>The first line and the headers of every request.</summary>
    public ConcurrentQueue<string> Heads { get; } = [];

    public static string Ok(string body = "fine") => Say("200 OK", body);

    public static string Say(string status, string body = "", string headers = "") => $"HTTP/1.1 {status}\r\n{headers}Content-Length: {Encoding.UTF8.GetByteCount(body)}\r\n\r\n{body}";

    public void Dispose()
    {
        _closing.Cancel();
        _listener.Dispose();
    }

    private async Task ListenAsync()
    {
        try
        {
            while (true)
            {
                _ = ServeAsync(await _listener.AcceptTcpClientAsync(_closing.Token));
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException)
        {
            // Closed.
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        Interlocked.Increment(ref _open);
        using (client)
        {
            try
            {
                client.NoDelay = true;
                NetworkStream stream = client.GetStream();
                byte[] buffer = new byte[16 * 1024];
                var gone = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
                Task<int> reading = stream.ReadAsync(buffer, _closing.Token).AsTask();
                for (int read; (read = await reading) > 0;)
                {
                    string head = Encoding.UTF8.GetString(buffer, 0, read); // the requests of these tests come in one piece
                    Heads.Enqueue(head);

                    // Nothing more comes before the answer, so a read that ends is a client that went away.
                    reading = stream.ReadAsync(buffer, _closing.Token).AsTask();
                    _ = reading.ContinueWith(r => r.IsCompletedSuccessfully && r.Result > 0 ? Task.CompletedTask : gone.CancelAsync(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
                    int number = Interlocked.Increment(ref _requests);
                    int now = Interlocked.Increment(ref _now);
                    for (int most; now > (most = _most) && Interlocked.CompareExchange(ref _most, now, most) != most;)
                    {
                    }

                    try
                    {
                        await stream.WriteAsync(Encoding.UTF8.GetBytes(await _answer(number, head, gone.Token)), _closing.Token);
                    }
                    finally
                    {
                        Interlocked.Decrement(ref _now);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or SocketException or ObjectDisposedException)
            {
                // The other side went away, or the test ended.
            }
            finally
            {
                Interlocked.Decrement(ref _open);
            }
        }
    }
}
