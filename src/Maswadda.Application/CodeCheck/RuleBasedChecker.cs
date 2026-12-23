using System.Text.RegularExpressions;
using Maswadda.Application.Models;

namespace Maswadda.Application.CodeCheck;

/// <summary>
/// The checker's no-model fallback. Explain gives a structural outline (functions, inputs, outputs, side effects found by
/// pattern); Diagnose maps the error type to known causes and points at the failing line; Validate is honest: every
/// criterion is ⚠ unsure, with the code lines that mention it.
/// </summary>
public static partial class RuleBasedChecker
{
    private sealed record KnownError(Regex Match, string Cause, string[] Fixes);

    private static readonly KnownError[] KnowledgeBase =
    [
        new(new Regex(@"NullReferenceException|NullPointerException|'NoneType' object|Cannot read propert(?:y|ies) of (?:undefined|null)|undefined is not an object|null is not an object", RegexOptions.IgnoreCase),
            "A value is null/None/undefined where the code uses it (calls a member, indexes or reads a property).",
            ["Find which expression on the failing line can be null and trace where it should have been set.", "Initialise it, or guard it (null check, ?. / ?? in C#, optional chaining in JS, `if x is None` in Python) and decide what should happen instead.", "If it comes from a lookup or a database, handle the 'not found' case explicitly."]),
        new(new Regex(@"ArgumentNullException", RegexOptions.IgnoreCase),
            "A method received null for a parameter that must not be null.",
            ["Check the caller at the failing frame and pass a real value.", "Validate inputs earlier (at the API boundary) with a clear error."]),
        new(new Regex(@"IndexOutOfRange|ArgumentOutOfRange|ArrayIndexOutOfBounds|StringIndexOutOfBounds|IndexError|index out of bounds|RangeError: Invalid array length", RegexOptions.IgnoreCase),
            "An index or count is outside the valid range of a collection, array or string.",
            ["Check the loop bounds and off-by-one conditions (use < Count, not <= Count).", "Guard empty collections before reading the first/last element.", "Validate indexes that come from input."]),
        new(new Regex(@"KeyNotFoundException|KeyError|NoSuchElementException", RegexOptions.IgnoreCase),
            "A dictionary/map lookup used a key that is not there.",
            ["Use TryGetValue / .get(key, default) / containsKey before reading.", "Check how the key is built (case, whitespace, type) against how it was stored."]),
        new(new Regex(@"Sequence contains no (?:matching )?elements|Sequence contains more than one", RegexOptions.IgnoreCase),
            "A LINQ First()/Single() call found no (or too many) items.",
            ["Use FirstOrDefault()/SingleOrDefault() and handle the null case, or fix the filter.", "Check the data actually contains the expected item."]),
        new(new Regex(@"Collection was modified|ConcurrentModificationException|dictionary changed size during iteration|Set changed size during iteration", RegexOptions.IgnoreCase),
            "A collection is changed while it is being iterated.",
            ["Iterate over a copy (ToList()/list(...)) or collect changes and apply them after the loop.", "If several threads share it, use a concurrent collection or a lock."]),
        new(new Regex(@"InvalidCastException|ClassCastException|TypeError: .* is not a function|TypeError: unsupported operand|TypeError: can only concatenate|E0308|TS2322|TS2345|mismatched types", RegexOptions.IgnoreCase),
            "A value has a different type than the code expects.",
            ["Check the actual type of the value at the failing line (log it or inspect it).", "Convert or parse explicitly, or fix the declaration so both sides agree."]),
        new(new Regex(@"FormatException|NumberFormatException|ValueError: invalid literal|could not convert string|ParseIntError|ParseFloatError", RegexOptions.IgnoreCase),
            "Text could not be parsed into a number, date or other type.",
            ["Use TryParse / try-except with a clear message.", "Check the input format and culture (decimal separator, date format)."]),
        new(new Regex(@"FileNotFound|DirectoryNotFound|No such file or directory|ENOENT|NoSuchFileException", RegexOptions.IgnoreCase),
            "A file or folder the code opens does not exist at that path.",
            ["Print the full path being opened and check the working directory.", "Build paths from a known base (app folder, config) instead of relative paths.", "Handle the missing-file case explicitly."]),
        new(new Regex(@"UnauthorizedAccess|PermissionError|EACCES|AccessDeniedException|Access to the path .* is denied", RegexOptions.IgnoreCase),
            "The process has no permission for the file, folder or resource.",
            ["Check the path is not read-only, locked by another process or in a protected folder.", "Write to a user-writable location (AppData, temp) instead."]),
        new(new Regex(@"ObjectDisposedException|Cannot access a disposed", RegexOptions.IgnoreCase),
            "An object is used after it was disposed (often a DbContext, stream or HttpClient captured by a lambda or a background task).",
            ["Make the object's lifetime cover every use (await before the using block ends).", "Do not capture scoped services in background work; create a new scope."]),
        new(new Regex(@"InvalidOperationException", RegexOptions.IgnoreCase),
            "An operation was called while the object was in the wrong state.",
            ["Read the exception message: it names the state that was wrong.", "Check the order of calls on the failing frame (initialisation, already started, already completed)."]),
        new(new Regex(@"TaskCanceledException|OperationCanceledException|TimeoutException|timed out|ETIMEDOUT|SocketTimeout", RegexOptions.IgnoreCase),
            "An operation was cancelled or took longer than its timeout.",
            ["Check whether the cancellation was expected (user cancel, shutdown) and handle it quietly.", "Raise the timeout or make the call faster; check the remote service is reachable."]),
        new(new Regex(@"HttpRequestException|ECONNREFUSED|ConnectionRefused|ConnectionError|status code 4\d\d|status code 5\d\d|HTTPError", RegexOptions.IgnoreCase),
            "A network/HTTP call failed (connection refused or an error status code).",
            ["Check the URL, port and that the service is running.", "Handle non-success status codes explicitly and log the response body."]),
        new(new Regex(@"DivideByZero|ZeroDivisionError|attempt to divide by zero", RegexOptions.IgnoreCase),
            "A division by zero.",
            ["Guard the divisor (if it can be 0, decide what the result should be).", "Check why the count/total is zero (empty input?)."]),
        new(new Regex(@"StackOverflow|RecursionError|Maximum call stack size exceeded|stack overflow", RegexOptions.IgnoreCase),
            "Infinite or too-deep recursion (a method calls itself, or two call each other, without a base case).",
            ["Check the recursion's base case and that each call makes progress.", "Look for a property getter or ToString that calls itself."]),
        new(new Regex(@"OutOfMemory|MemoryError|heap out of memory", RegexOptions.IgnoreCase),
            "The process ran out of memory (huge collection, unbounded cache or loading a big file at once).",
            ["Stream the data instead of loading it all.", "Look for collections that only grow."]),
        new(new Regex(@"NotImplementedException|NotImplementedError|todo!\(\)|unimplemented!", RegexOptions.IgnoreCase),
            "Code reached a placeholder that was never implemented.",
            ["Implement the method at the failing frame or stop calling it."]),
        new(new Regex(@"NameError|ReferenceError: .* is not defined|E0425|cannot find value|CS0103|TS2304", RegexOptions.IgnoreCase),
            "A name (variable, function, import) is used but not defined in that scope.",
            ["Check the spelling and that it is declared/imported before use.", "Check the scope: it may be defined inside another block or function."]),
        new(new Regex(@"ModuleNotFoundError|ImportError|Cannot find module|ClassNotFoundException|NoClassDefFoundError|CS0246|unresolved import", RegexOptions.IgnoreCase),
            "A module, package, class or type cannot be found.",
            ["Install/restore the dependency and check its name and version.", "Check the import path and the project references."]),
        new(new Regex(@"AttributeError|has no attribute|is not a function|does not contain a definition for|CS1061|E0599|no method named", RegexOptions.IgnoreCase),
            "The code uses a member (method/attribute/property) the object does not have.",
            ["Check the object's real type at that line (it may be None/null or a different class).", "Check the member's spelling and the library version."]),
        new(new Regex(@"unwrap on None|called `Option::unwrap\(\)` on a `None`", RegexOptions.IgnoreCase),
            "Option::unwrap() was called on None.",
            ["Handle the None case with match / if let / ok_or(...)? instead of unwrap().", "Find out why the value is missing."]),
        new(new Regex(@"unwrap on Err|called `Result::unwrap\(\)` on an `Err`", RegexOptions.IgnoreCase),
            "Result::unwrap() was called on an error.",
            ["Propagate the error with ? or handle it with match, and log the error value.", "Fix the operation that failed (the Err value says what went wrong)."]),
        new(new Regex(@"E0382|borrow of moved value|use of moved value", RegexOptions.IgnoreCase),
            "A value is used after it was moved.",
            ["Borrow it (&value) instead of moving it, or clone() it if a copy is fine.", "Reorder the code so the move happens last."]),
        new(new Regex(@"E0499|E0502|E0506|cannot borrow .* as mutable", RegexOptions.IgnoreCase),
            "Conflicting borrows: a value is borrowed mutably while another borrow is alive.",
            ["Shorten the first borrow's scope (finish using it before the mutable borrow).", "Split the data so the two borrows touch different parts."]),
        new(new Regex(@"CS1002|CS1003|CS1513|CS1514|CS1026|SyntaxError|IndentationError|TabError|Unexpected token|expected", RegexOptions.IgnoreCase),
            "A syntax error: the code at that line does not parse.",
            ["Look at the reported line and the one before it for a missing ; ) } or : or wrong indentation.", "Run the formatter/linter to see the exact position."]),
        new(new Regex(@"SqlException|DbUpdateException|IntegrityError|OperationalError|SQLITE_|constraint failed|duplicate key", RegexOptions.IgnoreCase),
            "A database command failed (constraint, missing table/column, or connection problem).",
            ["Read the inner exception/message for the exact constraint or column.", "Check migrations are applied and the data respects unique/foreign keys."])
    ];

