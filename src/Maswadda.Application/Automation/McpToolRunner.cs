using Maswadda.Application.Elements;
using Maswadda.Application.McpCards;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.Application.Automation;

/// <summary>
/// Runs an MCP Tool card for a hook through the card's own runner, which asks Idrak's hub. The text of the event goes to that
/// server, so the hook's own question says so and names the server. What the card itself was not allowed yet is never allowed here.
/// </summary>
public sealed class McpToolRunner(IMcpToolCardRunner tools, ISettingsService settings) : ICardRunner
{
    public CanvasItemType CardType => CanvasItemType.McpTool;

    public Task<string?> DescribeAsync(CanvasItem card, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(card);
        McpToolData data = McpToolElementCore.Load(card.TextContent).Data;
        if (!data.HasTool || settings.Current.McpExternalServers.All(s => !s.Name.Equals(data.Server, StringComparison.OrdinalIgnoreCase)))
        {
            return Task.FromResult<string?>(null);
        }

        string values = string.Join('\n', data.Values.Where(v => v.Value.Length > 0).OrderBy(v => v.Key, StringComparer.Ordinal)
            .Select(v => $"{CommandElementCore.Visible(v.Key)}: {CommandElementCore.Visible(v.Value)}"));
        return Task.FromResult<string?>($"The text of every event is sent to the server “{CommandElementCore.Visible(data.Server)}”.\nTool: {CommandElementCore.Visible(data.Tool)}" + (values.Length == 0 ? string.Empty : "\n" + values));
    }

    /// <summary>The card keeps its last answer in its text; that is no change of what runs.</summary>
    public string? PermissionTextOf(CanvasItem card)
    {
        ArgumentNullException.ThrowIfNull(card);
        McpToolElementCore core = McpToolElementCore.Load(card.TextContent);
        core.Set(core.Data with { Answer = null });
        return core.Save();
    }

    public async Task<CardRunResult> RunAsync(CanvasItem card, string? input, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(card);
        McpToolRunResult result = await tools.RunAsync(card.Id, input, ct).ConfigureAwait(false);
        return result.Question is not null ? CardRunResult.Failed("Allow it on its card first.")
            : result.IsSuccess ? CardRunResult.Ok(result.Text) : CardRunResult.Failed(result.Error ?? "The tool gave no answer.");
    }
}
