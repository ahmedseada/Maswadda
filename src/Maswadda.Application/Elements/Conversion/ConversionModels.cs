using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.Application.Elements.Conversion;

/// <summary>How well content survives a conversion.</summary>
public enum ConversionFidelity
{
    /// <summary>Everything is kept (✔).</summary>
    Lossless = 0,

    /// <summary>Converts, but something is dropped (◐); the losses are shown before applying.</summary>
    Lossy = 1,

    /// <summary>Not offered (✖); the reason is shown on the greyed-out entry.</summary>
    Unsupported = 2
}

/// <summary>One entry of a "Convert to ▸", "Combine into ▸" or "Each piece as ▸" menu.</summary>
/// <param name="Target">The element type to convert to.</param>
/// <param name="DisplayName">Menu text.</param>
/// <param name="Fidelity">Lossless, lossy or unsupported.</param>
/// <param name="Reason">Why it is unsupported (greyed-out tooltip).</param>
/// <param name="Losses">What a lossy conversion drops (warning before applying).</param>
/// <param name="Preview">The first lines of the result, for the live preview.</param>
public sealed record ConversionOption(
    CanvasItemType Target,
    string DisplayName,
    ConversionFidelity Fidelity,
    string? Reason,
    IReadOnlyList<string> Losses,
    string Preview)
{
    public bool IsAvailable => Fidelity != ConversionFidelity.Unsupported;

    /// <summary>"✔ lossless", "◐ lossy" or "✖".</summary>
    public string StatusLabel => Fidelity switch
    {
        ConversionFidelity.Lossless => "✔",
        ConversionFidelity.Lossy => "◐ lossy",
        _ => "✖"
    };

    public static ConversionOption Unsupported(CanvasItemType target, string displayName, string reason) =>
        new(target, displayName, ConversionFidelity.Unsupported, reason, [], string.Empty);
}

/// <summary>A planned, not yet applied conversion: the undoable change plus what to tell the user.</summary>
/// <param name="Change">The board change (apply it; apply <see cref="CardGraphChange.Invert"/> to undo).</param>
/// <param name="Summary">Short label for the undo entry and the confirmation toast, e.g. "Convert to Task list".</param>
/// <param name="Warnings">Losses and skipped cards, shown before/after applying.</param>
/// <param name="ResultItemIds">Cards to select after applying.</param>
/// <param name="FailureReason">Why nothing can be done; null when the plan is usable.</param>
public sealed record ConversionPlan(
    CardGraphChange Change,
    string Summary,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<Guid> ResultItemIds,
    string? FailureReason = null)
{
    public bool Succeeded => FailureReason is null && !Change.IsEmpty;

    public static ConversionPlan Failed(string reason) => new(CardGraphChange.None, string.Empty, [], [], reason);
}

/// <summary>The board facts a plan needs: existing connection lines and the next free z-index.</summary>
public sealed record ConversionBoardContext(IReadOnlyList<CanvasConnection> Connections, int NextZIndex);

/// <summary>Options of "Split into cards".</summary>
/// <param name="Mode">Lines, paragraphs or items.</param>
/// <param name="PieceType">Type of every piece; null picks per piece (links become Link cards, the rest Notes or lists).</param>
/// <param name="ConnectToSource">Draw a line from the original card to each piece (only when the original is kept).</param>
/// <param name="KeepSource">Keep the original card; otherwise the pieces replace it and inherit its connection lines.</param>
public sealed record SplitOptions(SplitMode Mode, CanvasItemType? PieceType = null, bool ConnectToSource = true, bool KeepSource = true);

/// <summary>Options of "Combine into".</summary>
/// <param name="KeepOriginals">Keep the selected cards; otherwise they are replaced and their lines move to the new card.</param>
public sealed record CombineOptions(bool KeepOriginals = false);

/// <summary>Options of "Selected text to new card".</summary>
/// <param name="MoveOutOfSource">Remove the selected text from the original card (otherwise it is copied).</param>
/// <param name="LeaveLink">Leave a "↗ title" pointer line where the text was and connect the two cards.</param>
public sealed record SelectionOptions(bool MoveOutOfSource = true, bool LeaveLink = true);

/// <summary>What a split would produce, for the menu tooltip.</summary>
public sealed record SplitPreview(int PieceCount, IReadOnlyList<string> PieceTitles, string? Reason)
{
    public bool IsAvailable => Reason is null && PieceCount >= 2;
}