    /// <summary>Rule-based result for <paramref name="mode"/>, labelled as such.</summary>
    public static CheckerResult Check(CodeTaskPacket packet, CheckerMode mode, AiModelTier tier, string engineNote) => mode switch
    {
        CheckerMode.Explain => Explain(packet, tier, engineNote),
        CheckerMode.Diagnose => Diagnose(packet, tier, engineNote),
        _ => Validate(packet, tier, engineNote)
    };

    /// <summary>Known cause and fixes for an error, or null when the error is not in the knowledge base.</summary>
    public static (string Cause, IReadOnlyList<string> Fixes)? LookUp(ParsedError error)
    {
        string probe = $"{error.ErrorType} {error.Code} {error.Message}";
        KnownError? hit = KnowledgeBase.FirstOrDefault(k => k.Match.IsMatch(probe));
        return hit is null ? null : (hit.Cause, hit.Fixes);
    }

    private static CheckerResult Diagnose(CodeTaskPacket packet, AiModelTier tier, string engineNote)
    {
        var sections = new List<CheckerSection>();
        var evidence = new List<CodeLineRef>();
        if (packet.Errors.Count == 0)
        {
            sections.Add(new CheckerSection("Cause", ["No error message or stack trace was found in the input. Paste the error output (exception and stack trace, compiler output or panic message) to diagnose it."]));
            return new CheckerResult(CheckerMode.Diagnose, "No error to diagnose", null, sections, [], [], false, null, tier, engineNote, null, null);
        }

        ParsedError error = packet.Errors[0];
        var cause = new List<string>();
        var evidenceItems = new List<string>();
        var fixes = new List<string>();

        (string Cause, IReadOnlyList<string> Fixes)? known = LookUp(error);
        cause.Add(known?.Cause ?? $"{error.Headline}.");

        StackFrameRef? top = error.TopUserFrame;
        if (top is not null)
        {
            ResolvedFileExcerpt? file = FindExcerpt(packet, top);
            string where = file?.DisplayPath ?? top.FilePath!;
            string? codeLine = file is not null && top.Line is int line ? LineAt(file, line) : null;
            evidenceItems.Add(codeLine is null
                ? $"{where}:{top.Line} - innermost frame in your code{(top.Method is null ? string.Empty : $" ({top.Method})")}"
                : $"{where}:{top.Line} - fails here: `{codeLine.Trim()}`");
            if (top.Line is int l)
            {
                evidence.Add(new CodeLineRef(where, l));
            }

            if (codeLine is not null && known is not null && error.ErrorType is { } type
                && Regex.IsMatch(type + error.Message, "Null|None|undefined", RegexOptions.IgnoreCase))
            {
                IReadOnlyList<string> suspects = NullSuspects(codeLine);
                if (suspects.Count > 0)
                {
                    evidenceItems.Add($"Values dereferenced on that line: {string.Join(", ", suspects.Select(s => $"`{s}`"))}; one of them is null.");
                }
            }
        }
        else
        {
            evidenceItems.Add("The trace has no file/line in your code (only framework frames or none). Run a debug build to get file and line numbers.");
        }

        foreach (StackFrameRef f in error.Frames.Where(f => !f.IsExternal && f.FilePath is not null).Skip(1).Take(2))
        {
            string callerPath = FindExcerpt(packet, f)?.DisplayPath ?? f.FilePath!;
            evidenceItems.Add($"{callerPath}:{f.Line} - called from here{(f.Method is null ? string.Empty : $" ({f.Method})")}");
            if (f.Line is int fl)
            {
                evidence.Add(new CodeLineRef(callerPath, fl));
            }
        }

        if (packet.Files.Any(f => !f.IsResolved))
        {
            evidenceItems.Add($"Not read: {string.Join(", ", packet.Files.Where(f => !f.IsResolved).Select(f => f.RequestedPath).Take(3))} ({packet.Files.First(f => !f.IsResolved).Problem})");
        }

        fixes.AddRange(known?.Fixes ?? ["Read the message and the innermost frame in your code; reproduce with the same input and inspect the values on that line."]);

        sections.Add(new CheckerSection("Cause", cause));
        sections.Add(new CheckerSection("Evidence", evidenceItems));
        sections.Add(new CheckerSection("Suggested fixes", fixes));
        if (packet.Errors.Count > 1)
        {
            sections.Add(new CheckerSection("Other errors", packet.Errors.Skip(1).Take(4).Select(e => e.Headline).ToList()));
        }

        string headline = top?.Line is int topLine
            ? $"{error.ErrorType ?? error.Code ?? "Error"} at {(FindExcerpt(packet, top)?.DisplayPath ?? top.FilePath)}:{topLine}"
            : error.Headline;
        return new CheckerResult(CheckerMode.Diagnose, headline, null, sections, [], evidence, false, null, tier, engineNote, null, null);
    }

