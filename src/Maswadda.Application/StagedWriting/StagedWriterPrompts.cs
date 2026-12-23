using System.Text;
using System.Text.RegularExpressions;

namespace Maswadda.Application.StagedWriting;

/// <summary>Prompts for the local coder model (plan and per-file writing) and the reply parsing they need.</summary>
public static partial class StagedWriterPrompts
{
    /// <summary>Files longer than this are not sent to the local model to rewrite (it cannot reproduce them whole).</summary>
    public const int MaxFileCharsForModel = 12_000;

    /// <summary>How many repository paths the plan prompt lists.</summary>
    public const int MaxRepoPathsInPlanPrompt = 250;

    public static (string System, string User) Plan(CodeTaskPacket task, IReadOnlyList<string> repoFiles, string repoName)
    {
        const string system =
            "You are a careful senior software engineer. You plan code changes before anyone writes them. " +
            "Reply ONLY with a JSON array. Each element is an object: {\"path\": \"relative/path.ext\", \"action\": \"create\" | \"modify\" | \"delete\", \"reason\": \"one sentence\"}. " +
            "Use paths relative to the repository root with forward slashes. Prefer modifying existing files. Keep the plan small.";

        var user = new StringBuilder();
        user.Append("Repository: ").AppendLine(repoName);
        AppendTask(user, task);
        user.AppendLine();
        user.AppendLine("Files in the repository (partial list):");
        foreach (string path in repoFiles.Take(MaxRepoPathsInPlanPrompt))
        {
            user.Append("- ").AppendLine(path);
        }

        if (repoFiles.Count > MaxRepoPathsInPlanPrompt)
        {
            user.AppendLine($"- ... and {repoFiles.Count - MaxRepoPathsInPlanPrompt} more");
        }

        user.AppendLine();
        user.Append("Return the JSON array of file changes now.");
        return (system, user.ToString());
    }

    public static (string System, string User) WriteFile(
        CodeTaskPacket task,
        IReadOnlyList<PlannedFileChange> plan,
        PlannedFileChange file,
        string? currentContent,
        string? extraInstruction)
    {
        string language = LanguageHint(file.RelativePath);
        string system =
            "You are an expert software engineer. You write one file at a time. " +
            $"Reply with the COMPLETE new content of the file `{file.RelativePath}` in a single fenced code block (```{language}). " +
            "Do not leave parts out, do not write placeholders such as \"rest unchanged\", and do not add explanations outside the block.";

        var user = new StringBuilder();
        AppendTask(user, task);
        user.AppendLine();
        user.AppendLine("The whole plan (other files are written separately):");
        foreach (PlannedFileChange step in plan)
        {
            user.Append("- ").Append(step.Action.ToString().ToUpperInvariant()).Append(' ').Append(step.RelativePath);
            if (!string.IsNullOrWhiteSpace(step.Reason))
            {
                user.Append(": ").Append(step.Reason.Trim());
            }

            user.AppendLine();
        }

        user.AppendLine();
        user.Append("Now write `").Append(file.RelativePath).Append("` (").Append(file.Action.ToString().ToLowerInvariant()).Append(')');
        if (!string.IsNullOrWhiteSpace(file.Reason))
        {
            user.Append(": ").Append(file.Reason.Trim());
        }

        user.AppendLine(".");
        if (!string.IsNullOrWhiteSpace(currentContent))
        {
            user.AppendLine();
            user.AppendLine("Current content of the file:");
            string fence = Fence(currentContent);
            user.Append(fence).AppendLine(language).AppendLine(currentContent.TrimEnd()).AppendLine(fence);
        }

        if (!string.IsNullOrWhiteSpace(extraInstruction))
        {
            user.AppendLine();
            user.Append("Extra instruction from the user: ").AppendLine(extraInstruction.Trim());
        }

        user.AppendLine();
        user.Append("Reply with the complete file in one code block.");
        return (system, user.ToString());
    }

