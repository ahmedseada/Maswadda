namespace Maswadda.Application.CodeCheck;

/// <summary>Kind of one input to the packet builder (pasted text or a card).</summary>
public enum CodeTaskSourceKind
{
    /// <summary>Free text: an error, a task description, notes, fenced or unfenced code.</summary>
    Text = 0,

    /// <summary>A Code card: the whole text is code in <see cref="CodeTaskSource.Language"/>.</summary>
    Code = 1,

    /// <summary>A task-list card: its rows are acceptance criteria and its title may be the goal.</summary>
    TaskList = 2,

    /// <summary>A file card: its path is a referenced file (read only if it is inside a linked folder).</summary>
    File = 3
}

/// <summary>One input to <see cref="CodeTaskPacketBuilder"/>.</summary>
public sealed record CodeTaskSource(
    CodeTaskSourceKind Kind,
    string Text,
    string? Title = null,
    string? Language = null,
    Guid? CardId = null,
    string? FilePath = null);

/// <summary>Everything the builder needs: the inputs and the pad's linked repo folders.</summary>
public sealed record CodeTaskBuildRequest(
    IReadOnlyList<CodeTaskSource> Sources,
    IReadOnlyList<string> LinkedFolders,
    CodeTaskOrigin Origin = CodeTaskOrigin.PastedText,
    string? PadTitle = null,
    string? TargetRepoFolder = null);

/// <summary>
/// Builds a <see cref="CodeTaskPacket"/> from pasted text and cards without any model: parses errors and stack frames,
/// extracts code and labelled sections, and reads excerpts of referenced files through the read-only
/// <see cref="IRepoFileReader"/>. Missing goals and criteria stay <see cref="PacketFieldSource.Missing"/> for the
/// <see cref="CodeTaskGoalDrafter"/>.
/// </summary>
public sealed class CodeTaskPacketBuilder
{
    /// <summary>Most file excerpts one packet holds.</summary>
    public const int MaxFiles = 8;

    /// <summary>Most user frames per error whose files are read.</summary>
    public const int MaxFramesPerError = 3;

    /// <summary>Lines read either side of a referenced line.</summary>
    public const int ExcerptContextLines = 8;

    /// <summary>Characters of snippet code kept in total (the rest is trimmed with a warning).</summary>
    public const int MaxSnippetChars = 60_000;

    private static readonly HashSet<string> GenericTitles = new(StringComparer.OrdinalIgnoreCase)
    {
        "Task Checklist", "Task List", "Tasks", "Checklist", "TaskList", "To do", "Todo", "Note", "Quick Text", "AI Note",
        "Code Snippet", "Bullet List", "List", "Untitled"
    };

    private readonly IRepoFileReader _files;

    public CodeTaskPacketBuilder(IRepoFileReader files)
    {
        _files = files ?? throw new ArgumentNullException(nameof(files));
    }