    private static CheckerResult Explain(CodeTaskPacket packet, AiModelTier tier, string engineNote)
    {
        var sources = CodeSources(packet).ToList();
        if (sources.Count == 0)
        {
            return new CheckerResult(CheckerMode.Explain, "No code to explain", null,
                [new CheckerSection("Summary", ["No code was found. Paste code, select a Code card, or link the repo folder so referenced files can be read."])],
                [], [], false, null, tier, engineNote, null, null);
        }

        var steps = new List<string>();
        var inputs = new List<string>();
        var outputs = new List<string>();
        var effects = new List<string>();
        var evidence = new List<CodeLineRef>();
        var summaryParts = new List<string>();

        foreach ((string label, string language, IReadOnlyList<string> lines, int start) in sources)
        {
            var definitions = new List<string>();
            for (int i = 0; i < lines.Count; i++)
            {
                string line = lines[i];
                int lineNo = start + i;
                Match def = MatchDefinition(language, line);
                if (def.Success)
                {
                    string name = def.Groups["name"].Value;
                    string parameters = def.Groups["params"].Success ? def.Groups["params"].Value.Trim() : string.Empty;
                    definitions.Add(name);
                    steps.Add($"{label}: defines `{name}({parameters})` (L{lineNo})");
                    if (parameters.Length > 0)
                    {
                        inputs.Add($"`{name}` takes {parameters} (L{lineNo})");
                    }

                    evidence.Add(new CodeLineRef(label == "snippet" ? null : label, lineNo));
                }
                else if (TypeDefinitionRegex().Match(line) is { Success: true } type)
                {
                    steps.Add($"{label}: declares {type.Groups["kind"].Value} `{type.Groups["name"].Value}` (L{lineNo})");
                }

                if (ReturnRegex().Match(line) is { Success: true } ret && outputs.Count < 8)
                {
                    outputs.Add($"returns `{Shorten(ret.Groups["value"].Value.TrimEnd(';').Trim(), 80)}` (L{lineNo})");
                }

                foreach ((Regex pattern, string description) in SideEffects)
                {
                    if (pattern.IsMatch(line) && !effects.Any(e => e.StartsWith(description, StringComparison.Ordinal)))
                    {
                        effects.Add($"{description} (L{lineNo}: `{Shorten(line.Trim(), 70)}`)");
                    }
                }
            }

            summaryParts.Add(definitions.Count == 0
                ? $"{label} ({language}, {lines.Count} lines)"
                : $"{label} ({language}) with {definitions.Count} function(s): {string.Join(", ", definitions.Take(5))}");
        }

        var sections = new List<CheckerSection>
        {
            new("Summary", [$"Structural outline of {string.Join("; ", summaryParts)}. It lists what the code declares and touches; it does not reason about behaviour."]),
            new("Steps", steps.Count > 0 ? steps.Take(20).ToList() : ["No function or type declarations recognised; the code runs top to bottom."]),
            new("Inputs", inputs.Count > 0 ? inputs.Take(10).ToList() : ["No parameters recognised."]),
            new("Outputs", outputs.Count > 0 ? outputs : ["No return statements recognised."]),
            new("Side effects", effects.Count > 0 ? effects : ["None recognised (no file, network, database, console, process or shared-state calls found)."])
        };

        return new CheckerResult(CheckerMode.Explain, "Structural outline (no model)", null, sections, [], evidence, false, null, tier, engineNote, null, null);
    }

