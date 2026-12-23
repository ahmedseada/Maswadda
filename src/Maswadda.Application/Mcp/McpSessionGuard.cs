using Maswadda.Application.Ports;

namespace Maswadda.Application.Mcp;

/// <summary>What the guard is asked about one call.</summary>
public sealed record McpToolCallInfo(string ToolName, McpToolAccess Access, string Summary, McpCallContext Context);

/// <summary>The guard's answer.</summary>
public sealed record McpGuardDecision(bool Allowed, string? Reason = null)
{
    public static McpGuardDecision Allow { get; } = new(true);
    public static McpGuardDecision Deny(string reason) => new(false, reason);
}

/// <summary>Read vs write permissions for every MCP tool call (the transport already checked the bearer token and loopback).</summary>
public interface IMcpSessionGuard
{
    Task<McpGuardDecision> AuthorizeAsync(McpToolCallInfo call, CancellationToken ct = default);
}

/// <summary>Asks the user in the running app to approve a write call from an MCP client.</summary>
public interface IMcpConfirmationPrompt
{
    Task<bool> ConfirmAsync(string title, string message, CancellationToken ct = default);
}

/// <summary>
/// Default guard: read tools always run; write tools from MCP clients run only when "Allow write tools" is on, and
/// ask for in-app confirmation when "Confirm write tools" is on. Calls the user starts inside Maswadda are never asked.
/// </summary>
public sealed class McpSessionGuard : IMcpSessionGuard
{
    public static readonly TimeSpan ConfirmationTimeout = TimeSpan.FromMinutes(2);

    private readonly ISettingsService _settings;
    private readonly IMcpConfirmationPrompt? _prompt;

    public McpSessionGuard(ISettingsService settings, IMcpConfirmationPrompt? prompt = null)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _prompt = prompt;
    }

    public async Task<McpGuardDecision> AuthorizeAsync(McpToolCallInfo call, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(call);
        if (call.Access == McpToolAccess.Read || call.Context.Origin == McpCallOrigin.InApp)
        {
            return McpGuardDecision.Allow;
        }

        var settings = _settings.Current;
        if (!settings.McpAllowWriteTools)
        {
            return McpGuardDecision.Deny(
                $"'{call.ToolName}' changes your boards, and write tools are turned off in Maswadda (AI workbench → MCP server → Allow write tools).");
        }

        if (!settings.McpConfirmWriteTools)
        {
            return McpGuardDecision.Allow;
        }

        if (_prompt is null)
        {
            return McpGuardDecision.Deny($"'{call.ToolName}' needs confirmation in Maswadda, but no confirmation prompt is available.");
        }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(ConfirmationTimeout);
        bool approved;
        try
        {
            string client = string.IsNullOrWhiteSpace(call.Context.ClientName) ? "An MCP client" : call.Context.ClientName!;
            approved = await _prompt.ConfirmAsync(
                "Allow MCP change?",
                $"{client} wants to run '{call.ToolName}':\n\n{call.Summary}",
                limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return McpGuardDecision.Deny($"Nobody confirmed '{call.ToolName}' in Maswadda within {ConfirmationTimeout.TotalMinutes:0} minutes.");
        }

        return approved
            ? McpGuardDecision.Allow
            : McpGuardDecision.Deny($"The user declined '{call.ToolName}' in Maswadda.");
    }
}
