using System.Text.RegularExpressions;

namespace Maswadda.Application.Mcp.Import;

/// <summary>Where an import comes from.</summary>
public enum ImportSourceKind
{
    HuggingFaceModel,
    HuggingFaceDataset,
    GitHubRepository,
    GitHubFile,
    KaggleDataset,
    InternetArchiveItem
}

/// <summary>A parsed import address (L3.23).</summary>
public sealed partial record ImportSource(ImportSourceKind Kind, string Id, Uri PageUrl, string? FilePath = null, string? Ref = null)
{
    public static string Examples =>
        "https://huggingface.co/Qwen/Qwen3-0.6B · https://huggingface.co/datasets/org/name · https://github.com/owner/repo · " +
        "https://github.com/owner/repo/blob/main/src/file.cs · https://www.kaggle.com/datasets/owner/name · https://archive.org/details/item";

    /// <summary>Reads a URL (or hf:, hf-dataset:, github:, kaggle:, archive: shorthand).</summary>
    public static bool TryParse(string? input, out ImportSource? source, out string? error)
    {
        source = null;
        error = null;
        string text = (input ?? string.Empty).Trim();
        if (text.Length == 0)
        {
            error = "Paste a link to import.";
            return false;
        }

        text = Shorthand(text);
        if (!Uri.TryCreate(text, UriKind.Absolute, out Uri? uri) || uri.Scheme is not ("http" or "https"))
        {
            error = $"'{input}' is not a link. Examples: {Examples}";
            return false;
        }

        string host = uri.Host.ToLowerInvariant();
        string[] parts = uri.AbsolutePath.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.UnescapeDataString).ToArray();
        source = host switch
        {
            "huggingface.co" or "www.huggingface.co" or "hf.co" when parts.Length >= 3 && parts[0] == "datasets" =>
                new ImportSource(ImportSourceKind.HuggingFaceDataset, $"{parts[1]}/{parts[2]}", new Uri($"https://huggingface.co/datasets/{parts[1]}/{parts[2]}")),
            "huggingface.co" or "www.huggingface.co" or "hf.co" when parts.Length >= 2 && parts[0] is not ("datasets" or "spaces" or "api") =>
                new ImportSource(ImportSourceKind.HuggingFaceModel, $"{parts[0]}/{parts[1]}", new Uri($"https://huggingface.co/{parts[0]}/{parts[1]}")),
            "github.com" or "www.github.com" when parts.Length >= 5 && parts[2] is "blob" or "raw" =>
                new ImportSource(ImportSourceKind.GitHubFile, $"{parts[0]}/{parts[1]}", uri, string.Join('/', parts.Skip(4)), parts[3]),
            "github.com" or "www.github.com" when parts.Length >= 2 =>
                new ImportSource(ImportSourceKind.GitHubRepository, $"{parts[0]}/{parts[1].Replace(".git", string.Empty, StringComparison.OrdinalIgnoreCase)}",
                    new Uri($"https://github.com/{parts[0]}/{parts[1]}")),
            "raw.githubusercontent.com" when parts.Length >= 4 =>
                new ImportSource(ImportSourceKind.GitHubFile, $"{parts[0]}/{parts[1]}", new Uri($"https://github.com/{parts[0]}/{parts[1]}/blob/{parts[2]}/{string.Join('/', parts.Skip(3))}"),
                    string.Join('/', parts.Skip(3)), parts[2]),
            "kaggle.com" or "www.kaggle.com" when parts.Length >= 3 && parts[0] == "datasets" =>
                new ImportSource(ImportSourceKind.KaggleDataset, $"{parts[1]}/{parts[2]}", new Uri($"https://www.kaggle.com/datasets/{parts[1]}/{parts[2]}")),
            "archive.org" or "www.archive.org" when parts.Length >= 2 && parts[0] is "details" or "download" =>
                new ImportSource(ImportSourceKind.InternetArchiveItem, parts[1], new Uri($"https://archive.org/details/{parts[1]}")),
            _ => null
        };

        if (source is null)
        {
            error = $"Maswadda can import from Hugging Face, GitHub, Kaggle and the Internet Archive. Examples: {Examples}";
            return false;
        }

        if (!SafeIdRegex().IsMatch(source.Id))
        {
            error = $"'{source.Id}' is not a valid repository or item name.";
            source = null;
            return false;
        }

        return true;
    }

    private static string Shorthand(string text)
    {
        static string After(string t, string prefix) => t[prefix.Length..].Trim().Trim('/');
        if (text.StartsWith("hf-dataset:", StringComparison.OrdinalIgnoreCase))
        {
            return $"https://huggingface.co/datasets/{After(text, "hf-dataset:")}";
        }

        if (text.StartsWith("hf:", StringComparison.OrdinalIgnoreCase))
        {
            return $"https://huggingface.co/{After(text, "hf:")}";
        }

        if (text.StartsWith("github:", StringComparison.OrdinalIgnoreCase))
        {
            return $"https://github.com/{After(text, "github:")}";
        }

        if (text.StartsWith("kaggle:", StringComparison.OrdinalIgnoreCase))
        {
            return $"https://www.kaggle.com/datasets/{After(text, "kaggle:")}";
        }

        if (text.StartsWith("archive:", StringComparison.OrdinalIgnoreCase))
        {
            return $"https://archive.org/details/{After(text, "archive:")}";
        }

        return text.Contains("://", StringComparison.Ordinal) || !text.Contains('.', StringComparison.Ordinal) ? text : "https://" + text;
    }

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._\-]*(/[A-Za-z0-9][A-Za-z0-9._\-]*)?$")]
    private static partial Regex SafeIdRegex();
}

/// <summary>A file listed by the source.</summary>
public sealed record ImportedFile(string Path, long? SizeBytes);

/// <summary>A Hugging Face model the user may download (only on an explicit click, after the size gate).</summary>
public sealed record ModelDownloadCandidate(string RepoId, long? ParameterCount, long? DownloadBytes, string Format, string? ChosenFile);

/// <summary>What an import brings onto the canvas.</summary>
public sealed record ImportedDocument(
    ImportSource Source,
    string Title,
    IReadOnlyList<string> Facts,
    string? Body,
    string? CodeLanguage,
    IReadOnlyList<ImportedFile> Files,
    ModelDownloadCandidate? Model);
