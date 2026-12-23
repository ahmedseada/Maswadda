using Maswadda.Domain.Entities;

namespace Maswadda.Application.CardGraph;

/// <summary>Connection lines to remove and to add when card ids are substituted.</summary>
public sealed record RepointPlan(IReadOnlyList<CanvasConnection> Removed, IReadOnlyList<CanvasConnection> Added);

/// <summary>
/// Re-points connection lines when cards are replaced: every line touching a substituted card is removed and
/// recreated on its replacement(s) with the same label and style. Self-loops and exact duplicates (same source,
/// target and label as a line that already exists or was just created) are dropped.
/// </summary>
public static class ConnectionRepointer
{
    /// <summary>
    /// Plans the re-pointing. <paramref name="substitutions"/> maps an old card id to the card ids that take over its
    /// lines (one id for a merge, several for "copy to every part" splits, none to just drop its lines).
    /// </summary>
    public static RepointPlan Plan(
        IReadOnlyList<CanvasConnection> boardConnections,
        IReadOnlyDictionary<Guid, IReadOnlyList<Guid>> substitutions,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(boardConnections);
        ArgumentNullException.ThrowIfNull(substitutions);

        var removed = new List<CanvasConnection>();
        var kept = new HashSet<(Guid, Guid, string)>();
        foreach (CanvasConnection c in boardConnections)
        {
            if (substitutions.ContainsKey(c.SourceItemId) || substitutions.ContainsKey(c.TargetItemId))
            {
                removed.Add(c);
            }
            else
            {
                kept.Add(Key(c.SourceItemId, c.TargetItemId, c.Label));
            }
        }

        var added = new List<CanvasConnection>();
        foreach (CanvasConnection old in removed)
        {
            foreach (Guid source in Targets(old.SourceItemId, substitutions))
            {
                foreach (Guid target in Targets(old.TargetItemId, substitutions))
                {
                    if (source == target || !kept.Add(Key(source, target, old.Label)))
                    {
                        continue;
                    }

                    added.Add(CanvasConnection.Create(old.BoardId, source, target, now, old.Label, old.Style));
                }
            }
        }

        return new RepointPlan(removed, added);
    }

    /// <summary>Shorthand for one-to-one substitutions (merges).</summary>
    public static RepointPlan Plan(
        IReadOnlyList<CanvasConnection> boardConnections,
        IReadOnlyDictionary<Guid, Guid> substitutions,
        DateTimeOffset now) =>
        Plan(
            boardConnections,
            substitutions.ToDictionary(kv => kv.Key, kv => (IReadOnlyList<Guid>)[kv.Value]),
            now);

    private static IReadOnlyList<Guid> Targets(Guid id, IReadOnlyDictionary<Guid, IReadOnlyList<Guid>> substitutions) =>
        substitutions.TryGetValue(id, out IReadOnlyList<Guid>? replacements) ? replacements : [id];

    private static (Guid, Guid, string) Key(Guid source, Guid target, string? label) =>
        (source, target, CardMergeRules.Normalize(label));
}
