using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.Application.Services;

/// <summary>Positioned mind-map card coordinates computed by <see cref="SpatialGraphService"/> (L2.01).</summary>
public sealed record PositionedMindMapNode(
    MindMapNodeSpec Spec,
    double X,
    double Y);

/// <summary>
/// Pure-domain graph utilities for Level 2 spatial workflows:
/// ancestor DAG chain extraction for branched conversations (L2.03),
/// deterministic radial mind-map layout (L2.01), and think-tag extraction (L2.02).
/// </summary>
public static partial class SpatialGraphService
{
    private const double MinCardSpacing = 300.0;
    private const double MaxRingRadius = 2400.0;
    private const double OrphanRowGap = 260.0;

    /// <summary>
    /// Walks ancestor <see cref="CanvasConnection"/> edges leading into <paramref name="targetItemId"/>,
    /// returning ordered <see cref="ConversationTurnInput"/> history from root ancestor down to the target card.
    /// Cycles are broken safely.
    /// </summary>
    public static IReadOnlyList<ConversationTurnInput> BuildAncestorConversationChain(
        Guid targetItemId,
        IReadOnlyList<CanvasItem> items,
        IReadOnlyList<CanvasConnection> connections,
        int maxDepth = 16)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(connections);

        var itemMap = items.ToDictionary(i => i.Id);
        if (!itemMap.TryGetValue(targetItemId, out _))
        {
            return [];
        }

        // Build reverse adjacency list: target -> list of incoming source items.
        var incoming = new Dictionary<Guid, List<CanvasConnection>>();
        foreach (CanvasConnection conn in connections)
        {
            if (!incoming.TryGetValue(conn.TargetItemId, out List<CanvasConnection>? list))
            {
                list = [];
                incoming[conn.TargetItemId] = list;
            }

            list.Add(conn);
        }

        // BFS backwards from target to collect ancestors with depth, ignoring "Reasoning" trace edges.
        var ordered = new List<(int Depth, CanvasItem Item)>();
        var visited = new HashSet<Guid> { targetItemId };
        var queue = new Queue<(Guid Id, int Depth)>();
        queue.Enqueue((targetItemId, 0));

        while (queue.Count > 0)
        {
            (Guid currentId, int depth) = queue.Dequeue();
            if (itemMap.TryGetValue(currentId, out CanvasItem? currentItem))
            {
                ordered.Add((depth, currentItem));
            }

            if (depth >= maxDepth || !incoming.TryGetValue(currentId, out List<CanvasConnection>? parents))
            {
                continue;
            }

            foreach (CanvasConnection edge in parents)
            {
                if (string.Equals(edge.Label, "Reasoning", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (visited.Add(edge.SourceItemId))
                {
                    queue.Enqueue((edge.SourceItemId, depth + 1));
                }
            }
        }

        // Reverse depth so root ancestors appear first, followed by intermediate nodes, ending at target.
        ordered.Reverse();
        var turns = new List<ConversationTurnInput>(ordered.Count);
        for (int i = 0; i < ordered.Count; i++)
        {
            CanvasItem card = ordered[i].Item;
            string body = string.IsNullOrWhiteSpace(card.TextContent) || PrivateCards.Has(card.ItemType) // a chat's answers are no source
                ? card.Title
                : $"{card.Title}\n{card.TextContent.Trim()}";

            bool looksAssistant = card.Title.StartsWith("AI", StringComparison.OrdinalIgnoreCase)
                || card.Title.StartsWith("Reply", StringComparison.OrdinalIgnoreCase)
                || card.Title.StartsWith("Branch", StringComparison.OrdinalIgnoreCase);

            string role = (i > 0 && looksAssistant && i < ordered.Count - 1) ? "assistant" : "user";
            turns.Add(new ConversationTurnInput(role, body));
        }

        return turns;
    }

    /// <summary>
    /// Computes clean non-overlapping layered/radial coordinates for a mind-map graph centered around
    /// (<paramref name="originX"/>, <paramref name="originY"/>).
    /// </summary>
    public static IReadOnlyDictionary<string, PositionedMindMapNode> ComputeMindMapLayout(
        double originX,
        double originY,
        IReadOnlyList<MindMapNodeSpec> nodes,
        IReadOnlyList<MindMapEdgeSpec> edges)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        ArgumentNullException.ThrowIfNull(edges);

        var positions = new Dictionary<string, PositionedMindMapNode>(StringComparer.OrdinalIgnoreCase);
        if (nodes.Count == 0)
        {
            return positions;
        }

        // Find root (first node with zero incoming edges, or nodes[0]).
        var incomingTargets = new HashSet<string>(edges.Select(e => e.ToKey), StringComparer.OrdinalIgnoreCase);
        MindMapNodeSpec root = nodes.FirstOrDefault(n => !incomingTargets.Contains(n.Key)) ?? nodes[0];
        positions[root.Key] = new PositionedMindMapNode(root, originX, originY);

        var childrenByParent = new Dictionary<string, List<MindMapNodeSpec>>(StringComparer.OrdinalIgnoreCase);
        var nodeMap = nodes.ToDictionary(n => n.Key, StringComparer.OrdinalIgnoreCase);
        foreach (MindMapEdgeSpec edge in edges)
        {
            if (!nodeMap.TryGetValue(edge.ToKey, out MindMapNodeSpec? child))
            {
                continue;
            }

            if (!childrenByParent.TryGetValue(edge.FromKey, out List<MindMapNodeSpec>? list))
            {
                list = [];
                childrenByParent[edge.FromKey] = list;
            }

            if (list.All(x => !x.Key.Equals(child.Key, StringComparison.OrdinalIgnoreCase)))
            {
                list.Add(child);
            }
        }

        // BFS layer placement radiating outwards; the first ring starts at the top so two children sit left and
        // right of the root (cards are wider than tall).
        var queue = new Queue<(string Key, int Level, double AngleStart, double AngleSpan)>();
        queue.Enqueue((root.Key, 0, -Math.PI / 2, 2 * Math.PI));

        while (queue.Count > 0)
        {
            (string key, int level, double angleStart, double angleSpan) = queue.Dequeue();
            if (!childrenByParent.TryGetValue(key, out List<MindMapNodeSpec>? children) || children.Count == 0)
            {
                continue;
            }

            double step = angleSpan / children.Count;

            // Grow the ring until neighbouring cards (about MinCardSpacing apart along the arc) no longer overlap.
            double radius = Math.Min(MaxRingRadius, Math.Max(340.0 + (level * 290.0), MinCardSpacing / step));
            for (int i = 0; i < children.Count; i++)
            {
                MindMapNodeSpec child = children[i];
                if (positions.ContainsKey(child.Key))
                {
                    continue;
                }

                double angle = angleStart + (step * (i + 0.5));
                double x = originX + Math.Cos(angle) * radius;
                double y = originY + Math.Sin(angle) * (radius * 0.72);
                positions[child.Key] = new PositionedMindMapNode(child, x, y);
                queue.Enqueue((child.Key, level + 1, angle - step * 0.45, step * 0.9));
            }
        }

        // Place any disconnected nodes in a row below everything already placed.
        double orphanY = positions.Values.Max(p => p.Y) + OrphanRowGap;
        int orphanIdx = 0;
        foreach (MindMapNodeSpec node in nodes)
        {
            if (!positions.ContainsKey(node.Key))
            {
                positions[node.Key] = new PositionedMindMapNode(node, originX + (orphanIdx * MinCardSpacing), orphanY);
                orphanIdx++;
            }
        }

        return positions;
    }

