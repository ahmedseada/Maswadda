using System.Diagnostics;
using Idrak.Abstraction.Diagnostics;
using Idrak.Abstraction.Generation;
using Maswadda.Application.Mcp;

namespace Maswadda.Ai.Idrak.Mcp;

/// <summary>
/// Maswadda's tools as an Idrak <see cref="IToolRegistry"/> (Idrak's extension point for an app's own registry), so
/// <c>McpHost</c> serves them. Validation, the session guard, timeouts and the uniform error object come from the tool
/// base; a failed call reaches the client with <c>isError</c> and the same JSON error.
/// </summary>
public sealed class McpCatalogToolRegistry : IToolRegistry
{
    private readonly McpToolCatalog _catalog;
    private readonly McpCallContext _context;

    public McpCatalogToolRegistry(McpToolCatalog catalog, McpCallContext? context = null)
    {
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _context = context ?? McpCallContext.External;
        Definitions = [.. catalog.Tools.Select(t => new ToolDefinition(t.Name, Describe(t), t.InputSchema))];
    }

    public IReadOnlyList<ToolDefinition> Definitions { get; }

    public async Task<ToolResult> InvokeAsync(ToolCall call, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(call);
        long start = Stopwatch.GetTimestamp();
        McpToolResult result = await _catalog.InvokeAsync(call.Name, call.Arguments, _context, cancellationToken).ConfigureAwait(false);
        TimeSpan elapsed = Stopwatch.GetElapsedTime(start);
        if (Telemetry.IsEnabled(TelemetryLevel.Tools))
        {
            Telemetry.ToolCall(new ToolCallCompleted(call.Name, call.Arguments.ToJsonString(), elapsed, !result.IsError, result.IsError ? result.Message : null));
        }

        return new ToolResult(call, result.Content, !result.IsError, result.IsError ? result.Content : null, elapsed);
    }

    public async Task<IReadOnlyList<ToolResult>> InvokeAsync(IReadOnlyList<ToolCall> calls, CancellationToken cancellationToken = default)
    {
        var results = new List<ToolResult>(calls.Count);
        foreach (ToolCall call in calls)
        {
            results.Add(await InvokeAsync(call, cancellationToken).ConfigureAwait(false));
        }

        return results;
    }

    private static string Describe(IMcpTool tool) =>
        tool.Access == McpToolAccess.Write
            ? $"{tool.Description} (Changes Maswadda: the user may be asked to confirm.)"
            : tool.Description;
}
