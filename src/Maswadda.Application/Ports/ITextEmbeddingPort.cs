namespace Maswadda.Application.Ports;

// WAVE2-MERGE: E2 declares this identical interface in Ports/McpPorts.cs (MCP embed tool) and E1 implements it with
// tiers and the can-run check. When those branches merge, keep ONE declaration (delete this file if McpPorts.cs has it).

/// <summary>Turns texts into embedding vectors with the configured local embedding model.</summary>
public interface ITextEmbeddingPort
{
    Task<AiResult<IReadOnlyList<float[]>>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken ct = default);
}
