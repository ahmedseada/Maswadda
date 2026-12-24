using System.IO;
using System.Text.RegularExpressions;

namespace Maswadda.App.ProjectFolders;

/// <summary>Reads a folder the user typed or pasted. Only folders on this computer are accepted; nothing is cloned or downloaded.</summary>
public static partial class ProjectFolderText
{
    public const string WebAddressProblem =
        "This is a web address. A pad needs a folder on this computer: clone the repository first, then link the folder.";

    /// <summary>The full path, or why the text is not a folder that can be linked.</summary>
    public static (string? Folder, string? Problem) Read(string? text)
    {
        string value = text?.Trim().Trim('"').Trim() ?? string.Empty;
        if (value.Length == 0)
        {
            return (null, "Type or paste the path of a folder.");
        }

        if (value.StartsWith("file:", StringComparison.OrdinalIgnoreCase) && Uri.TryCreate(value, UriKind.Absolute, out Uri? file) && file.IsFile)
        {
            value = file.LocalPath;
        }

        if (WebAddress().IsMatch(value))
        {
            return (null, WebAddressProblem);
        }

        if (!Path.IsPathFullyQualified(value))
        {
            return (null, @"Give the full path of the folder, for example D:\Projects\MyApp.");
        }

        if (File.Exists(value))
        {
            return (null, "This is a file. Link the folder that holds it.");
        }

        return Directory.Exists(value)
            ? (Path.TrimEndingDirectorySeparator(Path.GetFullPath(value)), null)
            : (null, $"This folder was not found: {value}");
    }

    /// <summary>https://…, ssh://…, git@host:owner/repo, or a host and path without a scheme (github.com/owner/repo).</summary>
    [GeneratedRegex(@"^([a-z][a-z0-9+.-]+://|[\w.-]+@[\w.-]+:|(www\.)?[a-z0-9-]+(\.[a-z0-9-]+)*\.(com|org|net|io|dev)/)", RegexOptions.IgnoreCase)]
    private static partial Regex WebAddress();
}
