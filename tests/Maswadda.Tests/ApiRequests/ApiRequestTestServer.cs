using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Maswadda.Tests.ApiRequests;

/// <summary>One request as the server got it.</summary>
public sealed record SeenRequest(string Method, string Url, IReadOnlyDictionary<string, string> Headers, string Body);

/// <summary>A small HTTP server on a free loopback port. No request leaves this computer.</summary>
public sealed class ApiRequestTestServer : IDisposable
{
    private readonly HttpListener _listener;
    private readonly Func<SeenRequest, HttpListenerResponse, Task> _answer;

    public ApiRequestTestServer(Func<SeenRequest, HttpListenerResponse, Task> answer)
    {
        _answer = answer;
        for (int attempt = 0; ; attempt++)
        {
            Port = FreePort();
            _listener = new HttpListener();
            _listener.Prefixes.Add($"http://localhost:{Port}/");
            try
            {
                _listener.Start();
                break;
            }
            catch (HttpListenerException) when (attempt < 5)
            {
                // Another test took the port in between.
            }
        }

        _ = Task.Run(ListenAsync);
    }

    public int Port { get; }

    public string Url => $"http://localhost:{Port}";

    public ConcurrentQueue<SeenRequest> Seen { get; } = [];

    public static async Task WriteAsync(HttpListenerResponse response, string body, string type = "application/json")
    {
        response.ContentType = type;
        await response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes(body));
    }

    public static int FreePort()
    {
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        return ((IPEndPoint)probe.LocalEndpoint).Port;
    }

    public void Dispose() => _listener.Close();

    private async Task ListenAsync()
    {
        while (_listener.IsListening)
        {
            HttpListenerContext context;
            try
            {
                context = await _listener.GetContextAsync();
            }
            catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException)
            {
                return;
            }

            _ = Task.Run(() => HandleAsync(context));
        }
    }

    private async Task HandleAsync(HttpListenerContext context)
    {
        try
        {
            using var reader = new StreamReader(context.Request.InputStream, Encoding.UTF8);
            var seen = new SeenRequest(context.Request.HttpMethod, context.Request.RawUrl!,
                context.Request.Headers.AllKeys.ToDictionary(k => k!, k => context.Request.Headers[k]!, StringComparer.OrdinalIgnoreCase), await reader.ReadToEndAsync());
            Seen.Enqueue(seen);
            await _answer(seen, context.Response);
            context.Response.Close();
        }
        catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or IOException or InvalidOperationException)
        {
            // The client went away, as the cancel test wants.
        }
    }
}
