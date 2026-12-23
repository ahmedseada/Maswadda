using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Maswadda.Application.Mcp;

/// <summary>What every tool shares: the session guard, telemetry, logging and the default timeout.</summary>
public sealed class McpToolServices
{
    public McpToolServices(IMcpSessionGuard guard, McpActivityMonitor monitor, ILoggerFactory? loggers = null)
    {
        Guard = guard ?? throw new ArgumentNullException(nameof(guard));
        Monitor = monitor ?? throw new ArgumentNullException(nameof(monitor));
        Loggers = loggers ?? NullLoggerFactory.Instance;
    }

    public IMcpSessionGuard Guard { get; }
    public McpActivityMonitor Monitor { get; }
    public ILoggerFactory Loggers { get; }

    /// <summary>The longest a tool may run unless it says otherwise.</summary>
    public TimeSpan DefaultTimeout { get; init; } = TimeSpan.FromMinutes(2);
}

/// <summary>
/// The one MCP tool base. A tool declares its typed arguments (<typeparamref name="TArgs"/>, from which the JSON schema
/// is generated), its name, description and access, and implements <see cref="ExecuteAsync"/>. The base parses and
/// validates the arguments, asks the session guard (read vs write, in-app confirmation), applies the timeout and the
/// caller's cancellation, records telemetry, and turns every failure into the same error object.
/// </summary>
public abstract class McpTool<TArgs> : IMcpTool where TArgs : class
{
    private readonly McpToolServices _services;
    private ILogger? _logger;

    protected McpTool(McpToolServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
    }

    public abstract string Name { get; }

    public abstract string Description { get; }

    /// <summary>The tool's access (read by default); <see cref="AccessFor"/> may refine it per call.</summary>
    public virtual McpToolAccess Access => McpToolAccess.Read;

    public JsonObject InputSchema => McpToolSchema.For<TArgs>();

    /// <summary>How long one call may run (the shared default unless overridden).</summary>
    protected virtual TimeSpan Timeout => _services.DefaultTimeout;

    protected ILogger Logger => _logger ??= _services.Loggers.CreateLogger(GetType());

    public async Task<McpToolResult> InvokeAsync(JsonObject? arguments, McpCallContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        long start = Stopwatch.GetTimestamp();
        McpToolResult result;
        McpCallOutcome outcome;
        try
        {
            TArgs? args = McpToolSchema.Parse<TArgs>(arguments, out string? error);
            error ??= args is null ? "Arguments must be a JSON object." : Validate(args);
            if (error is not null)
            {
                result = McpToolResult.Failure(McpToolErrorCode.InvalidArguments, error);
                outcome = McpCallOutcome.Failed;
            }
            else
            {
                McpGuardDecision decision = await _services.Guard
                    .AuthorizeAsync(new McpToolCallInfo(Name, AccessFor(args!), Summarize(args!), context), ct)
                    .ConfigureAwait(false);
                if (!decision.Allowed)
                {
                    result = McpToolResult.Failure(McpToolErrorCode.PermissionDenied, decision.Reason ?? "Not allowed.");
                    outcome = McpCallOutcome.Denied;
                }
                else
                {
                    using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    limit.CancelAfter(Timeout);
                    try
                    {
                        object? value = await ExecuteAsync(args!, context, limit.Token).ConfigureAwait(false);
                        result = McpToolResult.Success(value);
                        outcome = McpCallOutcome.Succeeded;
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested && limit.IsCancellationRequested)
                    {
                        result = McpToolResult.Failure(McpToolErrorCode.Timeout, $"'{Name}' timed out after {Timeout.TotalSeconds:0} s.");
                        outcome = McpCallOutcome.Failed;
                    }
                }
            }
        }
        catch (McpToolException ex)
        {
            result = McpToolResult.Failure(ex.Code, ex.Message);
            outcome = ex.Code == McpToolErrorCode.PermissionDenied ? McpCallOutcome.Denied : McpCallOutcome.Failed;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            result = McpToolResult.Failure(McpToolErrorCode.Cancelled, $"'{Name}' was cancelled by the caller.");
            outcome = McpCallOutcome.Cancelled;
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "MCP tool {Tool} failed.", Name);
            result = McpToolResult.Failure(McpToolErrorCode.Internal, $"'{Name}' failed: {ex.Message}");
            outcome = McpCallOutcome.Failed;
        }

        _services.Monitor.RecordToolCall(Name, outcome, Stopwatch.GetElapsedTime(start), result.IsError ? result.Message : null);
        return result;
    }

    /// <summary>Runs the call with validated arguments; returns a string, a <see cref="JsonNode"/> or any serializable value.</summary>
    protected abstract Task<object?> ExecuteAsync(TArgs args, McpCallContext context, CancellationToken ct);

    /// <summary>Rules across arguments that the schema cannot express; return an error message, or null.</summary>
    protected virtual string? Validate(TArgs args) => null;

    /// <summary>The access of one call (defaults to <see cref="Access"/>).</summary>
    protected virtual McpToolAccess AccessFor(TArgs args) => Access;

    /// <summary>A one-paragraph description of the call for the confirmation prompt.</summary>
    protected virtual string Summarize(TArgs args)
    {
        string json = JsonSerializer.Serialize(args, McpJson.Options);
        return json.Length > 600 ? json[..600] + "…" : json;
    }
}

/// <summary>Every tool Maswadda serves, by name.</summary>
public sealed class McpToolCatalog
{
    private readonly Dictionary<string, IMcpTool> _byName;

    public McpToolCatalog(IEnumerable<IMcpTool> tools)
    {
        ArgumentNullException.ThrowIfNull(tools);
        Tools = [.. tools.OrderBy(t => t.Name, StringComparer.Ordinal)];
        _byName = new Dictionary<string, IMcpTool>(StringComparer.Ordinal);
        foreach (IMcpTool tool in Tools)
        {
            if (!_byName.TryAdd(tool.Name, tool))
            {
                throw new InvalidOperationException($"Two MCP tools are named '{tool.Name}'.");
            }
        }
    }

    public IReadOnlyList<IMcpTool> Tools { get; }

    public IMcpTool? Find(string name) => _byName.GetValueOrDefault(name);

    /// <summary>Runs a tool by name (unknown names give the same error object as any other failure).</summary>
    public Task<McpToolResult> InvokeAsync(string name, JsonObject? arguments, McpCallContext context, CancellationToken ct = default) =>
        Find(name) is { } tool
            ? tool.InvokeAsync(arguments, context, ct)
            : Task.FromResult(McpToolResult.Failure(McpToolErrorCode.NotFound,
                $"Unknown tool '{name}'. Available: {string.Join(", ", _byName.Keys.Order(StringComparer.Ordinal))}."));
}
