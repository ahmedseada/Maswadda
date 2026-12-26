using System.Text.RegularExpressions;
using Maswadda.Application.StagedWriting;

namespace Maswadda.Application.AgenticCode;

/// <summary>Points out tests that went away: a worker can make a run green by removing what fails.</summary>
public static partial class LostTests
{
    /// <summary>One line for each file that lost tests, checks in them, or got tests that are skipped.</summary>
    public static IReadOnlyList<string> Find(IEnumerable<StagedFileDiff> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        var lines = new List<string>();
        foreach (StagedFileDiff file in files.Where(f => f.Kind != StagedChangeKind.Added && f.BaseText is not null))
        {
            int before = Tests().Count(file.BaseText!);
            if (before == 0)
            {
                continue;
            }

            if (file.Kind == StagedChangeKind.Deleted)
            {
                lines.Add($"{file.RelativePath} was deleted, with {Count(before, "test")}.");
                continue;
            }

            string after = file.StagedText ?? string.Empty;
            int lost = before - Tests().Count(after);
            int fewer = Checks().Count(file.BaseText!) - Checks().Count(after);
            int skipped = Skips().Count(after) - Skips().Count(file.BaseText!);
            if (lost > 0)
            {
                lines.Add($"{Count(lost, "test")} removed from {file.RelativePath}.");
            }
            else if (fewer > 0)
            {
                lines.Add($"The tests in {file.RelativePath} check less: {Count(fewer, "check")} removed.");
            }

            if (skipped > 0)
            {
                lines.Add($"{Count(skipped, "test")} in {file.RelativePath} {(skipped == 1 ? "is" : "are")} now skipped.");
            }
        }

        return lines;
    }

    private static string Count(int count, string what) => $"{count} {what}{(count == 1 ? string.Empty : "s")}";

    // A test that is only commented out no longer begins its line.
    [GeneratedRegex(@"^[ \t]*(?:\[(?:\w+\s*,\s*)*(?:Fact|Theory|Test|TestCase|TestMethod|DataTestMethod)\b|(?:async[ \t]+)?def[ \t]+test_|(?:it|test)(?:\.\w+)*\s*\(|#\[(?:\w+::)?test\]|func[ \t]+Test\w*\s*\(|@Test\b)", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex Tests();

    [GeneratedRegex(@"^[ \t]*(?:[^/\s#][^\r\n]*?)?(?:\bAssert\w*\s*[.(]|\bassert\w*[ \t!(.]|\bexpect\s*\(|\.Should\w*\s*\(|\bt\.(?:Error|Fatal)\w*\s*\(|\bVerify\w*\s*\()", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex Checks();

    [GeneratedRegex(@"\bSkip\s*=|\[Ignore\b|@(?:pytest\.mark\.|unittest\.)?skip\b|\b(?:it|test|describe)\.skip\s*\(|\bx(?:it|describe)\s*\(|#\[ignore|\bt\.Skip\w*\s*\(", RegexOptions.CultureInvariant)]
    private static partial Regex Skips();
}