    /// <summary>
    /// The code the model wrote: the largest fenced block (``` or ~~~), or the whole reply without a leading
    /// "Here is ..." sentence when there is no fence.
    /// </summary>
    public static string ExtractCode(string? reply)
    {
        if (string.IsNullOrWhiteSpace(reply))
        {
            return string.Empty;
        }

        string best = string.Empty;
        foreach (Match match in FencedBlock().Matches(reply))
        {
            string body = match.Groups["body"].Value;
            if (body.Length > best.Length)
            {
                best = body;
            }
        }

        if (best.Length > 0)
        {
            return best.TrimEnd('\r', '\n') + "\n";
        }

        // An unterminated fence (the reply hit the token limit): take what follows it.
        Match open = OpenFence().Match(reply);
        if (open.Success)
        {
            return reply[(open.Index + open.Length)..].TrimEnd() + "\n";
        }

        string[] lines = reply.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        int first = lines.Length > 1 && LeadIn().IsMatch(lines[0]) ? 1 : 0;
        return string.Join('\n', lines.Skip(first)).Trim() + "\n";
    }

    /// <summary>A markdown fence longer than any backtick run inside <paramref name="content"/>.</summary>
    public static string Fence(string content)
    {
        int longest = 0;
        int run = 0;
        foreach (char ch in content)
        {
            run = ch == '`' ? run + 1 : 0;
            longest = Math.Max(longest, run);
        }

        return new string('`', Math.Max(3, longest + 1));
    }

    /// <summary>A fence language tag from the file extension ("csharp", "xml", "json" ...); empty when unknown.</summary>
    public static string LanguageHint(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".cs" => "csharp",
        ".csproj" or ".props" or ".targets" or ".xml" or ".xaml" or ".config" or ".resx" or ".slnx" => "xml",
        ".json" => "json",
        ".ts" => "typescript",
        ".tsx" => "tsx",
        ".js" or ".mjs" or ".cjs" => "javascript",
        ".html" or ".htm" or ".cshtml" or ".razor" => "html",
        ".css" => "css",
        ".scss" => "scss",
        ".py" => "python",
        ".md" => "markdown",
        ".sql" => "sql",
        ".ps1" or ".psm1" => "powershell",
        ".sh" => "bash",
        ".yml" or ".yaml" => "yaml",
        ".go" => "go",
        ".rs" => "rust",
        ".java" => "java",
        ".kt" => "kotlin",
        ".cpp" or ".cc" or ".hpp" or ".h" or ".c" => "cpp",
        _ => string.Empty
    };

    private static void AppendTask(StringBuilder user, CodeTaskPacket task)
    {
        if (!string.IsNullOrWhiteSpace(task.Title))
        {
            user.Append("Task title: ").AppendLine(task.Title.Trim());
        }

        user.AppendLine("Task:");
        user.AppendLine(string.IsNullOrWhiteSpace(task.Prompt) ? "(no description)" : task.Prompt.Trim());
        if (task.AcceptanceCriteria.Count > 0)
        {
            user.AppendLine();
            user.AppendLine("Acceptance criteria:");
            foreach (string criterion in task.AcceptanceCriteria)
            {
                user.Append("- ").AppendLine(criterion.Trim());
            }
        }

        IReadOnlyList<CodeTaskContextItem> context = task.ShareableContext;
        if (context.Count > 0)
        {
            user.AppendLine();
            user.AppendLine("Context:");
            foreach (CodeTaskContextItem item in context.Take(6))
            {
                string text = item.Text.Length > 2000 ? item.Text[..2000] + " ..." : item.Text;
                user.Append("## ").Append(item.Title).Append(" (").Append(item.Kind).AppendLine(")");
                user.AppendLine(text.Trim());
            }
        }
    }

    [GeneratedRegex(@"(?ms)^[ \t]*(?<fence>`{3,}|~{3,})[^\n]*\n(?<body>.*?)\n?[ \t]*\k<fence>[ \t]*$")]
    private static partial Regex FencedBlock();

    [GeneratedRegex(@"(?m)^[ \t]*(?:`{3,}|~{3,})[^\n]*\n")]
    private static partial Regex OpenFence();

    [GeneratedRegex(@"(?i)^\s*(here(?:'s| is)|sure|certainly|below is|the (?:complete|full|updated))\b.*:?\s*$")]
    private static partial Regex LeadIn();
}
