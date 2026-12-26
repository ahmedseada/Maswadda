using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Idrak.Abstraction.Generation;
using Idrak.Mcp;
using Idrak.Text.Generation;
using Maswadda.Application.Mcp;
using Maswadda.Application.Mcp.Research;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Client;
using IdrakTool = Idrak.Abstraction.Generation.Tool;

namespace Maswadda.Ai.Idrak;

/// <summary>Opens a connection to one external MCP server (replaceable in tests by an in-memory server).</summary>
public interface IMcpServerConnector
{
    Task<McpToolSource> ConnectAsync(McpExternalServerSettings server, CancellationToken ct);
}

/// <summary>Stdio (command, arguments, environment) or streamable HTTP (URL, bearer token) through Idrak.Mcp.</summary>
public sealed class DefaultMcpServerConnector : IMcpServerConnector
{
    public Task<McpToolSource> ConnectAsync(McpExternalServerSettings server, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(server);
        if (server.Transport == McpExternalTransport.Http)
        {
            if (!Uri.TryCreate(server.Url, UriKind.Absolute, out Uri? endpoint) || endpoint.Scheme is not ("http" or "https"))
            {
                throw new InvalidOperationException($"'{server.Url}' is not an http(s) URL.");
            }

            return McpTools.ConnectHttpAsync(endpoint, server.BearerToken, ct);
        }

        if (string.IsNullOrWhiteSpace(server.Command))
        {
            throw new InvalidOperationException("The server has no command to start.");
        }

        return McpTools.ConnectAsync(new StdioClientTransport(new StdioClientTransportOptions
        {
            Name = server.Name,
            Command = server.Command,
            Arguments = [.. server.Arguments],
            EnvironmentVariables = server.Environment.ToDictionary(p => p.Key, p => (string?)p.Value),
            ShutdownTimeout = TimeSpan.FromSeconds(3)
        }), ct);
    }
}

