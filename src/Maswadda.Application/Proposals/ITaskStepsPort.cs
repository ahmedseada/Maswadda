using Maswadda.Application.Ports;

namespace Maswadda.Application.Proposals;

/// <summary>Proposes the steps of a task (O11). Nothing is written: the user ticks and edits the steps first.</summary>
public interface ITaskStepsPort
{
    /// <param name="task">The task's text.</param>
    /// <param name="context">What it belongs to (its list's name, or the card's own text); may be empty.</param>
    Task<AiResult<IReadOnlyList<string>>> ProposeStepsAsync(string task, string? context, CancellationToken ct = default);
}