    private static CheckerResult Validate(CodeTaskPacket packet, AiModelTier tier, string engineNote)
    {
        IReadOnlyList<string> criteria = CheckerPromptBuilder.CriteriaForValidation(packet);
        var sources = CodeSources(packet).ToList();
        var verdicts = new List<CriterionVerdict>();
        for (int i = 0; i < criteria.Count; i++)
        {
            string criterion = criteria[i];
            string[] keywords = Keywords(criterion);
            var hits = new List<CodeLineRef>();
            foreach ((string label, _, IReadOnlyList<string> lines, int start) in sources)
            {
                for (int l = 0; l < lines.Count && hits.Count < 3; l++)
                {
                    if (keywords.Any(k => lines[l].Contains(k, StringComparison.OrdinalIgnoreCase)))
                    {
                        hits.Add(new CodeLineRef(label == "snippet" ? null : label, start + l));
                    }
                }
            }

            string reason = sources.Count == 0
                ? "No code to check against."
                : hits.Count > 0
                    ? $"No model available to judge it; related code at {string.Join(", ", hits)}."
                    : keywords.Length > 0
                        ? $"No model available to judge it, and no code mentions {string.Join(", ", keywords.Take(3).Select(k => $"'{k}'"))}."
                        : "No model available to judge it.";
            verdicts.Add(new CriterionVerdict(i + 1, criterion, CheckVerdict.Unsure, reason, hits));
        }

        var sections = new List<CheckerSection>();
        if (packet.Errors.Count > 0)
        {
            sections.Add(new CheckerSection("Note", [$"The input also contains an error ({packet.Errors[0].Headline}); code that throws it does not satisfy the task yet."]));
        }

        return new CheckerResult(CheckerMode.Validate, "⚠ Unsure: no model to judge the criteria", CheckVerdict.Unsure, sections, verdicts,
            verdicts.SelectMany(v => v.Lines).Distinct().ToList(), false, null, tier, engineNote, null, null);
    }

