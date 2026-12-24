using Maswadda.Application.Ports;

namespace Maswadda.Application.Proposals;

/// <summary>Something somebody still has to do.</summary>
/// <param name="What">The action.</param>
/// <param name="Who">The person, in the note's own words; null when the note names nobody.</param>
/// <param name="When">The note's own date words ("Thursday"), not a date; null when it has none.</param>
public sealed record ActionItem(string What, string? Who, string? When);

/// <summary>Finds the action items of a note (W9). A name or date that is not in the note is left out.</summary>
public interface IActionItemsPort
{
    /// <param name="progress">Told which part of a long note is being read.</param>
    Task<AiResult<IReadOnlyList<ActionItem>>> FindAsync(string note, IProgress<string>? progress = null, CancellationToken ct = default);
}
