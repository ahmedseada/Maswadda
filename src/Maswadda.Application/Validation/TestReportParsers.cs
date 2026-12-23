using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Maswadda.Application.Validation;

/// <summary>Reads Visual Studio TRX files written by <c>dotnet test --logger trx</c>.</summary>
public static partial class TrxResultParser
{
    private static readonly HashSet<string> FailedOutcomes = new(StringComparer.OrdinalIgnoreCase) { "Failed", "Error", "Timeout", "Aborted" };
    private static readonly HashSet<string> SkippedOutcomes = new(StringComparer.OrdinalIgnoreCase) { "NotExecuted", "Inconclusive", "Pending", "NotRunnable", "Disconnected" };

    public static TestReport Parse(string xml)
    {
        XDocument doc = ReportXml.Load(xml);
        var results = doc.Descendants().Where(e => e.Name.LocalName == "UnitTestResult").ToList();
        int passed = 0, failed = 0, skipped = 0;
        var failures = new List<TestFailure>();
        foreach (XElement result in results)
        {
            string outcome = (string?)result.Attribute("outcome") ?? string.Empty;
            if (FailedOutcomes.Contains(outcome))
            {
                failed++;
                XElement? errorInfo = result.Descendants().FirstOrDefault(e => e.Name.LocalName == "ErrorInfo");
                string message = errorInfo?.Elements().FirstOrDefault(e => e.Name.LocalName == "Message")?.Value.Trim() ?? outcome;
                string stack = errorInfo?.Elements().FirstOrDefault(e => e.Name.LocalName == "StackTrace")?.Value ?? string.Empty;
                (string? file, int? line) = FirstStackLocation(stack);
                failures.Add(new TestFailure(
                    (string?)result.Attribute("testName") ?? "(unnamed test)",
                    ReportXml.Trim(message, 2000),
                    file,
                    line,
                    string.IsNullOrWhiteSpace(stack) ? null : ReportXml.Trim(stack.Trim(), 4000)));
            }
            else if (SkippedOutcomes.Contains(outcome))
            {
                skipped++;
            }
            else
            {
                passed++;
            }
        }

        TestTotals totals;
        if (results.Count > 0)
        {
            totals = new TestTotals(results.Count, passed, failed, skipped);
        }
        else
        {
            XElement? counters = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "Counters");
            int Count(string name) => int.TryParse((string?)counters?.Attribute(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : 0;
            totals = new TestTotals(Count("total"), Count("passed"), Count("failed") + Count("error") + Count("timeout") + Count("aborted"), Count("notExecuted"));
        }

        XElement? times = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "Times");
        TimeSpan? duration = null;
        if (DateTimeOffset.TryParse((string?)times?.Attribute("start"), CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTimeOffset start) &&
            DateTimeOffset.TryParse((string?)times?.Attribute("finish"), CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTimeOffset finish) &&
            finish >= start)
        {
            duration = finish - start;
        }

        return new TestReport(totals, failures, duration);
    }

