using System.Text.Json;
using System.Text.RegularExpressions;

namespace Maswadda.Application.StagedWriting;

/// <summary>What a plan step does to a file.</summary>
public enum PlannedChangeAction
{
    Create = 0,
    Modify = 1,
    Delete = 2
}

/// <summary>One step of a staged plan: a file to create, change or delete, and why.</summary>
/// <param name="RelativePath">Path relative to the repository root, '/'-separated.</param>
/// <param name="Action">Create, modify or delete.</param>
/// <param name="Reason">Why (shown to the user, the model and Claude Code).</param>
public sealed record PlannedFileChange(string RelativePath, PlannedChangeAction Action, string Reason);

/// <summary>
/// Reads the plan a model proposes: a JSON array of {path, action, reason} objects, or lines such as
/// "MODIFY src/App.cs - add the command". Unsafe paths (absolute, "..", inside .git or .maswadda) are dropped.
/// </summary>
public static partial class StagedPlanParser
{
    public static IReadOnlyList<PlannedFileChange> Parse(string? modelOutput)
    {
        if (string.IsNullOrWhiteSpace(modelOutput))
        {
            return [];
        }

        IReadOnlyList<PlannedFileChange> fromJson = TryParseJson(modelOutput);
        List<PlannedFileChange> steps = fromJson.Count > 0 ? [.. fromJson] : [.. ParseLines(modelOutput)];
        return steps
            .GroupBy(step => step.RelativePath, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .ToList();
    }

    /// <summary>
    /// A clean repository-relative path ('/'-separated, no quotes or leading "./"), or null when the path is empty, absolute,
    /// leaves the repository, or points into .git or .maswadda.
    /// </summary>
    public static string? NormalizePath(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        string path = raw.Trim().Trim('`', '"', '\'', '*', ',', ';', ':', '(', ')').Replace('\\', '/').Trim();
        while (path.StartsWith("./", StringComparison.Ordinal))
        {
            path = path[2..];
        }

        if (path.Length == 0 || path.StartsWith('/') || path.Contains(':') || path.EndsWith('/'))
        {
            return null;
        }

        string[] segments = path.Split('/');
        if (segments.Any(s => s.Length == 0 || s == "." || s == ".."))
        {
            return null;
        }

        if (segments[0].Equals(".git", StringComparison.OrdinalIgnoreCase) || segments[0].Equals(".maswadda", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return path.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || segments.Any(s => s.IndexOfAny(['<', '>', '|', '?', '*', '"']) >= 0)
            ? null
            : path;
    }

    public static PlannedChangeAction? ParseAction(string? raw) => raw?.Trim().ToUpperInvariant() switch
    {
        "CREATE" or "ADD" or "NEW" or "CREATED" or "ADDED" => PlannedChangeAction.Create,
        "MODIFY" or "UPDATE" or "EDIT" or "CHANGE" or "MODIFIED" or "UPDATED" or "CHANGED" => PlannedChangeAction.Modify,
        "DELETE" or "REMOVE" or "DELETED" or "REMOVED" => PlannedChangeAction.Delete,
        _ => null
    };

    private static IReadOnlyList<PlannedFileChange> TryParseJson(string text)
    {
        int start = text.IndexOf('[');
        int end = text.LastIndexOf(']');
        if (start < 0 || end <= start)
        {
            return [];
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(text[start..(end + 1)], new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip
            });
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                return [];
            }

            var steps = new List<PlannedFileChange>();
            foreach (JsonElement element in document.RootElement.EnumerateArray())
            {
                if (element.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                string? path = NormalizePath(ReadString(element, "path", "file", "filename", "filePath", "file_path"));
                PlannedChangeAction? action = ParseAction(ReadString(element, "action", "op", "operation", "change", "type"));
                if (path is null)
                {
                    continue;
                }

                string reason = ReadString(element, "reason", "why", "description", "purpose", "summary")?.Trim() ?? string.Empty;
                steps.Add(new PlannedFileChange(path, action ?? PlannedChangeAction.Modify, reason));
            }

            return steps;
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static string? ReadString(JsonElement element, params string[] names)
    {
        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (names.Any(n => n.Equals(property.Name, StringComparison.OrdinalIgnoreCase)) && property.Value.ValueKind == JsonValueKind.String)
            {
                return property.Value.GetString();
            }
        }

        return null;
    }

    private static IEnumerable<PlannedFileChange> ParseLines(string text)
    {
        foreach (string rawLine in text.Split('\n'))
        {
            Match match = PlanLine().Match(rawLine.Trim());
            if (!match.Success)
            {
                continue;
            }

            string? path = NormalizePath(match.Groups["path"].Value);
            PlannedChangeAction? action = ParseAction(match.Groups["action"].Value);
            if (path is null || action is null)
            {
                continue;
            }

            yield return new PlannedFileChange(path, action.Value, match.Groups["reason"].Value.Trim());
        }
    }

    // "- MODIFY `src/App.cs` — add the command", "1. Create: docs/x.md: why", "DELETE old.txt"
    [GeneratedRegex(@"^(?:[-*+•]|\d+[.)])?\s*\**(?<action>create|add|new|modify|update|edit|change|delete|remove)\**\s*[:\-–—]?\s*`?(?<path>[^\s`]+)`?\s*(?:(?:[:\-–—]|\(|because)\s*(?<reason>.*?)\)?)?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PlanLine();
}
