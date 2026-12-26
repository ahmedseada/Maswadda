using System.Text.Json.Nodes;
using Maswadda.Application.Models;

namespace Maswadda.Application.Ports;

/// <summary>Live state of Maswadda's own MCP server (L3.17).</summary>
public sealed record McpServerStatus(
    bool IsRunning,
    string? HttpEndpoint,
    string? PipeName,
    string? Token,
    int ToolCount,
    DateTimeOffset? StartedAt,
    string? Error)
{
    public static McpServerStatus Stopped { get; } = new(false, null, null, null, 0, null, null);

    public string Describe() => IsRunning
        ? $"Running on {HttpEndpoint}{(PipeName is null ? string.Empty : $" and pipe {PipeName}")} — {ToolCount} tools"
        : Error is null ? "Stopped" : $"Stopped: {Error}";
}

/// <summary>Starts and stops Maswadda's MCP server (localhost only, bearer token required, off by default).</summary>
public interface IMcpServerHost
{
    McpServerStatus Status { get; }

    event Action<McpServerStatus>? StatusChanged;

    Task<McpServerStatus> StartAsync(CancellationToken ct = default);

    Task StopAsync();
}

/// <summary>Health of one external MCP server, from its last connection or probe.</summary>
public enum McpServerHealth
{
    NotConnected = 0,
    Healthy = 1,
    Degraded = 2,
    Down = 3
}

/// <summary>A tool of an external server (or a hub built-in such as web_fetch).</summary>
public sealed record McpRemoteToolInfo(string QualifiedName, string Server, string Name, string Description, string InputSchemaJson)
{
    /// <summary>The server marks the tool as one that can delete or overwrite something.</summary>
    public bool IsDestructive { get; init; }
}

/// <summary>Diagnostics of one external server (L3.18).</summary>
public sealed record McpExternalServerState(
    McpExternalServerSettings Settings,
    McpServerHealth Health,
    string? ServerName,
    int ToolCount,
    double? LastLatencyMs,
    double? CallP50Ms,
    double? CallP99Ms,
    long Calls,
    long Errors,
    string? LastError,
    DateTimeOffset? LastCheckedAt);

/// <summary>State of one hub call in the activity log.</summary>
public enum McpHubCallState
{
    Running = 0,
    Succeeded = 1,
    Failed = 2,
    Cancelled = 3
}

/// <summary>One external call the hub made (a tool call or a server connection), shown in the activity log.</summary>
public sealed record McpHubCall(
    Guid Id,
    string What,
    string Details,
    DateTimeOffset StartedAt,
    McpHubCallState State,
    TimeSpan? Duration,
    string? Error);

/// <summary>One web search hit.</summary>
public sealed record WebSearchHit(string Title, string Url, string? Snippet);

/// <summary>
/// The external MCP client hub (L3.18): the user's servers (stdio command or URL) with live diagnostics, their tools,
/// and the built-in web tools (web_fetch, web_search). Extends the earlier <see cref="IMcpToolHubPort"/>.
/// </summary>
public interface IMcpClientHub : IMcpToolHubPort
{
    /// <summary>Name of the built-in fetch tool.</summary>
    public const string WebFetchTool = "web_fetch";

    /// <summary>Name of the built-in search tool (DuckDuckGo's HTML page), used when no search server tool is chosen.</summary>
    public const string WebSearchTool = "web_search";

    IReadOnlyList<McpExternalServerState> Servers { get; }

    IReadOnlyList<McpRemoteToolInfo> Tools { get; }

    /// <summary>The latest external calls, newest first (nothing the hub does is hidden; running ones can be cancelled).</summary>
    IReadOnlyList<McpHubCall> RecentCalls { get; }

    event Action? Changed;

    /// <summary>Cancels a running call from the activity log; false when it already ended.</summary>
    bool CancelCall(Guid callId);

    /// <summary>Connects (or reconnects) one server, lists its tools and measures a ping round trip (only when the user asks).</summary>
    Task<McpExternalServerState> ProbeAsync(string serverName, CancellationToken ct = default);

    Task DisconnectAsync(string serverName);

    /// <summary>Calls a tool by qualified name ("server:tool", or a built-in's plain name).</summary>
    Task<AiResult<string>> CallToolAsync(string qualifiedName, JsonObject arguments, CancellationToken ct = default);

    /// <summary>
    /// The same for arguments that hold secrets: <paramref name="hide"/> takes them out of everything that is shown, logged or
    /// returned, also when the server repeats them.
    /// </summary>
    Task<AiResult<string>> CallToolAsync(string qualifiedName, JsonObject arguments, Func<string, string> hide, CancellationToken ct = default);

    /// <summary>
    /// Asks one server of the user for its tools as they are now. It is connected first when it is not, when its settings changed, or
    /// when the connection is broken; fails with the reason when it can't be reached.
    /// </summary>
    Task<AiResult<IReadOnlyList<McpRemoteToolInfo>>> ListServerToolsAsync(string serverName, CancellationToken ct = default);

    /// <summary>Searches the web with the chosen search tool (Settings: McpWebSearchTool), or the built-in one.</summary>
    Task<AiResult<IReadOnlyList<WebSearchHit>>> SearchWebAsync(string query, int maxResults, CancellationToken ct = default);

    /// <summary>Fetches a page as plain text with Idrak's web_fetch (up to 400,000 characters).</summary>
    Task<AiResult<string>> FetchPageAsync(string url, CancellationToken ct = default);
}

/// <summary>The board open in Maswadda right now (tools default to it when no board is given).</summary>
public interface IActiveBoardContext
{
    Guid? ActiveBoardId { get; }
}

/// <summary>Outcome of a sandboxed repository command.</summary>
public sealed record RepoCommandResult(int? ExitCode, bool TimedOut, string Output, TimeSpan Duration, bool Refused);

/// <summary>Lists a repository's files (read-only) for a model's prompt.</summary>
public interface IRepoFileList
{
    /// <summary>Paths relative to <paramref name="root"/> ('/'-separated), at most <paramref name="max"/>, without <paramref name="skippedFolders"/>.</summary>
    IReadOnlyList<string> List(string root, IReadOnlyList<string> skippedFolders, int max);
}

/// <summary>Runs one allowlisted command without a shell in a folder, with a timeout and truncated output.</summary>
public interface IRepoCommandRunner
{
    Task<RepoCommandResult> RunAsync(
        string workingDirectory,
        string commandLine,
        IReadOnlyList<string> allowedPrograms,
        TimeSpan timeout,
        CancellationToken ct = default);
}
