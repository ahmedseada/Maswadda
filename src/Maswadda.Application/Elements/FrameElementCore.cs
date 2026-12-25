using Maswadda.Domain.ValueObjects;

namespace Maswadda.Application.Elements;

/// <summary>Persisted data of a Frame element (the frame's title is the card title; its bounds are the card bounds).</summary>
public sealed record FrameElementData
{
    /// <summary>Optional subtitle under the frame header. A migrated SectionHeader's text lands here.</summary>
    public string? Description { get; init; }

    /// <summary>Tint of the frame region (hex such as "#3B82F6"); null uses the card accent/theme colour.</summary>
    public string? FillColor { get; init; }

    /// <summary>Cards hidden while the frame is folded; restored on unfold and kept across reloads.</summary>
    public IReadOnlyList<Guid> CollapsedChildIds { get; init; } = [];
}

/// <summary>An item on the board as frame geometry sees it.</summary>
public readonly record struct FrameLayoutItem(Guid Id, CanvasRect Bounds);

/// <summary>
/// Frame element core: a titled region that groups the cards inside it. Moving the frame moves its members
/// (<see cref="GetMembers"/>), folding hides them (<see cref="Fold"/>/<see cref="Unfold"/>) and old SectionHeader
/// content loads as the frame's description.
/// </summary>
public sealed partial class FrameElementCore : ElementCoreBase<FrameElementData>
{
    public const double DefaultWidth = 640;
    public const double DefaultHeight = 420;
    public const double DefaultPadding = 24;
    public const double DefaultHeaderHeight = 44;

    public FrameElementCore(FrameElementData? data = null)
        : base(data ?? new FrameElementData())
    {
    }

    /// <summary>Loads stored content; plain text (a legacy SectionHeader body) becomes the description.</summary>
    public static FrameElementCore Load(string? stored) =>
        new(LoadData(stored, () => new FrameElementData(), FromLegacySectionText));

    /// <summary>The SectionHeader → Frame migration of the card text.</summary>
    public static FrameElementData FromLegacySectionText(string? sectionText) =>
        new() { Description = string.IsNullOrWhiteSpace(sectionText) ? null : sectionText.Trim() };

    public string? Description => Data.Description;

    public string? FillColor => Data.FillColor;

    /// <summary>True while folded children are being held hidden.</summary>
    public bool HasHiddenChildren => Data.CollapsedChildIds.Count > 0;

    public void SetDescription(string? description) =>
        Data = Data with { Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim() };

    public void SetFillColor(string? fillColor) =>
        Data = Data with { FillColor = string.IsNullOrWhiteSpace(fillColor) ? null : fillColor.Trim() };

    /// <summary>
    /// True when <paramref name="item"/> belongs to a frame with <paramref name="frame"/> bounds: its centre lies inside the
    /// frame and it is smaller than the frame (so two overlapping frames never capture each other).
    /// </summary>
    public static bool Contains(CanvasRect frame, CanvasRect item) =>
        item.CenterX >= frame.X && item.CenterX <= frame.Right &&
        item.CenterY >= frame.Y && item.CenterY <= frame.Bottom &&
        item.Width * item.Height < frame.Width * frame.Height;

    /// <summary>The items inside the frame, including nested frames and their contents. The frame itself is excluded.</summary>
    public static IReadOnlyList<Guid> GetMembers(Guid frameId, CanvasRect frameBounds, IEnumerable<FrameLayoutItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        return items
            .Where(i => i.Id != frameId && Contains(frameBounds, i.Bounds))
            .Select(i => i.Id)
            .ToList();
    }

    /// <summary>Bounds for a new frame that wraps <paramref name="itemBounds"/> with padding and room for the header.</summary>
    public static CanvasRect BoundsAround(
        IEnumerable<CanvasRect> itemBounds,
        double padding = DefaultPadding,
        double headerHeight = DefaultHeaderHeight)
    {
        ArgumentNullException.ThrowIfNull(itemBounds);
        List<CanvasRect> rects = itemBounds.ToList();
        if (rects.Count == 0)
        {
            throw new ArgumentException("At least one item is needed to frame a selection.", nameof(itemBounds));
        }

        double left = rects.Min(r => r.X) - padding;
        double top = rects.Min(r => r.Y) - padding - headerHeight;
        double right = rects.Max(r => r.Right) + padding;
        double bottom = rects.Max(r => r.Bottom) + padding;
        return CanvasRect.Create(left, top, right - left, bottom - top);
    }

