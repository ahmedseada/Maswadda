using Maswadda.Application.Validation;

namespace Maswadda.Application.CodeCheck;

/// <summary>
/// Maps task packets, staged executor changes and snippet proposals onto agent L's <see cref="ValidationRequest"/>, so a
/// "validate" step (or the Checker's "Build in sandbox") runs the project's real build and tests through
/// <see cref="IValidationRunner"/> in an isolated workspace. No runner or workspace code lives here.
/// </summary>
public static class CodeTaskValidation
{
    /// <summary>
    /// Validates the packet's <see cref="CodeTaskPacket.TargetRepoFolder"/> with <paramref name="stagedChanges"/> written
    /// over it (added/modified files become overlays; deletions cannot be overlaid and are reported by
    /// <see cref="UnsupportedDeletions"/>). Without a target folder, the packet's first snippet is validated on its own.
    /// Returns null when there is nothing to validate.
    /// </summary>
    public static ValidationRequest? ForPacket(
        CodeTaskPacket packet,
        IReadOnlyList<CodeFileChange>? stagedChanges = null,
        ValidationRunOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(packet);
        if (!string.IsNullOrWhiteSpace(packet.TargetRepoFolder))
        {
            return ValidationRequest.ForFolder(packet.TargetRepoFolder, options) with { Overlays = ToOverlays(stagedChanges ?? []) };
        }

        CodeSnippet? snippet = packet.Snippets.FirstOrDefault();
        return snippet is null ? null : ValidationRequest.ForSnippet(snippet.Language, snippet.Code, options);
    }

    /// <summary>Validates a generated snippet on its own (L's runner scaffolds a project around it).</summary>
    public static ValidationRequest ForSnippet(SnippetProposal proposal, ValidationRunOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(proposal);
        return ValidationRequest.ForSnippet(proposal.Language, proposal.Code, options);
    }

    /// <summary>Added and modified files as workspace overlays (the last change to a path wins).</summary>
    public static IReadOnlyList<WorkspaceOverlayFile> ToOverlays(IEnumerable<CodeFileChange> changes)
    {
        var byPath = new Dictionary<string, WorkspaceOverlayFile>(StringComparer.OrdinalIgnoreCase);
        foreach (CodeFileChange change in changes)
        {
            string path = change.RelativePath.Replace('\\', '/');
            if (change.Kind == CodeFileChangeKind.Delete || change.ProposedText is null)
            {
                byPath.Remove(path);
                continue;
            }

            byPath[path] = new WorkspaceOverlayFile(path, change.ProposedText);
        }

        return byPath.Values.ToList();
    }

    /// <summary>Deleted files, which overlays cannot express (run those steps inside a staging workspace instead).</summary>
    public static IReadOnlyList<string> UnsupportedDeletions(IEnumerable<CodeFileChange> changes) =>
        changes.Where(c => c.Kind == CodeFileChangeKind.Delete).Select(c => c.RelativePath.Replace('\\', '/')).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
}