    /// <summary>The code to look at: resolved file excerpts first, then snippets, as (label, language, lines, first line number).</summary>
    public static IEnumerable<(string Label, string Language, IReadOnlyList<string> Lines, int StartLine)> CodeSources(CodeTaskPacket packet)
    {
        foreach (ResolvedFileExcerpt file in packet.Files.Where(f => f.IsResolved && f.Lines.Count > 0))
        {
            yield return (file.DisplayPath, file.Language, file.Lines, file.StartLine);
        }

        int index = 0;
        foreach (CodeSnippet snippet in packet.Snippets)
        {
            index++;
            string label = packet.Snippets.Count == 1 ? "snippet" : snippet.Title is { Length: > 0 } t ? t : $"snippet {index}";
            yield return (label, snippet.Language, snippet.Code.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'), snippet.StartLine);
        }
    }

    private static ResolvedFileExcerpt? FindExcerpt(CodeTaskPacket packet, StackFrameRef frame) =>
        packet.Files.FirstOrDefault(f => f.IsResolved && string.Equals(f.RequestedPath, frame.FilePath, StringComparison.OrdinalIgnoreCase)
                                         && (frame.Line is null || (frame.Line >= f.StartLine && frame.Line <= f.EndLine)))
        ?? packet.Files.FirstOrDefault(f => f.IsResolved && string.Equals(f.RequestedPath, frame.FilePath, StringComparison.OrdinalIgnoreCase));

    private static string? LineAt(ResolvedFileExcerpt file, int line)
    {
        int index = line - file.StartLine;
        return index >= 0 && index < file.Lines.Count ? file.Lines[index] : null;
    }

    /// <summary>Member-access receivers on a line ("order.Customer.Name" → order, order.Customer), likely null suspects.</summary>
    private static IReadOnlyList<string> NullSuspects(string line)
    {
        var suspects = new List<string>();
        foreach (Match m in MemberAccessRegex().Matches(line))
        {
            string chain = m.Value.Replace("?.", ".", StringComparison.Ordinal);
            string[] parts = chain.Split('.');
            for (int i = 1; i < parts.Length && suspects.Count < 4; i++)
            {
                string receiver = string.Join('.', parts[..i]);
                if (receiver.Length > 0 && char.IsLower(receiver[0]) && !suspects.Contains(receiver) && receiver is not "this" and not "self" and not "string" and not "console" and not "System")
                {
                    suspects.Add(receiver);
                }
            }
        }

        return suspects;
    }

    /// <summary>Matches a function/method definition line for <paramref name="language"/> (groups: name, params).</summary>
    internal static Match MatchDefinition(string language, string line) => language switch
    {
        "python" => PythonDefRegex().Match(line),
        "javascript" or "typescript" => JsDefRegex().Match(line),
        "rust" => RustDefRegex().Match(line),
        _ => CStyleDefRegex().Match(line) is { Success: true } m && !ControlKeywords.Contains(m.Groups["name"].Value) ? m : Match.Empty
    };

    private static readonly HashSet<string> ControlKeywords = new(StringComparer.Ordinal)
    {
        "if", "for", "foreach", "while", "switch", "catch", "using", "lock", "return", "new", "else", "nameof", "typeof", "sizeof", "when", "fixed"
    };

    private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "the", "and", "for", "with", "that", "this", "when", "then", "should", "must", "will", "from", "into", "code", "works",
        "work", "does", "have", "has", "are", "not", "all", "any", "each", "every", "returns", "return", "value", "values",
        "function", "method", "class", "task", "able", "user", "also", "only", "same", "keep", "keeps", "still", "make", "sure"
    };

