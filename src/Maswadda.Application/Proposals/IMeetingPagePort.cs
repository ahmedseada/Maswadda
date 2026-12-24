using Maswadda.Application.Ports;

namespace Maswadda.Application.Proposals;

public enum MeetingItemKind
{
    /// <summary>A line of the summary.</summary>
    Point,
    Decision,
    Task
}

/// <summary>One line of a meeting page.</summary>
/// <param name="Who">A task's person, in the words of the recording; null when none was named.</param>
/// <param name="When">A task's date words as they were said; null when there are none.</param>
/// <param name="At">When it was said; null when the model gave no moment that fits.</param>
public sealed record MeetingItem(MeetingItemKind Kind, string Text, string? Who, string? When, TimeSpan? At);

/// <summary>Writes the page of a recorded meeting: summary, decisions and tasks (V9).</summary>
public interface IMeetingPagePort
{
    /// <param name="progress">Told the step, and which part of a long recording is being read.</param>
    Task<AiResult<IReadOnlyList<MeetingItem>>> WriteAsync(string audioPath, IProgress<string>? progress = null, CancellationToken ct = default);
}