    /// <summary>Builds the packet. Never throws for bad input; problems are reported in <see cref="CodeTaskPacket.Warnings"/>.</summary>
    public CodeTaskPacket Build(CodeTaskBuildRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        string? goal = null;
        var errors = new List<ParsedError>();
        var snippets = new List<CodeSnippet>();
        var constraints = new List<string>();
        var criteria = new List<string>();
        var notes = new List<string>();
        var mentions = new List<FileMention>();
        var warnings = new List<string>();
        var cardIds = new List<Guid>();

        foreach (CodeTaskSource source in request.Sources)
        {
            if (source.CardId is Guid id && !cardIds.Contains(id))
            {
                cardIds.Add(id);
            }

            switch (source.Kind)
            {
                case CodeTaskSourceKind.Code:
                {
                    string language = CodeLanguageDetector.Normalize(source.Language);
                    if (language == CodeLanguageDetector.PlainText)
                    {
                        // A "text" code card often holds a log or stack trace.
                        IReadOnlyList<ParsedError> logErrors = StackTraceParser.Parse(source.Text);
                        if (logErrors.Count > 0)
                        {
                            errors.AddRange(logErrors);
                            break;
                        }

                        language = CodeLanguageDetector.Detect(source.Text);
                    }
                    else if (CodeLanguageDetector.Resolve(language, source.Text) is var actual && actual != language)
                    {
                        warnings.Add($"The card \"{source.Title ?? "Code"}\" is set to {language}, but its code is {actual}: it is handled as {actual}.");
                        language = actual;
                    }

                    if (!string.IsNullOrWhiteSpace(source.Text))
                    {
                        snippets.Add(new CodeSnippet(source.Text.TrimEnd(), language, source.Title, source.CardId));
                    }

                    break;
                }

                case CodeTaskSourceKind.TaskList:
                {
                    criteria.AddRange(CodeTaskTextParser.ParseTaskListItems(source.Text));
                    if (goal is null && !string.IsNullOrWhiteSpace(source.Title) && !GenericTitles.Contains(source.Title.Trim()))
                    {
                        goal = source.Title.Trim();
                    }

                    break;
                }

                case CodeTaskSourceKind.File:
                {
                    if (!string.IsNullOrWhiteSpace(source.FilePath))
                    {
                        mentions.Add(new FileMention(source.FilePath, null));
                    }

                    break;
                }

                default:
                {
                    errors.AddRange(StackTraceParser.Parse(source.Text));
                    ParsedTaskText parsed = CodeTaskTextParser.Parse(source.Text, source.CardId, source.Title);
                    goal ??= parsed.Goal;
                    constraints.AddRange(parsed.Constraints);
                    criteria.AddRange(parsed.AcceptanceCriteria);
                    snippets.AddRange(parsed.Snippets);
                    mentions.AddRange(parsed.FileMentions);
                    if (parsed.Notes.Length > 0)
                    {
                        notes.Add(parsed.Notes);
                    }

                    break;
                }
            }
        }

        errors = DedupeErrors(errors);
        snippets = TrimSnippets(snippets, warnings);

        IReadOnlyList<string> roots = request.LinkedFolders
            .Where(f => !string.IsNullOrWhiteSpace(f))
            .Select(f => f.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        IReadOnlyList<ResolvedFileExcerpt> files = ResolveFiles(errors, mentions, roots, warnings);

        return new CodeTaskPacket
        {
            Goal = goal ?? string.Empty,
            GoalSource = goal is null ? PacketFieldSource.Missing : PacketFieldSource.Explicit,
            Errors = errors,
            Snippets = snippets,
            Files = files,
            Constraints = constraints.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            AcceptanceCriteria = criteria.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            CriteriaSource = criteria.Count == 0 ? PacketFieldSource.Missing : PacketFieldSource.Explicit,
            LinkedFolders = roots,
            TargetRepoFolder = request.TargetRepoFolder is { } target && roots.Contains(target, StringComparer.OrdinalIgnoreCase)
                ? target
                : roots.FirstOrDefault(),
            SourceCardIds = cardIds,
            Origin = request.Origin,
            PadTitle = request.PadTitle,
            Notes = string.Join("\n\n", notes).Trim(),
            Warnings = warnings
        };
    }

    private IReadOnlyList<ResolvedFileExcerpt> ResolveFiles(
        IReadOnlyList<ParsedError> errors,
        IReadOnlyList<FileMention> mentions,
        IReadOnlyList<string> roots,
        List<string> warnings)
    {
        var wanted = new List<(string Path, int? Line)>();
        foreach (ParsedError error in errors)
        {
            IEnumerable<StackFrameRef> userFrames = error.Frames.Where(f => f.FilePath is not null && !f.IsExternal).Take(MaxFramesPerError);
            List<StackFrameRef> picked = userFrames.ToList();
            if (picked.Count == 0 && error.TopUserFrame is { } top)
            {
                picked.Add(top);
            }

            wanted.AddRange(picked.Select(f => (f.FilePath!, f.Line)));
        }

        wanted.AddRange(mentions.Select(m => (m.Path, m.Line)));

        var distinct = new List<(string Path, int? Line)>();
        foreach ((string path, int? line) in wanted)
        {
            if (!distinct.Any(d => string.Equals(d.Path, path, StringComparison.OrdinalIgnoreCase) && d.Line == line))
            {
                distinct.Add((path, line));
            }
        }

        if (distinct.Count > MaxFiles)
        {
            warnings.Add($"Only the first {MaxFiles} of {distinct.Count} referenced file locations were read.");
            distinct = distinct.Take(MaxFiles).ToList();
        }

        if (distinct.Count > 0 && roots.Count == 0)
        {
            warnings.Add("Files are referenced but this pad has no linked folder: add a Folder shortcut card for the repo (or \"Add folder\") so the Checker can read them.");
        }

        var results = new List<ResolvedFileExcerpt>();
        foreach ((string path, int? line) in distinct)
        {
            string language = CodeLanguageDetector.FromExtension(path);
            RepoPathResolution resolution = _files.Resolve(path, roots);
            if (!resolution.Found)
            {
                results.Add(new ResolvedFileExcerpt(path, null, null, line, line ?? 1, [], language, resolution.Problem ?? "Not found."));
                continue;
            }

            // The same file near an already-read line: widen nothing, just skip the duplicate excerpt.
            if (results.Any(r => r.IsResolved && string.Equals(r.FullPath, resolution.FullPath, StringComparison.OrdinalIgnoreCase)
                                 && line is not null && line >= r.StartLine && line <= r.EndLine))
            {
                continue;
            }

            RepoFileExcerpt excerpt = _files.ReadExcerpt(resolution.FullPath!, roots, line, ExcerptContextLines);
            results.Add(new ResolvedFileExcerpt(
                path,
                resolution.FullPath,
                resolution.RelativePath,
                line,
                excerpt.StartLine,
                excerpt.Lines,
                language,
                excerpt.Problem));
        }

        int unresolved = results.Count(r => !r.IsResolved);
        if (unresolved > 0 && roots.Count > 0)
        {
            warnings.Add($"{unresolved} referenced file(s) could not be read from the linked folder(s).");
        }

        return results;
    }

    private static List<ParsedError> DedupeErrors(List<ParsedError> errors)
    {
        var result = new List<ParsedError>();
        foreach (ParsedError error in errors)
        {
            string key = error.Headline + "|" + (error.Frames.FirstOrDefault()?.Location ?? string.Empty);
            if (!result.Any(e => e.Headline + "|" + (e.Frames.FirstOrDefault()?.Location ?? string.Empty) == key))
            {
                result.Add(error);
            }
        }

        return result;
    }

    private static List<CodeSnippet> TrimSnippets(List<CodeSnippet> snippets, List<string> warnings)
    {
        var kept = new List<CodeSnippet>();
        int total = 0;
        foreach (CodeSnippet snippet in snippets)
        {
            if (total + snippet.Code.Length <= MaxSnippetChars)
            {
                kept.Add(snippet);
                total += snippet.Code.Length;
                continue;
            }

            int room = MaxSnippetChars - total;
            if (room > 500)
            {
                kept.Add(snippet with { Code = snippet.Code[..room] + "\n// …trimmed" });
            }

            warnings.Add($"Code was trimmed to {MaxSnippetChars:N0} characters.");
            break;
        }

        return kept;
    }
}