    private static string[] Keywords(string criterion) =>
        WordRegex().Matches(criterion).Select(m => m.Value).Where(w => w.Length >= 4 && !StopWords.Contains(w)).Distinct(StringComparer.OrdinalIgnoreCase).Take(6).ToArray();

    private static string Shorten(string value, int max) => value.Length <= max ? value : value[..max] + "…";

    private static readonly (Regex Pattern, string Description)[] SideEffects =
    [
        (new Regex(@"\bFile\.\w+|\bDirectory\.\w+|StreamWriter|StreamReader|\bopen\(|\bfs\.\w+|\bwrite(?:File|AllText|AllBytes)\w*\(|std::fs::|FileOutputStream|Files\.\w+", RegexOptions.Compiled), "Reads or writes files"),
        (new Regex(@"Console\.(?:Write|Read)|\bprint\(|console\.(?:log|error|warn)|println!|eprintln!|System\.out\.|System\.err\.|\binput\(", RegexOptions.Compiled), "Uses the console"),
        (new Regex(@"HttpClient|\bfetch\(|axios|requests\.(?:get|post|put|delete)|urllib|WebClient|reqwest|\.GetAsync\(|\.PostAsync\(|\.SendAsync\(|XMLHttpRequest|HttpURLConnection", RegexOptions.Compiled), "Makes network calls"),
        (new Regex(@"SqlConnection|DbContext|SaveChanges|ExecuteNonQuery|ExecuteReader|\.execute\(|cursor\.|\bSELECT\s|\bINSERT\s+INTO|\bUPDATE\s+\w+\s+SET|\bDELETE\s+FROM|\.query\(", RegexOptions.Compiled | RegexOptions.IgnoreCase), "Touches a database"),
        (new Regex(@"Process\.Start|subprocess\.|os\.system|Command::new|child_process|Runtime\.getRuntime\(\)\.exec", RegexOptions.Compiled), "Starts processes"),
        (new Regex(@"Environment\.(?:GetEnvironmentVariable|Exit)|os\.environ|process\.env|std::env::|System\.getenv", RegexOptions.Compiled), "Reads the environment"),
        (new Regex(@"\bthrow\b|\braise\b|panic!|\.unwrap\(\)|\.expect\(", RegexOptions.Compiled), "Can throw/raise/panic"),
        (new Regex(@"^\s*(?:(?:public|private|protected|internal)\s+)?static\s+(?!readonly|void|class|async|extern|partial)[\w<>\[\],?]+\s+\w+\s*(?:=|;)|^\s*global\s+\w+|\bstatic\s+mut\b", RegexOptions.Compiled), "Changes shared (static/global) state"),
        (new Regex(@"DateTime\.(?:Now|UtcNow)|\bRandom\b|Math\.random|time\.time\(|datetime\.now|Guid\.NewGuid|Instant::now|rand::", RegexOptions.Compiled), "Depends on the clock or randomness"),
        (new Regex(@"\.Result\b|\.Wait\(\)|\.GetAwaiter\(\)\.GetResult\(\)", RegexOptions.Compiled), "Blocks on async work (deadlock risk)")
    ];

