using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using Idrak.Abstraction.Diagnostics;
using Idrak.Mcp;
using Idrak.Mcp.Abstractions;
using Maswadda.Application.Mcp;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Microsoft.Extensions.Logging;

namespace Maswadda.Ai.Idrak.Mcp;

/// <summary>
/// Maswadda as a local MCP server (L3.17) on Idrak's <see cref="McpHost"/>: streamable HTTP on 127.0.0.1 with a
/// required bearer token, plus an optional stdio bridge (Maswadda.McpBridge relays a client's stdin/stdout over a
/// current-user named pipe; the first line it sends carries the token). Off until the user starts it.
/// </summary>
public sealed class IdrakMcpServerHost : IMcpServerHost, IAsyncDisposable
{
    /// <summary>The first line the bridge sends: this prefix, the token, then a newline.</summary>
    public const string HandshakePrefix = "MASWADDA-MCP ";

    private readonly McpToolCatalog _catalog;
    private readonly ISettingsService _settings;
    private readonly McpActivityMonitor _monitor;
    private readonly ILogger<IdrakMcpServerHost> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private McpHost? _http;
    private CancellationTokenSource? _stopping;
    private Task? _pipeLoop;
    private IDisposable? _telemetry;
    private McpServerStatus _status = McpServerStatus.Stopped;

    public IdrakMcpServerHost(McpToolCatalog catalog, ISettingsService settings, McpActivityMonitor monitor, ILogger<IdrakMcpServerHost> logger)
    {
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _monitor = monitor ?? throw new ArgumentNullException(nameof(monitor));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public McpServerStatus Status => _status;

    public event Action<McpServerStatus>? StatusChanged;

    public static string PipeNameFor(int port) => $"maswadda-mcp-{port}";

    /// <summary>A new random token (32 bytes, URL-safe base64).</summary>
    public static string NewToken() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public async Task<McpServerStatus> StartAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_status.IsRunning)
            {
                return _status;
            }

            AppSettings settings = _settings.Current;
            string token = settings.McpServerToken is { Length: >= 16 } saved ? saved : NewToken();
            if (token != settings.McpServerToken)
            {
                await _settings.SaveAsync(_settings.Current with { McpServerToken = token }, ct).ConfigureAwait(false);
            }

            int port = Math.Clamp(settings.McpServerPort, 1024, 65535);
            McpHostOptions options = Options(token, port);
            var registry = new McpCatalogToolRegistry(_catalog);
            _telemetry ??= Telemetry.Subscribe(new McpTelemetryBridge(_monitor));
            _stopping = new CancellationTokenSource();
            try
            {
                _http = await McpHost.StartAsync(McpServerTransports.Http, registry, options, _stopping.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Maswadda MCP server could not start on port {Port}.", port);
                await CleanupAsync().ConfigureAwait(false);
                return Publish(McpServerStatus.Stopped with
                {
                    Error = $"Port {port} is not available ({ex.Message}). Choose another MCP server port in Settings."
                });
            }

            string? pipe = null;
            if (settings.McpServerEnableStdioBridge)
            {
                pipe = PipeNameFor(port);
                _pipeLoop = Task.Run(() => AcceptPipeClientsAsync(pipe, token, registry, options, _stopping.Token));
            }

            _logger.LogInformation("Maswadda MCP server listening on {Address} ({Tools} tools).", _http.Address, _http.ToolCount);
            return Publish(new McpServerStatus(true, _http.Address, pipe, token, _http.ToolCount, DateTimeOffset.UtcNow, null));
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task StopAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!_status.IsRunning)
            {
                return;
            }

