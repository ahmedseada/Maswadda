namespace Maswadda.Application.CodeCheck;

/// <summary>Language family of a parsed error or stack trace.</summary>
public enum TraceLanguage
{
    Unknown = 0,
    DotNet = 1,
    Python = 2,
    JavaScript = 3,
    Java = 4,
    Rust = 5
}

/// <summary>What kind of failure a <see cref="ParsedError"/> describes.</summary>
public enum ParsedErrorKind
{
    /// <summary>A runtime exception with a stack trace.</summary>
    Exception = 0,

    /// <summary>A compiler or build error (CS1002, TS2322, E0382...).</summary>
    CompileError = 1,

    /// <summary>A Rust panic.</summary>
    Panic = 2
}

/// <summary>One parsed stack frame. <see cref="FilePath"/> and <see cref="Line"/> are null when the trace has none.</summary>
public sealed record StackFrameRef(
    string? FilePath,
    int? Line,
    int? Column,
    string? Method,
    TraceLanguage Language,
    bool IsExternal,
    string RawLine)
{
    /// <summary>"path:line" (or the method when there is no file), for display and prompts.</summary>
    public string Location => FilePath is null
        ? Method ?? RawLine.Trim()
        : Line is null ? FilePath : $"{FilePath}:{Line}";
}

/// <summary>An error message with its parsed frames, innermost (failing) frame first.</summary>
public sealed record ParsedError(
    TraceLanguage Language,
    ParsedErrorKind Kind,
    string? ErrorType,
    string Message,
    string? Code,
    IReadOnlyList<StackFrameRef> Frames)
{
    /// <summary>The innermost frame that belongs to the user's code and has a file, if any.</summary>
    public StackFrameRef? TopUserFrame =>
        Frames.FirstOrDefault(f => !f.IsExternal && f.FilePath is not null)
        ?? Frames.FirstOrDefault(f => f.FilePath is not null);

    /// <summary>"Type: message" (or the compiler code and message).</summary>
    public string Headline
    {
        get
        {
            string type = ErrorType ?? Code ?? "Error";
            if (Code is not null && ErrorType is not null && !string.Equals(Code, ErrorType, StringComparison.Ordinal))
            {
                type = $"{ErrorType} {Code}";
            }

            return string.IsNullOrWhiteSpace(Message) ? type : $"{type}: {Message}";
        }
    }
}

/// <summary>A piece of code taken from a fenced block, a Code card or detected in pasted text.</summary>
public sealed record CodeSnippet(
    string Code,
    string Language,
    string? Title = null,
    Guid? SourceCardId = null,
    int StartLine = 1);

/// <summary>A file referenced by a stack frame or the text, resolved (or not) inside the linked folders.</summary>
public sealed record ResolvedFileExcerpt(
    string RequestedPath,
    string? FullPath,
    string? RelativePath,
    int? FocusLine,
    int StartLine,
    IReadOnlyList<string> Lines,
    string Language,
    string? Problem)
{
    public bool IsResolved => FullPath is not null && Problem is null;

    public int EndLine => Lines.Count == 0 ? StartLine : StartLine + Lines.Count - 1;

    /// <summary>The path to show: relative to its linked folder when known.</summary>
    public string DisplayPath => RelativePath ?? RequestedPath;
}

/// <summary>Where a goal or the acceptance criteria came from.</summary>
public enum PacketFieldSource
{
    /// <summary>Written explicitly in the input (a "Goal:" line, a task list, an "Acceptance criteria" section...).</summary>
    Explicit = 0,

    /// <summary>Drafted by the local tiny model.</summary>
    DraftedByModel = 1,

    /// <summary>Drafted by built-in rules because no model was available.</summary>
    DraftedByRules = 2,

    /// <summary>Typed or edited by the user in the Checker panel.</summary>
    EditedByUser = 3,

    /// <summary>Nothing was found or drafted yet.</summary>
    Missing = 4
}

/// <summary>Where the packet's input came from.</summary>
public enum CodeTaskOrigin
{
    PastedText = 0,
    SelectedCards = 1,
    WholePad = 2
}