    [GeneratedRegex(@"^\s*(?:(?:public|private|protected|internal|static|async|override|virtual|sealed|abstract|final|synchronized|extern|unsafe|new|partial)\s+)*(?<ret>[\w<>\[\],.?]+)\s+(?<name>[A-Za-z_]\w*)\s*(?:<[^>()]+>)?\s*\((?<params>[^)]*)\)\s*(?:\{|=>|$|throws|where|:)")]
    private static partial Regex CStyleDefRegex();

    [GeneratedRegex(@"^\s*(?:async\s+)?def\s+(?<name>\w+)\s*\((?<params>[^)]*)\)")]
    private static partial Regex PythonDefRegex();

    [GeneratedRegex(@"^\s*(?:export\s+)?(?:default\s+)?(?:async\s+)?(?:function\s*\*?\s*(?<name>\w+)\s*\((?<params>[^)]*)\)|(?:const|let|var)\s+(?<name>\w+)\s*=\s*(?:async\s*)?(?:function\s*)?\((?<params>[^)]*)\)\s*(?:=>|\{)|(?:public\s+|private\s+|protected\s+|static\s+|async\s+)*(?<name>(?!if\b|for\b|while\b|switch\b|catch\b|return\b)[A-Za-z_]\w*)\s*\((?<params>[^)]*)\)\s*(?::\s*[\w<>\[\]|]+\s*)?\{)")]
    private static partial Regex JsDefRegex();

    [GeneratedRegex(@"^\s*(?:pub(?:\([^)]*\))?\s+)?(?:async\s+)?(?:unsafe\s+)?fn\s+(?<name>\w+)\s*(?:<[^>]*>)?\s*\((?<params>[^)]*)\)")]
    private static partial Regex RustDefRegex();

    [GeneratedRegex(@"\b(?<kind>class|record|struct|interface|enum|trait|impl)\s+(?<name>[A-Z]\w*)")]
    private static partial Regex TypeDefinitionRegex();

    [GeneratedRegex(@"^\s*return\s+(?<value>.+)$")]
    private static partial Regex ReturnRegex();

    [GeneratedRegex(@"\b[a-zA-Z_]\w*(?:\??\.[A-Za-z_]\w*)+")]
    private static partial Regex MemberAccessRegex();

    [GeneratedRegex(@"[A-Za-z_][A-Za-z0-9_]*")]
    private static partial Regex WordRegex();
}