/// <summary>
/// The external MCP client hub (L3.18) on Idrak.Mcp: the user's servers from Settings (stdio commands start only when
/// the user connects or probes them, or marked them auto-connect), their tools under "server:tool", live diagnostics
/// (health, ping latency, call p50/p99, errors), and the built-in web tools: Idrak's <see cref="WebTools.Fetch"/>
/// (public http(s) only) and a DuckDuckGo-backed web_search used when no search server tool is chosen.
/// </summary>
public sealed class IdrakMcpToolHubService : IMcpClientHub, IAsyncDisposable, IDisposable
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(25);
    private static readonly string[] QueryNames = ["query", "q", "search_query", "search", "text", "keywords"];
    private static readonly string[] CountNames = ["max_results", "count", "limit", "num_results", "top_k", "n"];

    private readonly ISettingsService _settings;
    private readonly IAiTextAssistant? _assistant;
    private readonly IOperationTracker? _operations;
    private readonly ILogger<IdrakMcpToolHubService> _logger;
    private readonly IMcpServerConnector _connector;
    private readonly HttpClient _http;
    private readonly ToolRegistry _builtins;
    private readonly ToolRegistry _pages;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, Connection> _connections = new(StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<McpHubCall> _calls = new();
    private readonly Dictionary<Guid, CancellationTokenSource> _running = [];
    private bool _disposed;

    public IdrakMcpToolHubService(
        ISettingsService settingsService,
        ILogger<IdrakMcpToolHubService> logger,
        IAiTextAssistant? textAssistant = null,
        IOperationTracker? operations = null,
        IMcpServerConnector? connector = null,
        HttpMessageHandler? httpHandler = null)
    {
        _settings = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _assistant = textAssistant;
        _operations = operations;
        _connector = connector ?? new DefaultMcpServerConnector();
        _http = httpHandler is null ? new HttpClient() : new HttpClient(httpHandler, disposeHandler: false);
        _http.Timeout = TimeSpan.FromSeconds(25);
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (compatible; Maswadda/1.0)");
        _builtins = ToolRegistry.Create()
            .Add(WebTools.Fetch(_http, WebUrlPolicy.IsPublicHttpUrl, maxCharacters: 12_000))
            .Add(CreateWebSearchTool())
            .Timeout(TimeSpan.FromSeconds(40))
            .Build();
        _pages = ToolRegistry.Create()
            .Add(WebTools.Fetch(_http, WebUrlPolicy.IsPublicHttpUrl, maxCharacters: 400_000))
            .Timeout(TimeSpan.FromSeconds(40))
            .Build();
        _settings.SettingsChanged += OnSettingsChanged;
    }

    public event Action? Changed;

    public IReadOnlyList<McpHubCall> RecentCalls
    {
        get
        {
            lock (_calls)
            {
                return [.. _calls];
            }
        }
    }

    public bool CancelCall(Guid callId)
    {
        CancellationTokenSource? cts;
        lock (_calls)
        {
            _running.TryGetValue(callId, out cts);
        }

        if (cts is null)
        {
            return false;
        }

        cts.Cancel();
        return true;
    }

    public IReadOnlyList<McpExternalServerState> Servers
    {
        get
        {
            lock (_connections)
            {
                return [.. _settings.Current.McpExternalServers.Select(s => _connections.TryGetValue(s.Name, out Connection? c) ? c.State(s) : NotConnected(s))];
            }
        }
    }

    public IReadOnlyList<McpRemoteToolInfo> Tools
    {
        get
        {
            var tools = new List<McpRemoteToolInfo>(_builtins.Definitions.Select(d =>
                new McpRemoteToolInfo(d.Name, "built-in", d.Name, d.Description ?? string.Empty, d.Parameters?.ToJsonString() ?? "{}")));
            lock (_connections)
            {
                foreach (Connection connection in _connections.Values.OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase))
                {
                    tools.AddRange(ToolsOf(connection));
                }
            }

            return tools;
        }
    }

    private static IEnumerable<McpRemoteToolInfo> ToolsOf(Connection connection) =>
        connection.Tools.OrderBy(t => t.Definition.Name, StringComparer.Ordinal).Select(t => new McpRemoteToolInfo(
            $"{connection.Name}:{t.Definition.Name}", connection.Name, t.Definition.Name, t.Definition.Description ?? string.Empty,
            t.Definition.Parameters?.ToJsonString() ?? "{}")
        {
            IsDestructive = connection.Destructive.Contains(t.Definition.Name)
        });

    public async Task<AiResult<IReadOnlyList<McpRemoteToolInfo>>> ListServerToolsAsync(string serverName, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_settings.Current.McpExternalServers.FirstOrDefault(s => s.Name.Equals(serverName, StringComparison.OrdinalIgnoreCase)) is not { } settings)
        {
            return AiResult<IReadOnlyList<McpRemoteToolInfo>>.Fail($"No MCP server named '{serverName}' is set up.");
        }

        Connection? connection = ConnectionTo(settings);
        if (connection?.Source is { Client.Completion.IsCompleted: false } source)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(ConnectTimeout);
            try
            {
                (IReadOnlyList<IdrakTool> tools, IReadOnlySet<string> destructive) = await ReadToolsAsync(source, limit.Token).ConfigureAwait(false);
                connection.Listed(tools, destructive);
                return AiResult<IReadOnlyList<McpRemoteToolInfo>>.Ok([.. ToolsOf(connection)]);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                connection.IsStuck = true;
                return AiResult<IReadOnlyList<McpRemoteToolInfo>>.Fail($"No answer within {ConnectTimeout.TotalSeconds:0} s.");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogInformation("MCP server {Server} is connected again: the last connection is broken ({Reason}).", settings.Name, ex.GetType().Name);
            }
        }

        McpToolSource? broken = connection?.Source;
        McpExternalServerState state = await TrackAsync($"connect {settings.Name}", settings.Describe(), token => ProbeCoreAsync(settings, token, unlessConnected: true, broken),
            s => s.Health == McpServerHealth.Down ? s.LastError ?? "unreachable" : null,
            () => NotConnected(settings) with { Health = McpServerHealth.Down, LastError = "Cancelled from the activity log." }, ct).ConfigureAwait(false);
        return state.Health != McpServerHealth.Down && ConnectionTo(settings) is { } made
            ? AiResult<IReadOnlyList<McpRemoteToolInfo>>.Ok([.. ToolsOf(made)])
            : AiResult<IReadOnlyList<McpRemoteToolInfo>>.Fail(state.LastError ?? "The server can't be reached.");
    }

    /// <summary>The connection of a server as it is set up now; null when there is none or it was made with other settings.</summary>
    private Connection? ConnectionTo(McpExternalServerSettings settings)
    {
        lock (_connections)
        {
            return _connections.TryGetValue(settings.Name, out Connection? found) && !found.IsStuck && found.Settings == McpExternalServerJson.Write([settings]) ? found : null;
        }
    }

    /// <summary>Idrak gives a tool's name, text and schema, but not the server's marks; those are read from the client it offers for the rest.</summary>
    private static async Task<(IReadOnlyList<IdrakTool> Tools, IReadOnlySet<string> Destructive)> ReadToolsAsync(McpToolSource source, CancellationToken ct)
    {
        IReadOnlyList<IdrakTool> tools = await source.ListToolsAsync(cancellationToken: ct).ConfigureAwait(false);
        IList<McpClientTool> marks = await source.Client.ListToolsAsync(cancellationToken: ct).ConfigureAwait(false);
        return (tools, marks.Where(t => t.ProtocolTool.Annotations?.DestructiveHint == true).Select(t => t.Name).ToHashSet(StringComparer.Ordinal));
    }

    public Task<McpExternalServerState> ProbeAsync(string serverName, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        McpExternalServerSettings settings = _settings.Current.McpExternalServers.FirstOrDefault(s => s.Name.Equals(serverName, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException($"No MCP server named '{serverName}'. Add it in the AI workbench first.");
        return TrackAsync($"connect {settings.Name}", settings.Describe(), token => ProbeCoreAsync(settings, token),
            s => s.Health == McpServerHealth.Down ? s.LastError ?? "unreachable" : null,
            () => NotConnected(settings) with { Health = McpServerHealth.Down, LastError = "Cancelled from the activity log." }, ct);
    }

    /// <param name="unlessConnected">Keeps a connection that somebody else made meanwhile, unless it is the <paramref name="broken"/> one.</param>
    private async Task<McpExternalServerState> ProbeCoreAsync(McpExternalServerSettings settings, CancellationToken ct, bool unlessConnected = false, McpToolSource? broken = null)
    {
        using IOperationHandle? op = _operations?.Begin("MCP server probe", settings.Name, 10);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        Connection connection;
        try
        {
            connection = unlessConnected && ConnectionTo(settings) is { Source: { } source } made && source != broken
                ? made
                : await ConnectLockedAsync(settings, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        McpExternalServerState state = connection.State(settings);
        if (state.Health == McpServerHealth.Down)
        {
            op?.Fail(state.LastError ?? "Unreachable");
        }
        else
        {
            op?.Complete($"{state.ToolCount} tool(s), {state.LastLatencyMs:0} ms");
        }

        Changed?.Invoke();
        return state;
    }

    public async Task DisconnectAsync(string serverName)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            await DisconnectLockedAsync(serverName).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        Changed?.Invoke();
    }

    public Task<AiResult<string>> CallToolAsync(string qualifiedName, JsonObject arguments, CancellationToken ct = default)
    {
        arguments ??= [];
        return TrackCallAsync(qualifiedName, arguments, token => CallCoreAsync(qualifiedName, arguments, null, token), null, ct);
    }

    public Task<AiResult<string>> CallToolAsync(string qualifiedName, JsonObject arguments, Func<string, string> hide, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentNullException.ThrowIfNull(hide);
        return TrackCallAsync(qualifiedName, arguments, token => CallCoreAsync(qualifiedName, arguments, hide, token), hide, ct);
    }

    private Task<AiResult<string>> TrackCallAsync(string qualifiedName, JsonObject arguments, Func<CancellationToken, Task<AiResult<string>>> call, Func<string, string>? hide, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        string details = arguments.ToJsonString();
        details = hide?.Invoke(details) ?? details;
        return TrackAsync($"call {qualifiedName}", details.Length > 160 ? details[..160] + "…" : details,
            call, r => r.IsSuccess ? null : r.Message ?? "failed",
            () => AiResult<string>.Fail($"{qualifiedName} was cancelled from the activity log."), ct);
    }

    private async Task<AiResult<string>> CallCoreAsync(string qualifiedName, JsonObject arguments, Func<string, string>? hide, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(qualifiedName))
        {
            return AiResult<string>.Fail("Choose a tool first.");
        }

        arguments ??= [];
        if (_builtins.Definitions.Any(d => d.Name == qualifiedName))
        {
            return await InvokeAsync(_builtins, qualifiedName, arguments, ct).ConfigureAwait(false);
        }

        int split = qualifiedName.IndexOf(':', StringComparison.Ordinal);
        if (split <= 0)
        {
            return AiResult<string>.Fail($"'{qualifiedName}' is not a known tool (external tools are named server:tool).");
        }

        string serverName = qualifiedName[..split];
        string toolName = qualifiedName[(split + 1)..];
        if (!_settings.Current.McpExternalServers.Any(s => s.Name.Equals(serverName, StringComparison.OrdinalIgnoreCase)))
        {
            return AiResult<string>.Fail($"No MCP server named '{serverName}'. Add it in the AI workbench first.");
        }

        Connection? connection;
        lock (_connections)
        {
            _connections.TryGetValue(serverName, out connection);
        }

        if (connection?.Source is null)
        {
            McpExternalServerState probed = await ProbeAsync(serverName, ct).ConfigureAwait(false);
            if (probed.Health == McpServerHealth.Down)
            {
                return AiResult<string>.Fail($"MCP server '{serverName}' is unreachable: {probed.LastError}");
            }

            lock (_connections)
            {
                _connections.TryGetValue(serverName, out connection);
            }
        }

        if (connection?.Source is not { } source)
        {
            return AiResult<string>.Fail($"MCP server '{serverName}' is not connected.");
        }

        long start = Stopwatch.GetTimestamp();
        try
        {
            string text = await source.CallAsync(toolName, arguments, ct).ConfigureAwait(false);
            connection.RecordCall(Stopwatch.GetElapsedTime(start), null);
            Changed?.Invoke();
            return AiResult<string>.Ok(hide?.Invoke(text) ?? text);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (hide is not null)
        {
            // The exception itself can repeat what was sent, so only its cleaned message goes on.
            string message = hide(ex.Message);
            connection.RecordCall(Stopwatch.GetElapsedTime(start), message);
            Changed?.Invoke();
            _logger.LogWarning("MCP tool {Tool} failed: {Message}", qualifiedName, message.Length > 500 ? message[..500] : message);
            return AiResult<string>.Fail(message);
        }
        catch (Exception ex)
        {
            connection.RecordCall(Stopwatch.GetElapsedTime(start), ex.Message);
            Changed?.Invoke();
            _logger.LogWarning(ex, "MCP tool {Tool} failed.", qualifiedName);
            return AiResult<string>.Fail($"{qualifiedName} failed: {ex.Message}");
        }
    }

    public async Task<AiResult<IReadOnlyList<WebSearchHit>>> SearchWebAsync(string query, int maxResults, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return AiResult<IReadOnlyList<WebSearchHit>>.Fail("Search query cannot be empty.");
        }

        int max = Math.Clamp(maxResults, 1, 20);
        string tool = string.IsNullOrWhiteSpace(_settings.Current.McpWebSearchTool) ? IMcpClientHub.WebSearchTool : _settings.Current.McpWebSearchTool!;
        JsonObject arguments = SearchArguments(tool, query.Trim(), max);
        AiResult<string> raw = await CallToolAsync(tool, arguments, ct).ConfigureAwait(false);
        if (!raw.IsSuccess)
        {
            return AiResult<IReadOnlyList<WebSearchHit>>.Fail(raw.Message ?? "Web search failed.");
        }

        IReadOnlyList<WebSearchHit> hits = WebSearchResultParser.Parse(raw.Value, max);
        return hits.Count > 0
            ? AiResult<IReadOnlyList<WebSearchHit>>.Ok(hits)
            : AiResult<IReadOnlyList<WebSearchHit>>.Fail($"The search tool '{tool}' returned no links for '{query.Trim()}'.");
    }

    /// <remarks>The whole page: the tool a model calls (<c>_builtins</c>) is cut short, because its result is read at once.</remarks>
    public Task<AiResult<string>> FetchPageAsync(string url, CancellationToken ct = default)
    {
        var arguments = new JsonObject { ["url"] = url };
        return TrackCallAsync(IMcpClientHub.WebFetchTool, arguments, token => InvokeAsync(_pages, IMcpClientHub.WebFetchTool, arguments, token), null, ct);
    }

    private static async Task<AiResult<string>> InvokeAsync(ToolRegistry tools, string name, JsonObject arguments, CancellationToken ct)
    {
        ToolResult result = await tools.InvokeAsync(new ToolCall(name, arguments), ct).ConfigureAwait(false);
        return result.Succeeded ? AiResult<string>.Ok(result.Content) : AiResult<string>.Fail(result.Error ?? result.Content);
    }

    /// <inheritdoc />
    public async Task<AiResult<string>> SearchWebAndSummarizeAsync(string query, CancellationToken ct = default)
    {
        AiResult<IReadOnlyList<WebSearchHit>> hits = await SearchWebAsync(query, 5, ct).ConfigureAwait(false);
        if (!hits.IsSuccess)
        {
            return AiResult<string>.Fail(hits.Message ?? "Web search failed.");
        }

        string digest = string.Join('\n', hits.Value!.Select((h, i) => $"{i + 1}. {h.Title} ({h.Url}){(h.Snippet is null ? string.Empty : $"\n   {h.Snippet}")}"));
        if (_assistant is not null)
        {
            AiResult<string> summary = await _assistant.SummarizeAsync([$"Search query: {query.Trim()}\n\n{digest}"], ct).ConfigureAwait(false);
            if (summary.IsSuccess && !string.IsNullOrWhiteSpace(summary.Value))
            {
                return AiResult<string>.Ok($"{summary.Value}\n\n---\nSources:\n{digest}");
            }
        }

        return AiResult<string>.Ok(digest);
    }

    /// <inheritdoc />
    public Task<AiResult<IReadOnlyList<string>>> ListConnectedToolsAsync(CancellationToken ct = default) =>
        Task.FromResult(AiResult<IReadOnlyList<string>>.Ok([.. Tools.Select(t => t.QualifiedName)]));

    /// <inheritdoc />
    public async Task<AiResult<string>> InvokeToolAsync(string toolName, string argumentsJson, CancellationToken ct = default)
    {
        JsonObject arguments;
        try
        {
            arguments = string.IsNullOrWhiteSpace(argumentsJson) ? [] : JsonNode.Parse(argumentsJson) as JsonObject
                ?? throw new JsonException("Tool arguments must be a JSON object.");
        }
        catch (JsonException ex)
        {
            return AiResult<string>.Fail($"Arguments are not a JSON object: {ex.Message}");
        }

        return await CallToolAsync(toolName, arguments, ct).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _settings.SettingsChanged -= OnSettingsChanged;
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            foreach (string name in _connections.Keys.ToList())
            {
                await DisconnectLockedAsync(name).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
            _http.Dispose();
        }
    }

    public void Dispose()
    {
        if (!_disposed)
        {
            DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }

    /// <summary>Runs one external call visibly: listed in the activity log while it runs, cancellable from there, kept after it ends.</summary>
    private async Task<T> TrackAsync<T>(string what, string details, Func<CancellationToken, Task<T>> work, Func<T, string?> errorOf, Func<T> cancelled, CancellationToken ct)
    {
        var id = Guid.NewGuid();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var entry = new McpHubCall(id, what, details, DateTimeOffset.UtcNow, McpHubCallState.Running, null, null);
        long start = Stopwatch.GetTimestamp();
        lock (_calls)
        {
            _running[id] = cts;
            _calls.AddFirst(entry);
            while (_calls.Count > 50)
            {
                _calls.RemoveLast();
            }
        }

        Changed?.Invoke();
        McpHubCallState state;
        string? error;
        T result;
        try
        {
            result = await work(cts.Token).ConfigureAwait(false);
            error = errorOf(result);
            state = error is null ? McpHubCallState.Succeeded : McpHubCallState.Failed;
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            result = cancelled();
            (state, error) = (McpHubCallState.Cancelled, "Cancelled by you.");
        }
        catch (Exception ex)
        {
            Finish(McpHubCallState.Failed, ex.Message);
            throw;
        }

        Finish(state, error);
        return result;

        void Finish(McpHubCallState final, string? message)
        {
            lock (_calls)
            {
                _running.Remove(id);
                LinkedListNode<McpHubCall>? node = _calls.Find(entry);
                if (node is not null)
                {
                    node.Value = entry with { State = final, Duration = Stopwatch.GetElapsedTime(start), Error = message };
                }
            }

            Changed?.Invoke();
        }
    }

    /// <summary>Arguments for a search tool from its schema: the query under its own name, the result count when it takes one.</summary>
    internal JsonObject SearchArguments(string tool, string query, int max)
    {
        JsonObject? properties = Tools.FirstOrDefault(t => t.QualifiedName == tool) is { } info
            ? JsonNode.Parse(info.InputSchemaJson)?["properties"] as JsonObject
            : null;
        if (properties is null)
        {
            return new JsonObject { ["query"] = query };
        }

        string queryName = QueryNames.FirstOrDefault(properties.ContainsKey)
            ?? properties.FirstOrDefault(p => (string?)p.Value?["type"] == "string").Key
            ?? "query";
        var arguments = new JsonObject { [queryName] = query };
        if (CountNames.FirstOrDefault(n => properties.ContainsKey(n) && (string?)properties[n]?["type"] is "integer" or "number") is { } countName)
        {
            arguments[countName] = max;
        }

        return arguments;
    }

    private IdrakTool CreateWebSearchTool()
    {
        var schema = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["query"] = new JsonObject { ["type"] = "string", ["description"] = "What to search for." },
                ["max_results"] = new JsonObject { ["type"] = "integer", ["description"] = "Most results (default 8)." }
            },
            ["required"] = new JsonArray("query")
        };
        return IdrakTool.Create(IMcpClientHub.WebSearchTool, "Search the web (DuckDuckGo) and return the top results as JSON [{title, url, snippet}].", schema,
            async (args, token) =>
            {
                string query = (string?)args["query"] ?? string.Empty;
                int max = args["max_results"] is JsonValue v && v.TryGetValue(out int n) ? Math.Clamp(n, 1, 20) : 8;
                string html = await _http.GetStringAsync($"https://html.duckduckgo.com/html/?q={Uri.EscapeDataString(query)}", token).ConfigureAwait(false);
                IReadOnlyList<WebSearchHit> hits = DuckDuckGoHtmlParser.Parse(html, max);
                return JsonSerializer.Serialize(hits.Select(h => new { title = h.Title, url = h.Url, snippet = h.Snippet }));
            });
    }

    private async Task<Connection> ConnectLockedAsync(McpExternalServerSettings settings, CancellationToken ct)
    {
        await DisconnectLockedAsync(settings.Name).ConfigureAwait(false);
        var connection = new Connection(settings.Name) { Settings = McpExternalServerJson.Write([settings]) };
        lock (_connections)
        {
            _connections[settings.Name] = connection;
        }

        long start = Stopwatch.GetTimestamp();
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(ConnectTimeout);
            McpToolSource source = await _connector.ConnectAsync(settings, limit.Token).ConfigureAwait(false);
            (IReadOnlyList<IdrakTool> tools, IReadOnlySet<string> destructive) = await ReadToolsAsync(source, limit.Token).ConfigureAwait(false);
            connection.Listed(tools, destructive);
            double connectMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            double pingMs = await MeasureRoundTripAsync(source, limit.Token).ConfigureAwait(false);
            connection.Connected(source, source.ServerName, pingMs);
            _logger.LogInformation("MCP server {Server} connected in {ConnectMs:0} ms ({Tools} tools, ping {PingMs:0.0} ms).", settings.Name, connectMs, tools.Count, pingMs);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            string message = ex is OperationCanceledException ? $"No answer within {ConnectTimeout.TotalSeconds:0} s." : ex.Message;
            connection.Failed(message);
            _logger.LogWarning(ex, "MCP server {Server} could not be reached.", settings.Name);
        }

        return connection;
    }

    /// <summary>
    /// One request round trip, in ms: <c>ping</c> where the protocol revision has it, else <c>tools/list</c> (the 2026-07-28
    /// revision dropped ping).
    /// </summary>
    private static async Task<double> MeasureRoundTripAsync(McpToolSource source, CancellationToken ct)
    {
        long start = Stopwatch.GetTimestamp();
        try
        {
            await source.Client.PingAsync(cancellationToken: ct).ConfigureAwait(false);
        }
        catch (ModelContextProtocol.McpException)
        {
            start = Stopwatch.GetTimestamp();
            await source.Client.ListToolsAsync(cancellationToken: ct).ConfigureAwait(false);
        }

        return Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    }

    private async Task DisconnectLockedAsync(string name)
    {
        Connection? connection;
        lock (_connections)
        {
            if (!_connections.Remove(name, out connection))
            {
                return;
            }
        }

        if (connection.Source is { } source)
        {
            try
            {
                await source.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Ignored error while disconnecting MCP server {Server}.", name);
            }
        }
    }

    private void OnSettingsChanged(AppSettings settings)
    {
        List<string> removed;
        lock (_connections)
        {
            removed = [.. _connections.Keys.Where(name => !settings.McpExternalServers.Any(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))];
        }

        if (removed.Count == 0)
        {
            Changed?.Invoke();
            return;
        }

        _ = Task.Run(async () =>
        {
            foreach (string name in removed)
            {
                await DisconnectAsync(name).ConfigureAwait(false);
            }
        });
    }

    private static McpExternalServerState NotConnected(McpExternalServerSettings settings) =>
        new(settings, McpServerHealth.NotConnected, null, 0, null, null, null, 0, 0, null, null);

    private sealed class Connection(string name)
    {
        private const double DegradedPingMs = 1500;
        private readonly Lock _lock = new();
        private readonly LatencyHistogram _calls = new();
        private long _errors;
        private string? _lastError;
        private double? _pingMs;
        private string? _serverName;
        private bool _down;

        public string Name { get; } = name;

        public McpToolSource? Source { get; private set; }

        /// <summary>The settings it was made with, to see when they changed.</summary>
        public string? Settings { get; init; }

        public IReadOnlyList<IdrakTool> Tools { get; private set; } = [];

        /// <summary>The server no longer answers: the next question for its tools makes a new connection.</summary>
        public volatile bool IsStuck;

        /// <summary>The tools the server marks as destructive.</summary>
        public IReadOnlySet<string> Destructive { get; private set; } = new HashSet<string>();

        public DateTimeOffset? LastCheckedAt { get; private set; }

        public void Listed(IReadOnlyList<IdrakTool> tools, IReadOnlySet<string> destructive)
        {
            lock (_lock)
            {
                Destructive = destructive;
                Tools = tools;
            }
        }

        public void Connected(McpToolSource source, string? serverName, double pingMs)
        {
            lock (_lock)
            {
                Source = source;
                _serverName = serverName;
                _pingMs = pingMs;
                _down = false;
                LastCheckedAt = DateTimeOffset.UtcNow;
            }
        }

        public void Failed(string message)
        {
            lock (_lock)
            {
                _down = true;
                _errors++;
                _lastError = message;
                LastCheckedAt = DateTimeOffset.UtcNow;
            }
        }

        public void RecordCall(TimeSpan duration, string? error)
        {
            lock (_lock)
            {
                _calls.Add(duration);
                if (error is not null)
                {
                    _errors++;
                    _lastError = error;
                }
            }
        }

        public McpExternalServerState State(McpExternalServerSettings settings)
        {
            lock (_lock)
            {
                McpServerHealth health = _down ? McpServerHealth.Down
                    : Source is null ? McpServerHealth.NotConnected
                    : _pingMs > DegradedPingMs || (_calls.Count > 0 && _errors * 2 > _calls.Count) ? McpServerHealth.Degraded
                    : McpServerHealth.Healthy;
                return new McpExternalServerState(
                    settings,
                    health,
                    _serverName,
                    Tools.Count,
                    _pingMs is { } p ? Math.Round(p, 1) : null,
                    _calls.Count > 0 ? Math.Round(_calls.Quantile(0.5), 1) : null,
                    _calls.Count > 0 ? Math.Round(_calls.Quantile(0.99), 1) : null,
                    _calls.Count,
                    _errors,
                    _lastError,
                    LastCheckedAt);
            }
        }
    }
}
