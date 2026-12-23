namespace Maswadda.Application.StagedWriting;

// WAVE2-MERGE: bind to J's packet and ICodeTaskExecutor. Agent J (task-checker) owns the real task packet, its
// extractor and the ICodeTaskExecutor extension point. These minimal shapes let the staged writer (agent P) work on its
// own; at merge, replace CodeTaskPacket with J's packet type (or add an adapter) and register
// StagedWriterTaskExecutor (src/Maswadda.App/StagedWriting) with J's executor list instead of this interface.

/// <summary>One piece of context that came with a task (a card on the pad, a log, an error).</summary>
/// <param name="Title">Card or source title.</param>
/// <param name="Kind">Where it came from, e.g. "Code", "Text", "TaskList".</param>
/// <param name="Text">Its plain text.</param>
/// <param name="IsSecret">True for Secret cards: never written into a prompt or a review bundle.</param>
public sealed record CodeTaskContextItem(string Title, string Kind, string Text, bool IsSecret = false);

/// <summary>A coding task: what to build, how to check it, and the context that came with it.</summary>
/// <param name="Title">Short title.</param>
/// <param name="Prompt">The task in the user's words.</param>
/// <param name="AcceptanceCriteria">How to tell the task is done, one item per entry.</param>
/// <param name="Context">Supporting context (Secret items are kept here only so callers can see they were skipped).</param>
/// <param name="BoardId">The pad the task came from, when any.</param>
/// <param name="SourceItemId">The card the task came from, when any.</param>
public sealed record CodeTaskPacket(
    string Title,
    string Prompt,
    IReadOnlyList<string> AcceptanceCriteria,
    IReadOnlyList<CodeTaskContextItem> Context,
    Guid? BoardId = null,
    Guid? SourceItemId = null)
{
    public static CodeTaskPacket Empty { get; } = new(string.Empty, string.Empty, [], []);

    /// <summary>Context items that may be shown to a model or written into a review bundle (Secret items removed).</summary>
    public IReadOnlyList<CodeTaskContextItem> ShareableContext => Context.Where(c => !c.IsSecret).ToList();
}

/// <summary>What happened when an executor was asked to start on a task.</summary>
public sealed record CodeTaskExecutionStart(bool Started, string Message);

/// <summary>
/// A way to carry out a coding task (minimal stand-in for J's extension point). Executors never act on their own: Start
/// only opens the executor's UI with the task, and every later step is started and approved by the user.
/// </summary>
public interface ICodeTaskExecutor
{
    /// <summary>Stable id, e.g. "staged-writer".</summary>
    string Id { get; }

    /// <summary>Menu label.</summary>
    string DisplayName { get; }

    /// <summary>One-line tooltip.</summary>
    string Description { get; }

    /// <summary>Opens the executor for <paramref name="packet"/> on <paramref name="targetFolder"/> (null: the user picks one).</summary>
    Task<CodeTaskExecutionStart> StartAsync(CodeTaskPacket packet, string? targetFolder, CancellationToken ct = default);
}