/// <summary>
/// Structured, UI-free description of a coding task: the goal, errors and stack frames, code, referenced files with
/// excerpts, constraints and acceptance criteria. Built without any model by <see cref="CodeTaskPacketBuilder"/>; shared
/// by the checker, the Claude Code prompt, the snippet writer and future <see cref="ICodeTaskExecutor"/>s.
/// </summary>
public sealed record CodeTaskPacket
{
    public string Goal { get; init; } = string.Empty;
    public PacketFieldSource GoalSource { get; init; } = PacketFieldSource.Missing;
    public IReadOnlyList<ParsedError> Errors { get; init; } = [];
    public IReadOnlyList<CodeSnippet> Snippets { get; init; } = [];
    public IReadOnlyList<ResolvedFileExcerpt> Files { get; init; } = [];
    public IReadOnlyList<string> Constraints { get; init; } = [];
    public IReadOnlyList<string> AcceptanceCriteria { get; init; } = [];
    public PacketFieldSource CriteriaSource { get; init; } = PacketFieldSource.Missing;
    public IReadOnlyList<string> LinkedFolders { get; init; } = [];

    /// <summary>
    /// The repo the task targets (where executors stage and apply changes): one of <see cref="LinkedFolders"/>, the first
    /// by default, chosen by the user in the Checker. Null when no folder is linked.
    /// </summary>
    public string? TargetRepoFolder { get; init; }
    public IReadOnlyList<Guid> SourceCardIds { get; init; } = [];
    public CodeTaskOrigin Origin { get; init; } = CodeTaskOrigin.PastedText;
    public string? PadTitle { get; init; }

    /// <summary>Prose that was not code, an error or a labelled section (kept for context).</summary>
    public string Notes { get; init; } = string.Empty;

    /// <summary>Things the builder noticed (unresolved files, trimmed input...), shown in the preview.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    public bool HasCode => Snippets.Count > 0 || Files.Any(f => f.IsResolved);

    public bool IsEmpty => string.IsNullOrWhiteSpace(Goal) && Errors.Count == 0 && Snippets.Count == 0 && Files.Count == 0
                           && string.IsNullOrWhiteSpace(Notes) && AcceptanceCriteria.Count == 0;

    /// <summary>Number of distinct code sources (resolved files plus snippets).</summary>
    public int CodeSourceCount => Files.Count(f => f.IsResolved) + Snippets.Count;

    /// <summary>True when the code spans more than one file or snippet.</summary>
    public bool IsMultiFile => CodeSourceCount > 1;

    /// <summary>Characters of code, excerpts, errors and text: a model-free size measure.</summary>
    public int ContentChars =>
        Goal.Length + Notes.Length
        + Errors.Sum(e => e.Message.Length + e.Frames.Sum(f => f.RawLine.Length))
        + Snippets.Sum(s => s.Code.Length)
        + Files.Sum(f => f.Lines.Sum(l => l.Length + 1))
        + Constraints.Sum(c => c.Length) + AcceptanceCriteria.Sum(c => c.Length);

    /// <summary>Rough token estimate (about 3.5 characters per token for code).</summary>
    public int EstimatedTokens => (int)Math.Ceiling(ContentChars / 3.5);

    /// <summary>The repo-relative path for a frame's file when it was resolved, else the path as written in the trace.</summary>
    public string DisplayPathFor(StackFrameRef frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        return Files.FirstOrDefault(f => f.IsResolved && string.Equals(f.RequestedPath, frame.FilePath, StringComparison.OrdinalIgnoreCase))?.DisplayPath
               ?? frame.FilePath ?? frame.Location;
    }

    /// <summary>"path:line" for a frame, repo-relative when resolved.</summary>
    public string DisplayLocationFor(StackFrameRef frame) =>
        frame.FilePath is null ? frame.Location : frame.Line is int line ? $"{DisplayPathFor(frame)}:{line}" : DisplayPathFor(frame);
}
