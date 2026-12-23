using System.Text.RegularExpressions;

namespace Maswadda.Application.CodeCheck;

/// <summary>
/// Model-free parser for error messages and stack traces in .NET, Python, JavaScript/TypeScript (Node, browsers, tsc),
/// Java/Kotlin and Rust formats, plus MSBuild/Roslyn compiler errors. Frames are returned innermost (failing) first.
/// </summary>
/// <remarks>
/// WAVE2-MERGE: agent L's Validation/OutputDiagnosticsParser reads build errors from tool output for validation runs;
/// the MSBuild/tsc/rustc patterns overlap. Consider one shared error-location parser.
/// </remarks>
public static partial class StackTraceParser
{
    private sealed class Builder
    {
        public TraceLanguage Language;
        public ParsedErrorKind Kind;
        public string? ErrorType;
        public string Message = string.Empty;
        public string? Code;
        public readonly List<StackFrameRef> Frames = [];
        public bool FramesAreOutermostFirst;
        public bool AwaitingRustPanicMessage;

        public bool HasContent => ErrorType is not null || Code is not null || Frames.Count > 0 || Message.Length > 0;

        public ParsedError Build()
        {
            IReadOnlyList<StackFrameRef> frames = FramesAreOutermostFirst
                ? Enumerable.Reverse(Frames).ToList()
                : Frames.ToList();
            TraceLanguage language = Language != TraceLanguage.Unknown
                ? Language
                : frames.FirstOrDefault(f => f.Language != TraceLanguage.Unknown)?.Language ?? TraceLanguage.Unknown;
            return new ParsedError(language, Kind, ErrorType, Message.Trim(), Code, frames);
        }
    }

    /// <summary>Parses every error found in <paramref name="text"/>. Returns an empty list when there is none.</summary>
    public static IReadOnlyList<ParsedError> Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        string[] lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
        var results = new List<ParsedError>();
        var outerStack = new Stack<Builder>();
        Builder? current = null;
        bool previousWasRustSymbol = false;
        string? pendingRustSymbol = null;

        void Flush()
        {
            if (current is { HasContent: true })
            {
                results.Add(current.Build());
            }

            current = null;
        }

        void FlushAll()
        {
            Flush();
            while (outerStack.Count > 0)
            {
                current = outerStack.Pop();
                Flush();
            }
        }

        Builder Start(TraceLanguage language, ParsedErrorKind kind)
        {
            Flush();
            current = new Builder { Language = language, Kind = kind };
            return current;
        }

