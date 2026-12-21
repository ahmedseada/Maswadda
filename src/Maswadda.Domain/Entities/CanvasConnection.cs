using Maswadda.Domain.Enums;

namespace Maswadda.Domain.Entities;

/// <summary>Mind-map edge linking two items on the same scratchpad board.</summary>
public sealed class CanvasConnection
{
    private CanvasConnection(
        Guid id,
        Guid boardId,
        Guid sourceItemId,
        Guid targetItemId,
        string? label,
        ConnectionStyle style,
        DateTimeOffset createdAt)
    {
        Id = id;
        BoardId = boardId;
        SourceItemId = sourceItemId;
        TargetItemId = targetItemId;
        Label = label;
        Style = style;
        CreatedAt = createdAt;
    }

    public Guid Id { get; }
    public Guid BoardId { get; }
    public Guid SourceItemId { get; }
    public Guid TargetItemId { get; }
    public string? Label { get; private set; }
    public ConnectionStyle Style { get; private set; }
    public DateTimeOffset CreatedAt { get; }

    /// <summary>Creates a validated mind-map connection between two distinct items.</summary>
    public static CanvasConnection Create(
        Guid boardId,
        Guid sourceItemId,
        Guid targetItemId,
        DateTimeOffset createdAt,
        string? label = null,
        ConnectionStyle style = ConnectionStyle.Curved)
    {
        if (boardId == Guid.Empty)
        {
            throw new ArgumentException("BoardId is required.", nameof(boardId));
        }

        if (sourceItemId == Guid.Empty || targetItemId == Guid.Empty)
        {
            throw new ArgumentException("Source and target item IDs are required.");
        }

        if (sourceItemId == targetItemId)
        {
            throw new InvalidOperationException("An item cannot connect to itself.");
        }

        string? normalizedLabel = string.IsNullOrWhiteSpace(label) ? null : label.Trim();
        return new CanvasConnection(Guid.NewGuid(), boardId, sourceItemId, targetItemId, normalizedLabel, style, createdAt);
    }

    /// <summary>Restores a persisted connection.</summary>
    public static CanvasConnection Rehydrate(
        Guid id,
        Guid boardId,
        Guid sourceItemId,
        Guid targetItemId,
        string? label,
        ConnectionStyle style,
        DateTimeOffset createdAt) =>
        new(id, boardId, sourceItemId, targetItemId, label, style, createdAt);

    public void UpdateLabel(string? label) =>
        Label = string.IsNullOrWhiteSpace(label) ? null : label.Trim();

    public void SetStyle(ConnectionStyle style) => Style = style;
}