    /// <summary>A z-index that places the frame behind all of its members.</summary>
    public static int ZIndexBehind(IEnumerable<int> memberZIndexes, int currentZIndex)
    {
        ArgumentNullException.ThrowIfNull(memberZIndexes);
        List<int> z = memberZIndexes.ToList();
        return z.Count == 0 ? currentZIndex : Math.Min(currentZIndex, z.Min() - 1);
    }

    /// <summary>Folds the frame: remembers and returns the members to hide. Call with the frame's expanded bounds.</summary>
    public IReadOnlyList<Guid> Fold(Guid frameId, CanvasRect expandedBounds, IEnumerable<FrameLayoutItem> items)
    {
        IReadOnlyList<Guid> members = GetMembers(frameId, expandedBounds, items);
        Data = Data with { CollapsedChildIds = members };
        return members;
    }

    /// <summary>Unfolds the frame: returns the members to show again and forgets them.</summary>
    public IReadOnlyList<Guid> Unfold()
    {
        IReadOnlyList<Guid> members = Data.CollapsedChildIds;
        Data = Data with { CollapsedChildIds = [] };
        return members;
    }

    /// <summary>Drops deleted items from the hidden set so they are not "restored" later.</summary>
    public void ForgetItems(IEnumerable<Guid> removedItemIds)
    {
        ArgumentNullException.ThrowIfNull(removedItemIds);
        HashSet<Guid> removed = [.. removedItemIds];
        if (Data.CollapsedChildIds.Any(removed.Contains))
        {
            Data = Data with { CollapsedChildIds = Data.CollapsedChildIds.Where(id => !removed.Contains(id)).ToList() };
        }
    }

    /// <summary>For a copied frame: hides the copies of the cards instead of the originals. Cards that were not copied are dropped.</summary>
    public void PointAtCopies(IReadOnlyDictionary<Guid, Guid> copyOf)
    {
        ArgumentNullException.ThrowIfNull(copyOf);
        Data = Data with { CollapsedChildIds = [.. Data.CollapsedChildIds.Where(copyOf.ContainsKey).Select(id => copyOf[id])] };
    }

    /// <summary>Every item hidden by a folded frame, for hiding cards when a board loads.</summary>
    public static IReadOnlySet<Guid> GetHiddenItemIds(IEnumerable<FrameElementCore> frames)
    {
        ArgumentNullException.ThrowIfNull(frames);
        HashSet<Guid> hidden = [];
        foreach (FrameElementCore frame in frames)
        {
            hidden.UnionWith(frame.Data.CollapsedChildIds);
        }

        return hidden;
    }

    public override string ToPlainText() => Description ?? string.Empty;

    /// <summary>Frame text followed by its members' plain text, one block each.</summary>
    public string ToPlainText(IEnumerable<string> memberPlainTexts) =>
        JoinBlocks(ToPlainText(), memberPlainTexts);

    public override string ToMarkdown(string title) =>
        (MarkdownBlocks.Heading(title) + (Description ?? string.Empty)).TrimEnd();

    /// <summary>The frame heading and description followed by each member's Markdown.</summary>
    public string ToMarkdown(string title, IEnumerable<string> memberMarkdown) =>
        JoinBlocks(ToMarkdown(title), memberMarkdown);

    private static string JoinBlocks(string head, IEnumerable<string> blocks)
    {
        ArgumentNullException.ThrowIfNull(blocks);
        IEnumerable<string> all = new[] { head }.Concat(blocks).Where(b => !string.IsNullOrWhiteSpace(b)).Select(b => b.TrimEnd());
        return string.Join("\n\n", all);
    }
}