        Builder Ensure(TraceLanguage language)
        {
            if (current is null)
            {
                current = new Builder { Language = language, Kind = ParsedErrorKind.Exception };
            }
            else if (current.Language == TraceLanguage.Unknown)
            {
                current.Language = language;
            }

            return current;
        }

        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].TrimEnd();
            string trimmed = line.Trim();
            bool wasRustSymbol = previousWasRustSymbol;
            previousWasRustSymbol = false;

            if (trimmed.Length == 0)
            {
                continue;
            }

            // Rust: the panic message follows "panicked at file:line:col:" on the next line.
            if (current is { AwaitingRustPanicMessage: true })
            {
                current.AwaitingRustPanicMessage = false;
                if (!trimmed.StartsWith("note:", StringComparison.OrdinalIgnoreCase) && !trimmed.StartsWith("stack backtrace", StringComparison.OrdinalIgnoreCase))
                {
                    current.Message = trimmed;
                    current.ErrorType = RustPanicType(trimmed);
                    continue;
                }
            }

            // ---- Rust ----
            Match m = RustPanicNewRegex().Match(trimmed);
            if (m.Success)
            {
                Builder b = Start(TraceLanguage.Rust, ParsedErrorKind.Panic);
                b.ErrorType = "panic";
                b.AwaitingRustPanicMessage = true;
                b.Frames.Add(Frame(m.Groups["file"].Value, m.Groups["line"].Value, m.Groups["col"].Value, null, TraceLanguage.Rust, line));
                continue;
            }

            m = RustPanicOldRegex().Match(trimmed);
            if (m.Success)
            {
                Builder b = Start(TraceLanguage.Rust, ParsedErrorKind.Panic);
                b.Message = m.Groups["msg"].Value;
                b.ErrorType = RustPanicType(b.Message);
                b.Frames.Add(Frame(m.Groups["file"].Value, m.Groups["line"].Value, m.Groups["col"].Value, null, TraceLanguage.Rust, line));
                continue;
            }

            m = RustCompileHeaderRegex().Match(trimmed);
            if (m.Success && (m.Groups["code"].Success || NextNonEmptyMatches(lines, i, RustArrowRegex(), 3)))
            {
                Builder b = Start(TraceLanguage.Rust, ParsedErrorKind.CompileError);
                b.Code = m.Groups["code"].Success ? m.Groups["code"].Value : null;
                b.ErrorType = "error";
                b.Message = m.Groups["msg"].Value;
                continue;
            }

            m = RustArrowRegex().Match(trimmed);
            if (m.Success && current is { Language: TraceLanguage.Rust })
            {
                current.Frames.Add(Frame(m.Groups["file"].Value, m.Groups["line"].Value, m.Groups["col"].Value, null, TraceLanguage.Rust, line));
                continue;
            }

            if (trimmed.StartsWith("stack backtrace:", StringComparison.OrdinalIgnoreCase))
            {
                Ensure(TraceLanguage.Rust);
                continue;
            }

            m = RustBacktraceSymbolRegex().Match(line);
            if (m.Success && current is { Language: TraceLanguage.Rust })
            {
                pendingRustSymbol = m.Groups["sym"].Value.Trim();
                previousWasRustSymbol = true;
                // A symbol without an "at" line is still a frame (std internals often have none).
                if (!NextLineIsRustAt(lines, i))
                {
                    current.Frames.Add(new StackFrameRef(null, null, null, pendingRustSymbol, TraceLanguage.Rust, IsRustExternal(null, pendingRustSymbol), line));
                    pendingRustSymbol = null;
                    previousWasRustSymbol = false;
                }

                continue;
            }

            if (wasRustSymbol && current is { Language: TraceLanguage.Rust })
            {
                m = RustAtRegex().Match(trimmed);
                if (m.Success)
                {
                    string file = m.Groups["file"].Value;
                    current.Frames.Add(new StackFrameRef(
                        NormalizePath(file),
                        ParseInt(m.Groups["line"].Value),
                        ParseInt(m.Groups["col"].Value),
                        pendingRustSymbol,
                        TraceLanguage.Rust,
                        IsRustExternal(file, pendingRustSymbol),
                        line));
                    pendingRustSymbol = null;
                    continue;
                }
            }

            // ---- Compiler errors: MSBuild / Roslyn / tsc ----
            m = MsBuildErrorRegex().Match(trimmed);
            if (m.Success)
            {
                string code = m.Groups["code"].Value;
                string file = m.Groups["file"].Value.Trim();
                TraceLanguage language = code.StartsWith("TS", StringComparison.Ordinal) ? TraceLanguage.JavaScript : LanguageFromExtension(file, TraceLanguage.DotNet);
                Builder b = Start(language, ParsedErrorKind.CompileError);
                b.Code = code;
                b.ErrorType = "error";
                b.Message = m.Groups["msg"].Value.Trim();
                b.Frames.Add(Frame(file, m.Groups["line"].Value, m.Groups["col"].Value, null, language, line));
                Flush();
                continue;
            }

            m = TscPrettyErrorRegex().Match(trimmed);
            if (m.Success)
            {
                Builder b = Start(TraceLanguage.JavaScript, ParsedErrorKind.CompileError);
                b.Code = m.Groups["code"].Value;
                b.ErrorType = "error";
                b.Message = m.Groups["msg"].Value.Trim();
                b.Frames.Add(Frame(m.Groups["file"].Value, m.Groups["line"].Value, m.Groups["col"].Value, null, TraceLanguage.JavaScript, line));
                Flush();
                continue;
            }

            // ---- Python ----
            if (trimmed.StartsWith("Traceback (most recent call last)", StringComparison.Ordinal))
            {
                Builder b = Start(TraceLanguage.Python, ParsedErrorKind.Exception);
                b.FramesAreOutermostFirst = true;
                continue;
            }

            m = PythonFrameRegex().Match(line);
            if (m.Success)
            {
                Builder b = current is { Language: TraceLanguage.Python } ? current : Start(TraceLanguage.Python, ParsedErrorKind.Exception);
                b.FramesAreOutermostFirst = true;
                string file = m.Groups["file"].Value;
                b.Frames.Add(new StackFrameRef(
                    NormalizePath(file),
                    ParseInt(m.Groups["line"].Value),
                    null,
                    m.Groups["method"].Success ? m.Groups["method"].Value.Trim() : null,
                    TraceLanguage.Python,
                    IsPythonExternal(file),
                    line));
                continue;
            }

            if (current is { Language: TraceLanguage.Python, ErrorType: null } py && py.Frames.Count > 0)
            {
                if (line.StartsWith(' ') || line.StartsWith('\t'))
                {
                    // Source line, caret line or "~~~^^^" markers under a frame.
                    continue;
                }

                m = PythonExceptionRegex().Match(trimmed);
                if (m.Success)
                {
                    py.ErrorType = m.Groups["type"].Value;
                    py.Message = m.Groups["msg"].Success ? m.Groups["msg"].Value : string.Empty;
                    Flush();
                    continue;
                }

                Flush();
            }

            if (trimmed.StartsWith("During handling of the above exception", StringComparison.Ordinal)
                || trimmed.StartsWith("The above exception was the direct cause", StringComparison.Ordinal))
            {
                Flush();
                continue;
            }

            // ---- Java ----
            m = JavaThreadHeaderRegex().Match(trimmed);
            if (m.Success)
            {
                Builder b = Start(TraceLanguage.Java, ParsedErrorKind.Exception);
                b.ErrorType = m.Groups["type"].Value;
                b.Message = m.Groups["msg"].Success ? m.Groups["msg"].Value : string.Empty;
                continue;
            }

            m = JavaCausedByRegex().Match(trimmed);
            if (m.Success)
            {
                Builder b = Start(TraceLanguage.Java, ParsedErrorKind.Exception);
                b.ErrorType = m.Groups["type"].Value;
                b.Message = m.Groups["msg"].Success ? m.Groups["msg"].Value : string.Empty;
                continue;
            }

            m = JavaFrameRegex().Match(trimmed);
            if (m.Success)
            {
                string method = StripJavaModule(m.Groups["method"].Value);
                string? fileName = m.Groups["file"].Success ? m.Groups["file"].Value : null;
                Builder b = Ensure(TraceLanguage.Java);
                b.Frames.Add(new StackFrameRef(
                    fileName is null ? null : JavaPathFromMethod(method, fileName),
                    ParseInt(m.Groups["line"].Value),
                    null,
                    method,
                    TraceLanguage.Java,
                    IsJavaExternal(method),
                    line));
                continue;
            }

            if (JavaMoreRegex().IsMatch(trimmed))
            {
                continue;
            }

            // ---- .NET ----
            if (trimmed.StartsWith("--- End of inner exception stack trace", StringComparison.Ordinal))
            {
                if (outerStack.Count > 0)
                {
                    Flush();
                    current = outerStack.Pop();
                }

                continue;
            }

            if (trimmed.StartsWith("--- End of stack trace from previous location", StringComparison.Ordinal))
            {
                continue;
            }

            m = DotNetFrameWithFileRegex().Match(trimmed);
            if (m.Success)
            {
                string method = m.Groups["method"].Value.Trim();
                Builder b = Ensure(TraceLanguage.DotNet);
                b.Frames.Add(new StackFrameRef(
                    NormalizePath(m.Groups["file"].Value.Trim()),
                    ParseInt(m.Groups["line"].Value),
                    null,
                    method,
                    TraceLanguage.DotNet,
                    IsDotNetExternal(method),
                    line));
                continue;
            }

            // ---- JavaScript / TypeScript ----
            m = JsFrameRegex().Match(trimmed);
            if (m.Success)
            {
                string file = m.Groups["file"].Value;
                string? method = m.Groups["method"].Success ? m.Groups["method"].Value.Trim() : null;
                Builder b = Ensure(TraceLanguage.JavaScript);
                b.Frames.Add(new StackFrameRef(
                    NormalizePath(file),
                    ParseInt(m.Groups["line"].Value),
                    ParseInt(m.Groups["col"].Value),
                    string.IsNullOrWhiteSpace(method) ? null : method,
                    TraceLanguage.JavaScript,
                    IsJsExternal(file),
                    line));
                continue;
            }

            m = FirefoxFrameRegex().Match(trimmed);
            if (m.Success && (current is null || current.Language is TraceLanguage.JavaScript or TraceLanguage.Unknown))
            {
                string file = m.Groups["file"].Value;
                Builder b = Ensure(TraceLanguage.JavaScript);
                b.Frames.Add(new StackFrameRef(
                    NormalizePath(file),
                    ParseInt(m.Groups["line"].Value),
                    ParseInt(m.Groups["col"].Value),
                    m.Groups["method"].Value.Length == 0 ? null : m.Groups["method"].Value,
                    TraceLanguage.JavaScript,
                    IsJsExternal(file),
                    line));
                continue;
            }

            m = DotNetFrameNoFileRegex().Match(trimmed);
            if (m.Success)
            {
                string method = m.Groups["method"].Value.Trim();
                Builder b = Ensure(TraceLanguage.DotNet);
                b.Frames.Add(new StackFrameRef(null, null, null, method, TraceLanguage.DotNet, IsDotNetExternal(method), line));
                continue;
            }

            // ---- Exception headers (.NET, Java, JS) ----
            m = DotNetHeaderRegex().Match(trimmed);
            if (m.Success)
            {
                string type = m.Groups["type"].Value;
                string msg = m.Groups["msg"].Success ? m.Groups["msg"].Value : string.Empty;
                TraceLanguage language = char.IsLower(type[0]) ? TraceLanguage.Java : TraceLanguage.DotNet;
                int inner = msg.IndexOf(" ---> ", StringComparison.Ordinal);
                Builder b = Start(language, ParsedErrorKind.Exception);
                b.ErrorType = type;
                if (inner >= 0 && language == TraceLanguage.DotNet)
                {
                    b.Message = msg[..inner];
                    Match innerMatch = DotNetHeaderRegex().Match(msg[(inner + 6)..].Trim());
                    outerStack.Push(b);
                    current = new Builder { Language = TraceLanguage.DotNet, Kind = ParsedErrorKind.Exception };
                    if (innerMatch.Success)
                    {
                        current.ErrorType = innerMatch.Groups["type"].Value;
                        current.Message = innerMatch.Groups["msg"].Success ? innerMatch.Groups["msg"].Value : string.Empty;
                    }
                    else
                    {
                        current.Message = msg[(inner + 6)..].Trim();
                    }
                }
                else
                {
                    b.Message = msg;
                }

                continue;
            }

            m = JsHeaderRegex().Match(trimmed);
            if (m.Success)
            {
                Builder b = Start(TraceLanguage.JavaScript, ParsedErrorKind.Exception);
                b.ErrorType = m.Groups["type"].Value;
                b.Message = m.Groups["msg"].Success ? m.Groups["msg"].Value : string.Empty;
                continue;
            }

            // Any other line ends a frame run (but keeps a header-only error alive for its message continuation).
            if (current is not null && current.Frames.Count > 0)
            {
                Flush();
            }
        }

        FlushAll();
        return results
            .Where(e => e.ErrorType is not null || e.Code is not null || e.Frames.Count > 0)
            .ToList();
    }

    /// <summary>Returns true when <paramref name="line"/> belongs to an error or stack trace (used to keep traces out of code detection).</summary>
    public static bool IsTraceLine(string line)
    {
        string t = line.Trim();
        if (t.Length == 0)
        {
            return false;
        }

        return t.StartsWith("Traceback (most recent call last)", StringComparison.Ordinal)
               || PythonFrameRegex().IsMatch(line)
               || JavaFrameRegex().IsMatch(t)
               || DotNetFrameWithFileRegex().IsMatch(t)
               || JsFrameRegex().IsMatch(t)
               || MsBuildErrorRegex().IsMatch(t)
               || TscPrettyErrorRegex().IsMatch(t)
               || RustPanicNewRegex().IsMatch(t)
               || RustPanicOldRegex().IsMatch(t)
               || RustArrowRegex().IsMatch(t)
               || JavaThreadHeaderRegex().IsMatch(t)
               || JavaCausedByRegex().IsMatch(t)
               || DotNetFrameNoFileRegex().IsMatch(t)
               || DotNetHeaderRegex().IsMatch(t)
               || JsHeaderRegex().IsMatch(t)
               || t.StartsWith("--- End of", StringComparison.Ordinal)
               || t.StartsWith("stack backtrace:", StringComparison.Ordinal)
               || JavaMoreRegex().IsMatch(t);
    }

    /// <summary>Maps a file extension to a trace language (fallback when unknown).</summary>
    public static TraceLanguage LanguageFromExtension(string? path, TraceLanguage fallback = TraceLanguage.Unknown)
    {
        string ext = Path.GetExtension(path ?? string.Empty).ToLowerInvariant();
        return ext switch
        {
            ".cs" or ".vb" or ".fs" or ".razor" or ".cshtml" or ".xaml" => TraceLanguage.DotNet,
            ".py" => TraceLanguage.Python,
            ".js" or ".mjs" or ".cjs" or ".jsx" or ".ts" or ".tsx" or ".mts" or ".cts" or ".vue" => TraceLanguage.JavaScript,
            ".java" or ".kt" or ".kts" or ".scala" or ".groovy" => TraceLanguage.Java,
            ".rs" => TraceLanguage.Rust,
            _ => fallback
        };
    }

    /// <summary>Normalizes a path from a trace: strips file:// and webpack:// prefixes and a leading "./".</summary>
    public static string NormalizePath(string path)
    {
        string p = path.Trim().Trim('"', '\'');
        if (p.StartsWith("file:///", StringComparison.OrdinalIgnoreCase))
        {
            p = p[8..];
            if (p.Length > 2 && p[1] != ':' && !p.StartsWith('/'))
            {
                p = "/" + p;
            }
        }
        else if (p.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
        {
            p = p[7..];
        }

        int webpack = p.IndexOf("webpack:///", StringComparison.OrdinalIgnoreCase);
        if (webpack >= 0)
        {
            p = p[(webpack + 11)..];
        }

        if (p.StartsWith("./", StringComparison.Ordinal) || p.StartsWith(".\\", StringComparison.Ordinal))
        {
            p = p[2..];
        }

        int query = p.IndexOf('?');
        if (query > 0 && p.Contains("://", StringComparison.Ordinal))
        {
            p = p[..query];
        }

        return Uri.UnescapeDataString(p);
    }

    private static StackFrameRef Frame(string file, string line, string col, string? method, TraceLanguage language, string raw) =>
        new(NormalizePath(file), ParseInt(line), ParseInt(col), method, language, IsExternalPath(file), raw);

    private static bool IsExternalPath(string file)
    {
        string f = file.Replace('\\', '/');
        return f.StartsWith("/rustc/", StringComparison.Ordinal)
               || f.Contains("/.cargo/registry/", StringComparison.Ordinal)
               || f.Contains("node_modules/", StringComparison.Ordinal)
               || f.StartsWith("node:", StringComparison.Ordinal);
    }

    private static int? ParseInt(string value) =>
        int.TryParse(value, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int n) ? n : null;

    private static bool NextNonEmptyMatches(string[] lines, int index, Regex regex, int lookahead)
    {
        for (int j = index + 1; j < lines.Length && j <= index + lookahead; j++)
        {
            if (regex.IsMatch(lines[j].Trim()))
            {
                return true;
            }
        }

        return false;
    }

    private static bool NextLineIsRustAt(string[] lines, int index) =>
        index + 1 < lines.Length && RustAtRegex().IsMatch(lines[index + 1].Trim());

    private static string RustPanicType(string message)
    {
        if (message.Contains("unwrap()", StringComparison.Ordinal) && message.Contains("None", StringComparison.Ordinal))
        {
            return "panic: unwrap on None";
        }

        if (message.Contains("unwrap()", StringComparison.Ordinal) && message.Contains("Err", StringComparison.Ordinal))
        {
            return "panic: unwrap on Err";
        }

        if (message.Contains("index out of bounds", StringComparison.OrdinalIgnoreCase))
        {
            return "panic: index out of bounds";
        }

        if (message.Contains("overflow", StringComparison.OrdinalIgnoreCase))
        {
            return "panic: arithmetic overflow";
        }

        return "panic";
    }

    private static bool IsRustExternal(string? file, string? symbol)
    {
        if (file is not null && IsExternalPath(file))
        {
            return true;
        }

        if (file is not null && file.Replace('\\', '/').Contains("/library/std/", StringComparison.Ordinal))
        {
            return true;
        }

        return symbol is not null
               && (symbol.StartsWith("std::", StringComparison.Ordinal)
                   || symbol.StartsWith("core::", StringComparison.Ordinal)
                   || symbol.StartsWith("alloc::", StringComparison.Ordinal)
                   || symbol.StartsWith("rust_begin_unwind", StringComparison.Ordinal)
                   || symbol.StartsWith("__rust", StringComparison.Ordinal)
                   || symbol.StartsWith("<core::", StringComparison.Ordinal)
                   || symbol.StartsWith("<alloc::", StringComparison.Ordinal)
                   || symbol.StartsWith("<std::", StringComparison.Ordinal));
    }

    private static bool IsPythonExternal(string file)
    {
        string f = file.Replace('\\', '/');
        return f.Contains("site-packages/", StringComparison.OrdinalIgnoreCase)
               || f.Contains("dist-packages/", StringComparison.OrdinalIgnoreCase)
               || f.StartsWith("<frozen", StringComparison.Ordinal)
               || f.StartsWith('<')
               || PythonStdLibRegex().IsMatch(f);
    }

    private static bool IsJsExternal(string file)
    {
        string f = file.Replace('\\', '/');
        return f.StartsWith("node:", StringComparison.Ordinal)
               || f.StartsWith("internal/", StringComparison.Ordinal)
               || f.Contains("node_modules/", StringComparison.Ordinal)
               || f.Contains("<anonymous>", StringComparison.Ordinal)
               || f == "native";
    }

    private static bool IsJavaExternal(string method) =>
        method.StartsWith("java.", StringComparison.Ordinal)
        || method.StartsWith("javax.", StringComparison.Ordinal)
        || method.StartsWith("jdk.", StringComparison.Ordinal)
        || method.StartsWith("sun.", StringComparison.Ordinal)
        || method.StartsWith("com.sun.", StringComparison.Ordinal)
        || method.StartsWith("kotlin.", StringComparison.Ordinal)
        || method.StartsWith("kotlinx.", StringComparison.Ordinal)
        || method.StartsWith("scala.", StringComparison.Ordinal)
        || method.StartsWith("org.junit.", StringComparison.Ordinal)
        || method.StartsWith("org.springframework.", StringComparison.Ordinal)
        || method.StartsWith("org.apache.", StringComparison.Ordinal);

    private static bool IsDotNetExternal(string method) =>
        method.StartsWith("System.", StringComparison.Ordinal)
        || method.StartsWith("Microsoft.", StringComparison.Ordinal)
        || method.StartsWith("MS.", StringComparison.Ordinal)
        || method.StartsWith("Windows.", StringComparison.Ordinal)
        || method.StartsWith("Xunit.", StringComparison.Ordinal)
        || method.StartsWith("NUnit.", StringComparison.Ordinal)
        || method.StartsWith("Newtonsoft.", StringComparison.Ordinal)
        || method.StartsWith("lambda_method", StringComparison.Ordinal);

    private static string StripJavaModule(string method)
    {
        int slash = method.LastIndexOf('/');
        return slash >= 0 ? method[(slash + 1)..] : method;
    }

    /// <summary>com.shop.orders.OrderService.submit + OrderService.java => com/shop/orders/OrderService.java.</summary>
    private static string JavaPathFromMethod(string method, string fileName)
    {
        string[] parts = method.Split('.');
        // Package = leading lowercase segments (classes start uppercase; inner classes use '$').
        var package = new List<string>();
        foreach (string part in parts)
        {
            if (part.Length > 0 && char.IsLower(part[0]))
            {
                package.Add(part);
            }
            else
            {
                break;
            }
        }

        return package.Count == 0 ? fileName : string.Join('/', package) + "/" + fileName;
    }

    // .NET: "   at Shop.Orders.OrderService.Submit(Order order) in C:\src\Shop\OrderService.cs:line 42"
    [GeneratedRegex(@"^at\s+(?<method>[^\s(][^(]*\([^)]*\))\s+in\s+(?<file>.+?):line\s+(?<line>\d+)\s*$")]
    private static partial Regex DotNetFrameWithFileRegex();

    // .NET without a file: "   at System.Linq.Enumerable.First[TSource](IEnumerable`1 source)"
    [GeneratedRegex(@"^at\s+(?<method>(?:[\w`<>\[\],|]+\.)+[\w`<>\[\],|]+\([^)]*\))\s*$")]
    private static partial Regex DotNetFrameNoFileRegex();

    // .NET / Java exception header: "System.NullReferenceException: Object reference not set..." (optional "Unhandled exception. ")
    [GeneratedRegex(@"^(?:Unhandled exception\.\s*|Unhandled Exception:\s*)?(?<type>(?:[A-Za-z_][\w`]*\.)+[A-Za-z_]\w*(?:Exception|Error|Fault))(?::\s*(?<msg>.*))?$")]
    private static partial Regex DotNetHeaderRegex();

    // Python frame: '  File "/app/main.py", line 10, in main'
    [GeneratedRegex(@"^\s*File ""(?<file>[^""]+)"", line (?<line>\d+)(?:, in (?<method>.+))?\s*$")]
    private static partial Regex PythonFrameRegex();

    // Python final line: "KeyError: 'id'" / "ValueError" / "requests.exceptions.HTTPError: 404"
    [GeneratedRegex(@"^(?<type>[A-Za-z_][\w.]*)(?::\s*(?<msg>.*))?$")]
    private static partial Regex PythonExceptionRegex();

    [GeneratedRegex(@"/lib/python\d(?:\.\d+)?/|\\Lib\\|/Lib/", RegexOptions.IgnoreCase)]
    private static partial Regex PythonStdLibRegex();

    // V8: "at fn (/app/x.js:10:5)", "at async fn (file:///C:/x.ts:3:9)", "at /app/x.js:10:5", "at new Foo (x.js:1:2)"
    [GeneratedRegex(@"^at\s+(?:(?<method>.+?)\s+\()?(?<file>(?:[A-Za-z]:[\\/]|file:///|https?://|webpack:///|node:|/|\.{1,2}[\\/])?[^()\s]*?):(?<line>\d+):(?<col>\d+)\)?$")]
    private static partial Regex JsFrameRegex();

    // Firefox / Safari: "handleClick@http://localhost:3000/static/js/main.js:120:15"
    [GeneratedRegex(@"^(?<method>[\w$.<>/]*)@(?<file>.+?):(?<line>\d+):(?<col>\d+)$")]
    private static partial Regex FirefoxFrameRegex();

    // JS header: "TypeError: Cannot read properties of undefined (reading 'map')", "Uncaught ReferenceError: x is not defined"
    [GeneratedRegex(@"^(?:Uncaught\s+(?:\(in promise\)\s+)?)?(?<type>[A-Z]\w*(?:Error|Exception|Rejection))(?::\s*(?<msg>.*))?$")]
    private static partial Regex JsHeaderRegex();

    // Java frame: "at com.shop.OrderService.submit(OrderService.java:42)", "(Native Method)", "(Unknown Source)"
    [GeneratedRegex(@"^at\s+(?<method>[\w$.<>/\-]+)\((?:(?<file>[\w$.\-]+\.(?:java|kt|kts|scala|groovy|clj))(?::(?<line>\d+))?|Native Method|Unknown Source(?::\d+)?|SourceFile(?::\d+)?)\)$")]
    private static partial Regex JavaFrameRegex();

    [GeneratedRegex(@"^Exception in thread ""[^""]*""\s+(?<type>[\w$.]+)(?::\s*(?<msg>.*))?$")]
    private static partial Regex JavaThreadHeaderRegex();

    [GeneratedRegex(@"^Caused by:\s+(?<type>[\w$.]+)(?::\s*(?<msg>.*))?$")]
    private static partial Regex JavaCausedByRegex();

    [GeneratedRegex(@"^\.\.\.\s+\d+\s+(?:more|common frames omitted)$")]
    private static partial Regex JavaMoreRegex();

    // MSBuild / Roslyn / tsc: "src\Foo.cs(12,5): error CS1002: ; expected [C:\x\Foo.csproj]"
    [GeneratedRegex(@"^(?:\d+>)?(?<file>[^\s(][^(]*?)\((?<line>\d+),(?<col>\d+)(?:,\d+,\d+)?\)\s*:\s*error\s+(?<code>[A-Z]{1,6}\d+)\s*:\s*(?<msg>.+?)(?:\s+\[[^\]]+\])?$")]
    private static partial Regex MsBuildErrorRegex();

    // tsc --pretty: "src/app.ts:3:5 - error TS2322: Type 'string' is not assignable to type 'number'."
    [GeneratedRegex(@"^(?<file>\S+?):(?<line>\d+):(?<col>\d+)\s+-\s+error\s+(?<code>TS\d+):\s*(?<msg>.+)$")]
    private static partial Regex TscPrettyErrorRegex();

    // Rust >= 1.73: "thread 'main' panicked at src/main.rs:5:13:"
    [GeneratedRegex(@"^thread '(?<thread>[^']*)' panicked at (?<file>[^\s:'][^:\s]*):(?<line>\d+):(?<col>\d+):?$")]
    private static partial Regex RustPanicNewRegex();

    // Rust < 1.73: "thread 'main' panicked at 'called `Option::unwrap()` on a `None` value', src/main.rs:5:13"
    [GeneratedRegex(@"^thread '(?<thread>[^']*)' panicked at '(?<msg>.*)', (?<file>[^:\s]+):(?<line>\d+):(?<col>\d+)$")]
    private static partial Regex RustPanicOldRegex();

    [GeneratedRegex(@"^error(?:\[(?<code>E\d{4})\])?:\s*(?<msg>.+)$")]
    private static partial Regex RustCompileHeaderRegex();

    [GeneratedRegex(@"^-->\s*(?<file>[^:\s][^:]*?):(?<line>\d+):(?<col>\d+)$")]
    private static partial Regex RustArrowRegex();

    [GeneratedRegex(@"^\s*(?<idx>\d+):\s+(?<sym>\S.*)$")]
    private static partial Regex RustBacktraceSymbolRegex();

    [GeneratedRegex(@"^at\s+(?<file>.+?):(?<line>\d+)(?::(?<col>\d+))?$")]
    private static partial Regex RustAtRegex();
}
