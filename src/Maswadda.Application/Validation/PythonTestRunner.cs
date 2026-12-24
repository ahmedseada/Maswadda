using System.Globalization;
using System.Text.RegularExpressions;

namespace Maswadda.Application.Validation;

/// <summary>
/// Running and reading <c>python -m unittest</c>, for a project that says its tests use only what comes with Python
/// (the app's draft folders). Every other Python project runs with pytest.
/// </summary>
public static partial class PythonTestRunner
{
    public const string UnittestHint = "unittest";

    /// <summary>The pyproject.toml lines that choose unittest.</summary>
    public const string UnittestMarker = "[tool.maswadda]\ntest-runner = \"unittest\"";

    public static bool UsesUnittest(string pyproject) => Marker().IsMatch(pyproject);

    /// <summary>True for output of a unittest run.</summary>
    public static bool IsUnittestOutput(string text) => RanLine().IsMatch(text);

    /// <summary>Totals and failures of a verbose unittest run (<c>-v</c>).</summary>
    public static TestReport ParseUnittest(string output)
    {
        string text = output.Replace("\r\n", "\n", StringComparison.Ordinal);
        Match ran = RanLine().Matches(text).LastOrDefault() ?? Match.Empty;
        if (!ran.Success)
        {
            return TestReport.Empty;
        }

        var failures = new List<TestFailure>();
        foreach (Match section in FailureSection().Matches(text))
        {
            string body = section.Groups["body"].Value.Trim();
            Match error = ErrorLine().Matches(body).LastOrDefault() ?? Match.Empty;
            Match frame = Frame().Matches(body).LastOrDefault() ?? Match.Empty;
            failures.Add(new TestFailure(
                section.Groups["name"].Value,
                error.Success ? error.Value.Trim() : "failed",
                frame.Success ? frame.Groups["file"].Value : null,
                frame.Success ? int.Parse(frame.Groups["line"].Value, CultureInfo.InvariantCulture) : null,
                body));
        }

        int total = int.Parse(ran.Groups["n"].Value, CultureInfo.InvariantCulture);
        Match skipped = Skipped().Match(text, ran.Index);
        int skippedCount = skipped.Success ? int.Parse(skipped.Groups["n"].Value, CultureInfo.InvariantCulture) : 0;
        return new TestReport(new TestTotals(total, Math.Max(0, total - failures.Count - skippedCount), failures.Count, skippedCount), failures);
    }

    /// <summary>The tests that passed or were skipped, by name (failures come from <see cref="ParseUnittest"/>).</summary>
    public static IEnumerable<(string Name, bool Skipped)> PassedOrSkipped(string output) =>
        ResultLine().Matches(output.Replace("\r\n", "\n", StringComparison.Ordinal))
            .Select(m => (m.Groups["name"].Value, m.Groups["result"].Value.StartsWith("skipped", StringComparison.Ordinal)));

    [GeneratedRegex(@"^\[tool\.maswadda\]\s*\n(?:[^\[\n]*\n)*?test-runner\s*=\s*""unittest""", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex Marker();

    [GeneratedRegex(@"^Ran (?<n>\d+) tests? in [\d.]+s", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex RanLine();

    [GeneratedRegex(@"skipped=(?<n>\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex Skipped();

    // "test_add (test_calc.CalcTests.test_add) ... ok"; a docstring's first line goes between the name and the dots.
    [GeneratedRegex(@"^(?<name>\w+) \([\w.]+\)(?:\n[^\n]*?)? \.\.\. (?<result>ok|skipped\b[^\n]*|expected failure)\s*$", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex ResultLine();

    [GeneratedRegex(@"^={70}\n(?:FAIL|ERROR): (?<name>\w+)[^\n]*\n(?:[^\n]*\n)??-{70}\n(?<body>.*?)(?=^={70}$|^-{70}$|\z)", RegexOptions.Multiline | RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex FailureSection();

    [GeneratedRegex(@"^[A-Za-z_][\w.]*(?:Error|Exception|Exit|Interrupt|Warning|Iteration)\b[^\n]*", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex ErrorLine();

    [GeneratedRegex(@"^\s*File ""(?<file>[^""\n]+)"", line (?<line>\d+)", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex Frame();
}
