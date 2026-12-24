using System.Text;

namespace Maswadda.Application.CodeHelp;

/// <summary>The text of a "What changed?" card: the files, what was left out, and the commit message at the end.</summary>
public static class ChangeCardText
{
    private const string CommitHeading = "Commit message:";

    public static string Write(ChangeSummary summary)
    {
        ArgumentNullException.ThrowIfNull(summary);
        var text = new StringBuilder();
        foreach ((FileChange file, string what) in summary.Files)
        {
            text.Append("- ").Append(file.Path).Append(" (").Append(Word(file)).Append(')');
            text.Append(what.Length == 0 ? string.Empty : $": {what}").Append('\n');
        }

        if (summary.LeftOut.Count > 0)
        {
            text.Append("\nNot covered:\n");
            foreach (string left in summary.LeftOut)
            {
                text.Append("- ").Append(left).Append('\n');
            }
        }

        return text.Append('\n').Append(CommitHeading).Append('\n').Append(summary.CommitMessage).ToString().TrimStart('\n');
    }

    /// <summary>The commit message at the end of the card's text, with the user's edits, or null.</summary>
    public static string? CommitMessageOf(string? text)
    {
        string all = (text ?? string.Empty).ReplaceLineEndings("\n");
        int heading = all.LastIndexOf(CommitHeading, StringComparison.Ordinal);
        string message = heading < 0 ? string.Empty : all[(heading + CommitHeading.Length)..].Trim();
        return message.Length == 0 ? null : message;
    }

    /// <summary>"new", "changed", "deleted" or "renamed from x".</summary>
    public static string Word(FileChange file)
    {
        ArgumentNullException.ThrowIfNull(file);
        return file.Kind switch
        {
            FileChangeKind.Added => "new",
            FileChangeKind.Deleted => "deleted",
            FileChangeKind.Renamed => $"renamed from {file.OldPath}",
            _ => "changed"
        };
    }
}