    /// <summary>Splits inline &lt;think&gt;...&lt;/think&gt; blocks when a model emits tags inline.</summary>
    public static (string? Reasoning, string Answer) SplitReasoningTrace(string rawText, string? explicitThinking = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitThinking))
        {
            return (explicitThinking.Trim(), rawText?.Trim() ?? string.Empty);
        }

        if (string.IsNullOrWhiteSpace(rawText))
        {
            return (null, string.Empty);
        }

        Match m = InlineThinkRegex().Match(rawText);
        if (!m.Success)
        {
            return (null, rawText.Trim());
        }

        string thought = m.Groups["thought"].Value.Trim();
        string answer = InlineThinkRegex().Replace(rawText, string.Empty).Trim();
        return (string.IsNullOrWhiteSpace(thought) ? null : thought, answer);
    }

    /// <summary>Converts a parsed JSON object into a <see cref="MindMapGraphResult"/>.</summary>
    public static MindMapGraphResult? ExtractMindMapFromJsonNode(JsonNode? root, bool repaired, int maxNodes = 12)
    {
        if (root is not JsonObject obj)
        {
            return null;
        }

        var nodes = new List<MindMapNodeSpec>();
        var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (obj["nodes"] is JsonArray nodeArr)
        {
            foreach (JsonNode? item in nodeArr)
            {
                if (nodes.Count >= maxNodes || item is not JsonObject nObj)
                {
                    continue;
                }

                string key = ReadString(nObj, "key") ?? ReadString(nObj, "id") ?? $"n{nodes.Count + 1}";
                string title = ReadString(nObj, "title") ?? ReadString(nObj, "label") ?? key;
                string content = ReadString(nObj, "content") ?? ReadString(nObj, "summary") ?? ReadString(nObj, "description") ?? title;
                string? accent = ReadString(nObj, "accent") ?? ReadString(nObj, "color");
                string? kind = ReadString(nObj, "type");

                if (seenKeys.Add(key))
                {
                    nodes.Add(new MindMapNodeSpec(key, title, content, accent, kind));
                }
            }
        }

        if (nodes.Count == 0)
        {
            return null;
        }

        var edges = new List<MindMapEdgeSpec>();
        if (obj["edges"] is JsonArray edgeArr)
        {
            foreach (JsonNode? item in edgeArr)
            {
                if (item is not JsonObject eObj)
                {
                    continue;
                }

                string? from = ReadString(eObj, "from") ?? ReadString(eObj, "source");
                string? to = ReadString(eObj, "to") ?? ReadString(eObj, "target");
                string? label = ReadString(eObj, "label");

                if (!string.IsNullOrWhiteSpace(from)
                    && !string.IsNullOrWhiteSpace(to)
                    && !string.Equals(from, to, StringComparison.OrdinalIgnoreCase)
                    && seenKeys.Contains(from)
                    && seenKeys.Contains(to))
                {
                    edges.Add(new MindMapEdgeSpec(from, to, label));
                }
            }
        }

        return new MindMapGraphResult(nodes, edges, repaired);
    }

    private static string? ReadString(JsonObject obj, string key)
    {
        if (obj.TryGetPropertyValue(key, out JsonNode? node) && node is JsonValue val && val.TryGetValue(out string? s))
        {
            return string.IsNullOrWhiteSpace(s) ? null : s.Trim();
        }

        return null;
    }

    [GeneratedRegex(@"<think>(?<thought>[\s\S]*?)</think>", RegexOptions.IgnoreCase)]
    private static partial Regex InlineThinkRegex();
}
