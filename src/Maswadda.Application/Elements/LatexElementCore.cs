namespace Maswadda.Application.Elements;

/// <summary>Persisted data of a LaTeX element.</summary>
public sealed record LatexElementData
{
    /// <summary>Formula body without surrounding math delimiters.</summary>
    public string Source { get; init; } = LatexElementCore.DefaultSource;

    /// <summary>Display (block, centred) or inline style.</summary>
    public bool IsDisplayMode { get; init; } = true;

    /// <summary>Rendered font size in device-independent pixels.</summary>
    public double FontSize { get; init; } = LatexElementCore.DefaultFontSize;
}

/// <summary>
/// LaTeX element core: formula source, display/inline toggle, structural validation with line/column errors (braces,
/// \begin/\end, \left/\right), and copy as LaTeX or Markdown math. Rendering is done by the UI (WpfMath).
/// </summary>
public sealed partial class LatexElementCore : ElementCoreBase<LatexElementData>
{
    public const string DefaultSource = @"e^{i\pi} + 1 = 0";
    public const double DefaultFontSize = 20;
    public const double MinFontSize = 10;
    public const double MaxFontSize = 72;

    public LatexElementCore(LatexElementData? data = null)
        : base(data ?? new LatexElementData())
    {
    }

    /// <summary>Loads stored content; plain text becomes the formula, with $…$, $$…$$, \(…\) or \[…\] delimiters removed.</summary>
    public static LatexElementCore Load(string? stored) =>
        new(LoadData(stored, () => new LatexElementData(), legacy =>
        {
            (string body, bool? display) = StripDelimiters(legacy);
            return new LatexElementData { Source = body, IsDisplayMode = display ?? true };
        }));

    public string Source => Data.Source;

    public bool IsDisplayMode => Data.IsDisplayMode;

    /// <summary>Sets the formula. Pasted delimiters are removed and decide the display mode when present.</summary>
    public void SetSource(string? source)
    {
        (string body, bool? display) = StripDelimiters(source ?? string.Empty);
        Data = Data with { Source = body, IsDisplayMode = display ?? Data.IsDisplayMode };
    }

    public void SetDisplayMode(bool isDisplayMode) => Data = Data with { IsDisplayMode = isDisplayMode };

    public void ToggleDisplayMode() => SetDisplayMode(!Data.IsDisplayMode);

    public void SetFontSize(double fontSize) =>
        Data = Data with { FontSize = double.IsFinite(fontSize) ? Math.Clamp(fontSize, MinFontSize, MaxFontSize) : DefaultFontSize };

    /// <summary>Structural problems a renderer would reject, with 1-based line and column.</summary>
    public IReadOnlyList<ElementDiagnostic> Validate() => ValidateSource(Data.Source);

    /// <summary>"Copy as LaTeX": <c>\[ … \]</c> for display mode, <c>\( … \)</c> for inline.</summary>
    public string ToLatex() => Data.IsDisplayMode ? $"\\[\n{Data.Source}\n\\]" : $"\\({Data.Source}\\)";

    public override string ToPlainText() => Data.Source;

    /// <summary>Markdown math: a <c>$$</c> block in display mode, <c>$…$</c> inline.</summary>
    public override string ToMarkdown(string title) =>
        MarkdownBlocks.Heading(title) + (Data.IsDisplayMode ? $"$$\n{Data.Source}\n$$" : $"${Data.Source}$");

    /// <summary>Removes one pair of surrounding math delimiters. Returns the display mode they imply, or null when there were none.</summary>
    public static (string Body, bool? IsDisplayMode) StripDelimiters(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        string t = text.Trim();
        if (t.Length >= 4 && t.StartsWith("$$", StringComparison.Ordinal) && t.EndsWith("$$", StringComparison.Ordinal))
        {
            return (t[2..^2].Trim(), true);
        }

        if (t.Length >= 4 && t.StartsWith(@"\[", StringComparison.Ordinal) && t.EndsWith(@"\]", StringComparison.Ordinal))
        {
            return (t[2..^2].Trim(), true);
        }

        if (t.Length >= 4 && t.StartsWith(@"\(", StringComparison.Ordinal) && t.EndsWith(@"\)", StringComparison.Ordinal))
        {
            return (t[2..^2].Trim(), false);
        }

        if (t.Length >= 2 && t[0] == '$' && t[^1] == '$' && !t.StartsWith("$$", StringComparison.Ordinal))
        {
            return (t[1..^1].Trim(), false);
        }

        return (t, null);
    }

