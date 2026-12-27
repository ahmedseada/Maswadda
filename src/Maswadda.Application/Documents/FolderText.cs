using System.Text;
using Maswadda.Application.ClaudeCode;
using Maswadda.Application.Ports;
using Maswadda.Application.StagedWriting;

namespace Maswadda.Application.Documents;

/// <summary>The text files of a folder as parts to ask, labelled with their paths, and what was left out (or null).</summary>
public sealed record FolderFiles(IReadOnlyList<LongTextPart> Files, string? Notice);

/// <summary>The source files of a folder, and what was left out.</summary>
/// <param name="ForKeys">Files that hold keys or passwords, by their name or by what is in them.</param>
/// <param name="NotRead">Source files that are empty, too large, not readable or not text.</param>
/// <param name="Others">How many files are no source code.</param>
/// <param name="TooMany">How many source files are over the limit.</param>
public sealed record SourceFiles(IReadOnlyList<LongTextPart> Files, IReadOnlyList<string> ForKeys, IReadOnlyList<string> NotRead, int Others, int TooMany);

/// <summary>
/// Reads the text files of a folder for "Ask this folder" (C8). <see cref="ProjectFileFinder"/> says which files are offered:
/// build output, packages, tool folders and files that hold keys are not. Pictures, programs and very large files are skipped.
/// </summary>
public sealed class FolderText(ProjectFileFinder files)
{
    /// <summary>Larger files are data or generated code.</summary>
    public const int MaxFileBytes = 400 * 1024;

    private const int MaxFiles = 5_000;

    /// <summary>Reads in the background; <paramref name="progress"/> gets how many files were read.</summary>
    public Task<AiResult<FolderFiles>> ReadAsync(string root, IProgress<string>? progress = null, CancellationToken ct = default) =>
        Directory.Exists(root)
            ? Task.Run(() => Read(root, progress, ct), ct)
            : Task.FromResult(AiResult<FolderFiles>.Fail($"The folder was not found: {root}"));

    /// <summary>Only the source code, for "Write Docs…" (C21), and what was left out. In the background like <see cref="ReadAsync"/>.</summary>
    public Task<AiResult<SourceFiles>> ReadSourcesAsync(string root, IProgress<string>? progress = null, CancellationToken ct = default) =>
        Directory.Exists(root)
            ? Task.Run(() => ReadSources(root, progress, ct), ct)
            : Task.FromResult(AiResult<SourceFiles>.Fail($"The folder was not found: {root}"));

    private AiResult<SourceFiles> ReadSources(string root, IProgress<string>? progress, CancellationToken ct)
    {
        progress?.Report("Listing the files…");
        (IReadOnlyList<string> sources, IReadOnlyList<string> forKeys, int others) = files.ListSources(root);
        var parts = new List<LongTextPart>();
        List<string> keys = [.. forKeys];
        var notRead = new List<string>();
        foreach (string path in sources.Take(MaxFiles))
        {
            ct.ThrowIfCancellationRequested();
            if (ReadText(Path.Combine(root, path)) is not { } text)
            {
                notRead.Add(path);
            }
            else if (CredentialFileDetector.Detect(path, text) is not null)
            {
                keys.Add(path);
            }
            else
            {
                parts.Add(new LongTextPart(path, text, LongTextPlace.Line));
                if (parts.Count % 100 == 0)
                {
                    progress?.Report($"Read {parts.Count:N0} of {sources.Count:N0} source files…");
                }
            }
        }

        return parts.Count == 0
            ? AiResult<SourceFiles>.Fail("This folder has no source code to read.")
            : AiResult<SourceFiles>.Ok(new SourceFiles(parts, keys, notRead, others, Math.Max(0, sources.Count - MaxFiles)));
    }

    private AiResult<FolderFiles> Read(string root, IProgress<string>? progress, CancellationToken ct)
    {
        progress?.Report("Listing the files…");
        var parts = new List<LongTextPart>();
        bool partial = false;
        foreach (string path in files.List(root))
        {
            ct.ThrowIfCancellationRequested();
            if (parts.Count == MaxFiles)
            {
                partial = true;
                break;
            }

            if (ReadText(Path.Combine(root, path)) is { } text && CredentialFileDetector.Detect(path, text) is null)
            {
                parts.Add(new LongTextPart(path, text, LongTextPlace.Line));
                if (parts.Count % 100 == 0)
                {
                    progress?.Report($"Read {parts.Count} files…");
                }
            }
        }

        return parts.Count == 0
            ? AiResult<FolderFiles>.Fail("This folder has no text files to read.")
            : AiResult<FolderFiles>.Ok(new FolderFiles(parts, partial ? $"The folder is large: only its first {MaxFiles:N0} text files are searched." : null));
    }

    /// <summary>The file's text; null when it is empty, too large, not readable or not text (it has a zero byte, as Git tells).</summary>
    private static string? ReadText(string path)
    {
        try
        {
            if (new FileInfo(path).Length is 0 or > MaxFileBytes)
            {
                return null;
            }

            byte[] bytes = File.ReadAllBytes(path);
            if (bytes.Contains((byte)0))
            {
                return null;
            }

            string text = Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF');
            return string.IsNullOrWhiteSpace(text) ? null : text;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