            await CleanupAsync().ConfigureAwait(false);
            _monitor.ResetSessions();
            _logger.LogInformation("Maswadda MCP server stopped.");
            Publish(McpServerStatus.Stopped);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        _telemetry?.Dispose();
        _telemetry = null;
        _gate.Dispose();
    }

    private static McpHostOptions Options(string token, int port) => new()
    {
        ServerName = "maswadda",
        ServerVersion = typeof(IdrakMcpServerHost).Assembly.GetName().Version?.ToString(3),
        Address = $"127.0.0.1:{port}",
        Token = token,
        RequireToken = true,
        AllowRemote = false,
        MaxSessions = 16,
        ReplaceIdleSessions = true,
        SessionIdleTimeout = TimeSpan.FromMinutes(30),
        MaxRequestBytes = 8L << 20
    };

    private McpServerStatus Publish(McpServerStatus status)
    {
        _status = status;
        _monitor.SetServerStatus(status with { Token = null });
        StatusChanged?.Invoke(status);
        return status;
    }

    private async Task CleanupAsync()
    {
        CancellationTokenSource? stopping = _stopping;
        _stopping = null;
        if (stopping is not null)
        {
            await stopping.CancelAsync().ConfigureAwait(false);
        }

        if (_http is not null)
        {
            try
            {
                await _http.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Ignored error while stopping the MCP http host.");
            }

            _http = null;
        }

        if (_pipeLoop is not null)
        {
            try
            {
                await _pipeLoop.WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or TimeoutException)
            {
            }

            _pipeLoop = null;
        }

        stopping?.Dispose();
    }

    private async Task AcceptPipeClientsAsync(string pipeName, string token, McpCatalogToolRegistry registry, McpHostOptions options, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream pipe;
            try
            {
                pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            }
            catch (IOException ex)
            {
                _logger.LogWarning(ex, "The MCP stdio bridge pipe {Pipe} is in use; stdio clients are unavailable.", pipeName);
                return;
            }

            try
            {
                await pipe.WaitForConnectionAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                await pipe.DisposeAsync().ConfigureAwait(false);
                return;
            }

            _ = Task.Run(() => ServePipeClientAsync(pipe, token, registry, options, ct), CancellationToken.None);
        }
    }

    private async Task ServePipeClientAsync(NamedPipeServerStream pipe, string token, McpCatalogToolRegistry registry, McpHostOptions options, CancellationToken ct)
    {
        await using (pipe.ConfigureAwait(false))
        {
            try
            {
                using var handshake = CancellationTokenSource.CreateLinkedTokenSource(ct);
                handshake.CancelAfter(TimeSpan.FromSeconds(10));
                string? line = await ReadLineAsync(pipe, 512, handshake.Token).ConfigureAwait(false);
                if (line is null || !line.StartsWith(HandshakePrefix, StringComparison.Ordinal)
                    || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(line[HandshakePrefix.Length..].Trim()), Encoding.UTF8.GetBytes(token)))
                {
                    _monitor.RecordRefusal(401, "stdio bridge: missing or wrong token");
                    await pipe.WriteAsync("ERR token\n"u8.ToArray(), ct).ConfigureAwait(false);
                    return;
                }

                await pipe.WriteAsync("OK\n"u8.ToArray(), ct).ConfigureAwait(false);
                await pipe.FlushAsync(ct).ConfigureAwait(false);
                await using McpHost host = await McpHost.StartAsync(McpServerTransports.Stdio, registry, options with { Input = pipe, Output = pipe }, ct)
                    .ConfigureAwait(false);
                await host.Completion.WaitAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                _logger.LogDebug(ex, "MCP stdio bridge client left.");
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "MCP stdio bridge session failed.");
            }
        }
    }

    /// <summary>Reads one '\n'-terminated line byte by byte (nothing past it is consumed); null at end of stream or over the limit.</summary>
    internal static async Task<string?> ReadLineAsync(Stream stream, int maxBytes, CancellationToken ct)
    {
        var bytes = new List<byte>(64);
        byte[] one = new byte[1];
        while (bytes.Count < maxBytes)
        {
            int read = await stream.ReadAsync(one, ct).ConfigureAwait(false);
            if (read == 0)
            {
                return null;
            }

            if (one[0] == (byte)'\n')
            {
                return Encoding.UTF8.GetString([.. bytes]).TrimEnd('\r');
            }

            bytes.Add(one[0]);
        }

        return null;
    }
}

/// <summary>Feeds Idrak's MCP telemetry (sessions, requests, refusals of the server transports) into the activity monitor.</summary>
internal sealed class McpTelemetryBridge(McpActivityMonitor monitor) : ITelemetryHook
{
    public TelemetryLevel Levels => TelemetryLevel.Mcp;

    public void OnMcp(in McpEvent e)
    {
        if (e.Transport == "client")
        {
            return;
        }

        switch (e.Kind)
        {
            case McpEventKind.SessionOpened:
                monitor.RecordSessionOpened(e.Client);
                break;
            case McpEventKind.SessionClosed:
                monitor.RecordSessionClosed();
                break;
            case McpEventKind.RequestAnswered:
                monitor.RecordRequest(e.Duration, e.BytesIn, e.BytesOut, e.Status >= 400 || e.Reason is not null);
                break;
            case McpEventKind.Refused:
                monitor.RecordRefusal(e.Status, e.Reason);
                break;
        }
    }
}
