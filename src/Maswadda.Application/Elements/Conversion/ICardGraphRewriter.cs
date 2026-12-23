using Maswadda.Domain.Entities;

namespace Maswadda.Application.Elements.Conversion;

/// <summary>Connections to drop and connections to create when cards are replaced.</summary>
public sealed record EdgeRewrite(IReadOnlyList<CanvasConnection> Removed, IReadOnlyList<CanvasConnection> Added)
{
    public static EdgeRewrite None { get; } = new([], []);
}

/// <summary>
/// Re-points connection lines when cards are replaced by other cards (combine many → one, split one → many, merge of
/// near-duplicates): every line touching a replaced card moves to its replacement(s), keeping label and style; lines
/// between two replaced cards, self-loops and duplicates are dropped.
/// </summary>
// WAVE2-MERGE: unify with K1's merge/edge re-pointing (near-duplicate finder & merge, L3.15) — there must be ONE shared
// service; K1's merge should call Repoint(connections, duplicates, [survivor]).
public interface ICardGraphRewriter
{
    /// <param name="boardConnections">Every connection on the board.</param>
    /// <param name="replacedIds">Cards that go away (or hand their lines over).</param>
    /// <param name="replacementIds">Cards that receive the lines; each line is copied to every replacement.</param>
    /// <param name="now">Creation time for the new connections.</param>
    EdgeRewrite Repoint(
        IReadOnlyList<CanvasConnection> boardConnections,
        IReadOnlyCollection<Guid> replacedIds,
        IReadOnlyList<Guid> replacementIds,
        DateTimeOffset now);
}

/// <summary>Default <see cref="ICardGraphRewriter"/>.</summary>
public sealed class CardGraphRewriter : ICardGraphRewriter
{
    public EdgeRewrite Repoint(
        IReadOnlyList<CanvasConnection> boardConnections,
        IReadOnlyCollection<Guid> replacedIds,
        IReadOnlyList<Guid> replacementIds,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(boardConnections);
        ArgumentNullException.ThrowIfNull(replacedIds);
        ArgumentNullException.ThrowIfNull(replacementIds);
        var replaced = replacedIds.ToHashSet();
        if (replaced.Count == 0)
        {
            return EdgeRewrite.None;
        }

        var removed = new List<CanvasConnection>();
        var added = new List<CanvasConnection>();
        var existingPairs = boardConnections
            .Where(c => !replaced.Contains(c.SourceItemId) && !replaced.Contains(c.TargetItemId))
            .Select(c => (c.SourceItemId, c.TargetItemId))
            .ToHashSet();

        foreach (CanvasConnection connection in boardConnections)
        {
            bool sourceReplaced = replaced.Contains(connection.SourceItemId);
            bool targetReplaced = replaced.Contains(connection.TargetItemId);
            if (!sourceReplaced && !targetReplaced)
            {
                continue;
            }

            removed.Add(connection);
            if (sourceReplaced && targetReplaced)
            {
                continue;
            }

            foreach (Guid replacement in replacementIds)
            {
                Guid source = sourceReplaced ? replacement : connection.SourceItemId;
                Guid target = targetReplaced ? replacement : connection.TargetItemId;
                if (source == target || !existingPairs.Add((source, target)))
                {
                    continue;
                }

                added.Add(CanvasConnection.Create(connection.BoardId, source, target, now, connection.Label, connection.Style));
            }
        }

        return new EdgeRewrite(removed, added);
    }
}
