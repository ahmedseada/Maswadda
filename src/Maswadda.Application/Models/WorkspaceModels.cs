using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.Application.Models;

/// <summary>Complete hydrated state of a scratchpad board.</summary>
public sealed record BoardSnapshot(
    Board Board,
    IReadOnlyList<CanvasItem> Items,
    IReadOnlyList<CanvasConnection> Connections);

/// <summary>Full-text search hit across boards and items.</summary>
public sealed record SearchMatch(
    Guid ItemId,
    Guid BoardId,
    string BoardTitle,
    string ItemTitle,
    CanvasItemType ItemType,
    string? Snippet);

/// <summary>Supported in-app preview modes.</summary>
public enum PreviewKind
{
    None = 0,
    Text = 1,
    Image = 2,
    Audio = 3,
    Video = 4,
    Pdf = 5,
    Web = 6
}

/// <summary>Resolved quick-preview metadata for a canvas item.</summary>
public sealed record PreviewDescriptor(
    PreviewKind Kind,
    bool IsSupported,
    string Title,
    string? ResolvedPath,
    string? TextContent,
    string? StatusMessage = null);
