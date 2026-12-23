using System.Text;

namespace Maswadda.Application.Validation;

/// <summary>Markdown for the linked "Test results" card (readable even where the rich card view is not shown).</summary>
public static class ValidationReportFormatter
{
    public static string Headline(ValidationResult result)
    {
        TestTotals t = result.Totals;
        string skipped = t.Skipped > 0 ? $" · {t.Skipped} skipped" : string.Empty;
        return result.Status switch
        {
            ValidationStatus.Passed when result.BuildOnly => "✔ Builds (no tests found)",
            ValidationStatus.Passed => $"✔ All {t.Passed} tests passing{skipped}",
            ValidationStatus.Failed when result.BuildFailed => $"✖ Build failed: {Math.Max(1, result.Failures.Count)} error{(result.Failures.Count == 1 ? string.Empty : "s")}",
            ValidationStatus.Failed => $"✖ {Math.Max(t.Failed, result.Failures.Count)} failing · {t.Passed} passing{skipped}",
            ValidationStatus.TimedOut => "⏱ Timed out",
            ValidationStatus.Cancelled => "■ Cancelled",
            ValidationStatus.CouldNotRun => "⚠ Couldn't run",
            _ => "Not run"
        };
    }

    public static string ToMarkdown(ValidationResult result, string? sourceTitle = null)
    {
        var md = new StringBuilder();
        md.Append("## ").Append(Headline(result)).Append('\n');
        var context = new List<string>();
        if (!string.IsNullOrWhiteSpace(result.Command))
        {
            context.Add($"`{result.Command}`");
        }

        if (result.Duration > TimeSpan.Zero)
        {
            context.Add(ValidationBadge.FormatDuration(result.Duration));
        }

        if (result.StartedAt != default)
        {
            context.Add(result.StartedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture));
        }

        if (context.Count > 0)
        {
            md.Append(string.Join(" · ", context)).Append('\n');
        }

        md.Append(string.IsNullOrWhiteSpace(sourceTitle) ? string.Empty : $"Card: {sourceTitle}  \n")
          .Append("Target: ").Append(result.Target).Append('\n');

        if (!string.IsNullOrWhiteSpace(result.Reason))
        {
            md.Append('\n').Append(result.Reason).Append('\n');
        }

        foreach (string note in result.Notes)
        {
            md.Append("\n> ").Append(note).Append('\n');
        }

        if (result.Failures.Count > 0)
        {
            md.Append('\n');
            foreach (TestFailure failure in result.Failures)
            {
                md.Append("- **").Append(failure.Name).Append("**: ").Append(FirstLine(failure.Message, 240)).Append('\n');
                if (Location(failure, result.Target) is { } where)
                {
                    md.Append("  `").Append(where).Append("`\n");
                }
            }
        }

        return md.ToString();
    }

    /// <summary>"src/Calc.cs:12" relative to the validated folder when possible; "line 12" for snippets.</summary>
    public static string? Location(TestFailure failure, string? target)
    {
        if (failure.FilePath is null)
        {
            return failure.Line is { } l ? $"line {l}" : null;
        }

        string path = failure.FilePath;
        if (!string.IsNullOrWhiteSpace(target) && Path.IsPathFullyQualified(target) && Path.IsPathFullyQualified(path))
        {
            string relative = Path.GetRelativePath(target, path);
            if (!relative.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(relative))
            {
                path = relative.Replace('\\', '/');
            }
        }

        return failure.Line is { } line ? $"{path}:{line}" : path;
    }

    private static string FirstLine(string text, int max)
    {
        string line = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? string.Empty;
        return line.Length <= max ? line : line[..max] + "…";
    }
}