    /// <summary>The first "in C:\path\File.cs:line 12" frame of a .NET stack trace.</summary>
    public static (string? File, int? Line) FirstStackLocation(string? stackTrace)
    {
        if (string.IsNullOrWhiteSpace(stackTrace))
        {
            return (null, null);
        }

        Match match = DotNetFrame().Match(stackTrace);
        return match.Success && int.TryParse(match.Groups["line"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int line)
            ? (match.Groups["file"].Value.Trim(), line)
            : (null, null);
    }

    [GeneratedRegex(@"\sin\s+(?<file>.+?):line\s+(?<line>\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex DotNetFrame();
}

/// <summary>Reads JUnit XML (pytest --junitxml, vitest/jest-junit, node --test junit reporter, others).</summary>
public static partial class JUnitResultParser
{
    public static TestReport Parse(string xml)
    {
        XDocument doc = ReportXml.Load(xml);
        int passed = 0, failed = 0, skipped = 0;
        double seconds = 0;
        var failures = new List<TestFailure>();
        foreach (XElement testCase in doc.Descendants().Where(e => e.Name.LocalName == "testcase"))
        {
            seconds += ReadSeconds(testCase.Attribute("time"));
            XElement? problem = testCase.Elements().FirstOrDefault(e => e.Name.LocalName is "failure" or "error");
            if (problem is not null)
            {
                failed++;
                string details = problem.Value.Trim();
                string message = (string?)problem.Attribute("message") is { Length: > 0 } m ? m : FirstLine(details) ?? problem.Name.LocalName;
                string? file = (string?)testCase.Attribute("file");
                int? line = int.TryParse((string?)testCase.Attribute("line"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int l) ? l : null;
                if (file is null || line is null)
                {
                    (string? foundFile, int? foundLine) = FindLocation(details, file);
                    file ??= foundFile;
                    line ??= foundLine;
                }
                else if (line is not null)
                {
                    // pytest's xunit1 "line" attribute is 0-based (the def line); the traceback has the failing line.
                    (string? tbFile, int? tbLine) = FindLocation(details, file);
                    if (tbFile is not null && tbLine is not null && SameFile(tbFile, file))
                    {
                        line = tbLine;
                    }
                    else
                    {
                        line += 1;
                    }
                }

                failures.Add(new TestFailure(TestName(testCase), ReportXml.Trim(message, 2000), file, line,
                    string.IsNullOrWhiteSpace(details) ? null : ReportXml.Trim(details, 4000)));
            }
            else if (testCase.Elements().Any(e => e.Name.LocalName == "skipped"))
            {
                skipped++;
            }
            else
            {
                passed++;
            }
        }

        XElement root = doc.Root!;
        double rootSeconds = ReadSeconds(root.Attribute("time"));
        if (rootSeconds <= 0 && root.Name.LocalName == "testsuites")
        {
            rootSeconds = root.Elements().Where(e => e.Name.LocalName == "testsuite").Sum(e => ReadSeconds(e.Attribute("time")));
        }

        TimeSpan? duration = rootSeconds > 0 ? TimeSpan.FromSeconds(rootSeconds) : seconds > 0 ? TimeSpan.FromSeconds(seconds) : null;
        return new TestReport(new TestTotals(passed + failed + skipped, passed, failed, skipped), failures, duration);
    }

    private static string TestName(XElement testCase)
    {
        string name = (string?)testCase.Attribute("name") ?? "(unnamed test)";
        string? className = (string?)testCase.Attribute("classname");
        return string.IsNullOrWhiteSpace(className) || name.StartsWith(className, StringComparison.Ordinal) ? name : $"{className}.{name}";
    }

    private static double ReadSeconds(XAttribute? attribute) =>
        double.TryParse((string?)attribute, NumberStyles.Float, CultureInfo.InvariantCulture, out double s) && s > 0 ? s : 0;

    private static string? FirstLine(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();

    private static bool SameFile(string a, string b) =>
        Path.GetFileName(a).Equals(Path.GetFileName(b), StringComparison.OrdinalIgnoreCase);

    /// <summary>The first source location in a failure text that is not inside node_modules or the runtime.</summary>
    public static (string? File, int? Line) FindLocation(string? text, string? preferFile = null)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return (null, null);
        }

        (string File, int Line)? first = null;
        foreach (Match match in SourceLocation().Matches(text))
        {
            string file = match.Groups["file"].Value.Trim().Trim('(', '"', '\'');
            if (file.Contains("node_modules", StringComparison.OrdinalIgnoreCase) || file.StartsWith("node:", StringComparison.Ordinal) ||
                file.Contains("site-packages", StringComparison.OrdinalIgnoreCase) || file.Contains("_pytest", StringComparison.Ordinal))
            {
                continue;
            }

            if (!int.TryParse(match.Groups["line"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int line))
            {
                continue;
            }

            if (file.StartsWith("file:///", StringComparison.OrdinalIgnoreCase))
            {
                file = Uri.UnescapeDataString(file["file:///".Length..]).Replace('/', Path.DirectorySeparatorChar);
            }

            if (preferFile is not null && SameFile(file, preferFile))
            {
                return (file, line);
            }

            first ??= (file, line);
        }

        return first is { } f ? (f.File, f.Line) : (null, null);
    }

    // file.py:12 · C:\x\file.ts:12:5 · (file:///C:/x/a.test.js:3:9) · File "x.py", line 3
    [GeneratedRegex(@"(?<file>(?:file:///)?(?:[A-Za-z]:)?[^\s:""'()<>|*?]+\.(?:py|js|mjs|cjs|jsx|ts|tsx|mts|cts|rs|go|cs|fs|vb))(?::|"",\s*line\s+)(?<line>\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex SourceLocation();
}

/// <summary>Safe XML loading shared by the report parsers (no DTDs, no external entities).</summary>
internal static class ReportXml
{
    public static XDocument Load(string xml)
    {
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, IgnoreComments = true };
        using var stringReader = new StringReader(xml);
        using var reader = XmlReader.Create(stringReader, settings);
        return XDocument.Load(reader);
    }

    public static string Trim(string text, int max) => text.Length <= max ? text : text[..max] + "…";
}
