namespace Maswadda.Application.Git;

/// <summary>What git needs to only read, and how its answer is cleaned.</summary>
internal static class GitOutput
{
    /// <summary>Nothing of the folder's own setup runs, and names are not quoted.</summary>
    public static readonly string[] Safe = ["--no-pager", "-c", "core.fsmonitor=false", "-c", "core.quotepath=false"];

    /// <summary>No lock is taken in the .git folder, nothing is fetched, and git's messages are in English.</summary>
    public static readonly IReadOnlyDictionary<string, string> Quiet =
        new Dictionary<string, string> { ["GIT_OPTIONAL_LOCKS"] = "0", ["GIT_NO_LAZY_FETCH"] = "1", ["LC_ALL"] = "C" };

    /// <summary>The runner joins git's messages to its answer.</summary>
    public static string WithoutWarnings(string output) =>
        string.Join('\n', output.ReplaceLineEndings("\n").Split('\n').Where(l => !l.StartsWith("warning: ", StringComparison.Ordinal) && !l.StartsWith("hint: ", StringComparison.Ordinal)));
}