    /// <summary>Checks braces, \begin/\end and \left/\right pairing, stray $ and dangling ^ _ or backslash.</summary>
    public static IReadOnlyList<ElementDiagnostic> ValidateSource(string? source)
    {
        string text = source ?? string.Empty;
        List<ElementDiagnostic> errors = [];
        if (string.IsNullOrWhiteSpace(text))
        {
            errors.Add(new ElementDiagnostic(1, 1, "The formula is empty."));
            return errors;
        }

        Stack<(string Kind, string? Name, int Offset)> open = new();
        int i = 0;
        while (i < text.Length)
        {
            char ch = text[i];
            switch (ch)
            {
                case '%':
                    // Comment to the end of the line.
                    while (i < text.Length && text[i] != '\n')
                    {
                        i++;
                    }

                    continue;

                case '{':
                    open.Push(("{", null, i));
                    i++;
                    continue;

                case '}':
                    if (open.Count > 0 && open.Peek().Kind == "{")
                    {
                        open.Pop();
                    }
                    else
                    {
                        errors.Add(ElementDiagnostic.AtOffset(text, i, open.Count == 0
                            ? "Unexpected '}' with no matching '{'."
                            : $"'}}' closes a group while {Describe(open.Peek())} is still open."));
                    }

                    i++;
                    continue;

                case '$':
                    errors.Add(ElementDiagnostic.AtOffset(text, i, "Unexpected '$': the formula is already in math mode."));
                    i++;
                    continue;

                case '^':
                case '_':
                    if (NextSignificant(text, i + 1) is var next && (next >= text.Length || text[next] == '}'))
                    {
                        errors.Add(ElementDiagnostic.AtOffset(text, i, $"'{ch}' needs something after it."));
                    }

                    i++;
                    continue;

                case '\\':
                    i = ReadCommand(text, i, open, errors);
                    continue;

                default:
                    i++;
                    continue;
            }
        }

        foreach ((string kind, string? name, int offset) in open.Reverse())
        {
            errors.Add(ElementDiagnostic.AtOffset(text, offset, kind switch
            {
                "{" => "This '{' is never closed.",
                "begin" => $"\\begin{{{name}}} is never closed with \\end{{{name}}}.",
                _ => "\\left has no matching \\right."
            }));
        }

        errors.Sort((a, b) => a.Line != b.Line ? a.Line.CompareTo(b.Line) : a.Column.CompareTo(b.Column));
        return errors;
    }

    private static int ReadCommand(string text, int start, Stack<(string Kind, string? Name, int Offset)> open, List<ElementDiagnostic> errors)
    {
        int i = start + 1;
        if (i >= text.Length)
        {
            errors.Add(ElementDiagnostic.AtOffset(text, start, "A lone backslash ends the formula."));
            return i;
        }

        if (!char.IsAsciiLetter(text[i]))
        {
            // Control symbol such as \{ \} \\ \, \% \$ — consumes exactly one character.
            return i + 1;
        }

        int nameStart = i;
        while (i < text.Length && char.IsAsciiLetter(text[i]))
        {
            i++;
        }

        string command = text[nameStart..i];
        switch (command)
        {
            case "begin":
            case "end":
                (string? environment, int afterArgument) = ReadEnvironmentName(text, i);
                if (environment is null)
                {
                    errors.Add(ElementDiagnostic.AtOffset(text, start, $"\\{command} needs an environment name in braces, e.g. \\{command}{{matrix}}."));
                    return i;
                }

                if (command == "begin")
                {
                    open.Push(("begin", environment, start));
                }
                else if (open.Count > 0 && open.Peek().Kind == "begin" && open.Peek().Name == environment)
                {
                    open.Pop();
                }
                else
                {
                    errors.Add(ElementDiagnostic.AtOffset(text, start, open.Count == 0
                        ? $"\\end{{{environment}}} has no matching \\begin{{{environment}}}."
                        : $"\\end{{{environment}}} closes while {Describe(open.Peek())} is still open."));
                }

                return afterArgument;

            case "left":
                open.Push(("left", null, start));
                return i;

            case "right":
                if (open.Count > 0 && open.Peek().Kind == "left")
                {
                    open.Pop();
                }
                else
                {
                    errors.Add(ElementDiagnostic.AtOffset(text, start, open.Count == 0
                        ? "\\right has no matching \\left."
                        : $"\\right closes while {Describe(open.Peek())} is still open."));
                }

                return i;

            default:
                return i;
        }
    }

    private static (string? Name, int After) ReadEnvironmentName(string text, int from)
    {
        int i = NextSignificant(text, from);
        if (i >= text.Length || text[i] != '{')
        {
            return (null, from);
        }

        int close = text.IndexOf('}', i + 1);
        if (close < 0)
        {
            return (null, from);
        }

        string name = text[(i + 1)..close].Trim();
        return name.Length == 0 ? (null, close + 1) : (name, close + 1);
    }

    private static int NextSignificant(string text, int from)
    {
        int i = from;
        while (i < text.Length && char.IsWhiteSpace(text[i]))
        {
            i++;
        }

        return i;
    }

    private static string Describe((string Kind, string? Name, int Offset) frame) => frame.Kind switch
    {
        "{" => "a '{' group",
        "begin" => $"\\begin{{{frame.Name}}}",
        _ => "\\left"
    };
}
