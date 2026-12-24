using Idrak.Text.Abstractions;
using Idrak.Text.Generation;
using Maswadda.Application.Ports;

namespace Maswadda.Ai.Idrak;

/// <summary>A repository's files through Idrak's coding tools (<see cref="CodingTools.ListFiles"/>, read-only).</summary>
public sealed class IdrakRepoFileList : IRepoFileList
{
    /// <inheritdoc />
    public IReadOnlyList<string> List(string root, IReadOnlyList<string> skippedFolders, int max)
    {
        var tools = new CodingTools(root, new CodingToolOptions
        {
            ReadOnly = true,
            Languages = CodingLanguages.None,
            IgnoredDirectories = skippedFolders,
            MaxListedFiles = max
        });

        // Idrak answers with text for a model: a path per line, "(no files)", and a last "… N more" line when it was cut.
        string listing = tools.ListFiles();
        return listing == "(no files)" ? [] : [.. listing.Split('\n').Take(max)];
    }
}
