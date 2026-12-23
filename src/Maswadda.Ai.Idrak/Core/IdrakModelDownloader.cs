using Idrak.Abstraction.Formats;
using Idrak.Data;
using Idrak.Models;
using Maswadda.Application.Ai;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Microsoft.Extensions.Logging;

namespace Maswadda.Ai.Idrak;

/// <summary>
/// Downloads models into Idrak's shared cache (so the Idrak CLI and Maswadda share them), only when the user asks, after a
/// size check: the repository's files are listed first and the download is refused when the model is over the tier's
/// download limit or the disk lacks room. A transformers repository downloads its config, tokenizer and safetensors; a
/// GGUF-only repository downloads its best small quantization.
/// </summary>
public sealed class IdrakModelDownloader
{
    private readonly IdrakModelLocator _locator;
    private readonly ILogger<IdrakModelDownloader> _logger;

    public IdrakModelDownloader(IdrakModelLocator locator, ILogger<IdrakModelDownloader> logger)
    {
        _locator = locator ?? throw new ArgumentNullException(nameof(locator));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>The largest download a tier allows for one model.</summary>
    public static long MaxDownloadBytes(AiModelTier tier) => tier switch
    {
        AiModelTier.Standard => 10L << 30,
        AiModelTier.Large => 64L << 30,
        _ => 2_600L << 20
    };

    /// <summary>
    /// The files that would be downloaded for <paramref name="repo"/> and their total size, or a refusal message
    /// (not a model repository, over <paramref name="maxBytes"/>).
    /// </summary>
    public static (IReadOnlyList<RepoFile> Files, long Bytes, bool IsGguf, string? Refusal) Plan(string repo, IReadOnlyList<RepoFile> files, long maxBytes, AiModelTier tier)
    {
        ArgumentNullException.ThrowIfNull(files);
        IReadOnlyList<RepoFile> chosen;
        bool gguf = false;
        if (files.Any(f => f.Path == "config.json"))
        {
            try
            {
                chosen = HuggingFaceModels.ChooseFiles(repo, files);
            }
            catch (FileNotFoundException ex)
            {
                return ([], 0, false, ex.Message);
            }
        }
        else if (SelectGguf(files) is { } file)
        {
            chosen = [file];
            gguf = true;
        }
        else
        {
            return ([], 0, false, $"{repo} has no model Maswadda can load (no config.json with safetensors, and no .gguf file).");
        }

        long bytes = chosen.Sum(f => Math.Max(0, f.Size));
        if (bytes > maxBytes)
        {
            return (chosen, bytes, gguf,
                $"{repo} is {AiGuidance.FormatBytes(bytes)}, over the {AiGuidance.TierLabel(tier)} tier's download limit of {AiGuidance.FormatBytes(maxBytes)}. "
                + $"Pick a smaller model, or switch tier in {AiGuidance.SettingsPath}.");
        }

        return (chosen, bytes, gguf, null);
    }

    /// <summary>Downloads <paramref name="repo"/> after the size check; returns the local path.</summary>
    public async Task<AiResult<string>> DownloadAsync(
        string repo,
        string key,
        AiModelTier tier,
        IProgress<ModelDownloadProgress>? progress,
        IOperationHandle? operation,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repo);
        IdrakPluginBootstrapper.EnsureRegistered(_logger);
        string cache = _locator.GetDownloadsCacheDirectory();
        Directory.CreateDirectory(cache);
        var downloader = new Downloader(cacheFolder: cache)
        {
            Progress = new Progress<DownloadProgress>(p =>
            {
                progress?.Report(new ModelDownloadProgress(key, p.Received, p.Total ?? 0, p.File));
                operation?.Report(p.Total is > 0 ? 100.0 * p.Received / p.Total.Value : null, $"{p.File}: {Downloader.Size(p.Received)}");
            }),
            Log = line => _logger.LogInformation("Model download: {Line}", line)
        };

        operation?.Report(null, $"Checking {repo}");
        IReadOnlyList<RepoFile> files = await HuggingFace.ListFilesAsync(repo, "models", "main", null, downloader, ct).ConfigureAwait(false);
        (IReadOnlyList<RepoFile> chosen, long bytes, bool gguf, string? refusal) = Plan(repo, files, MaxDownloadBytes(tier), tier);
        if (refusal is not null)
        {
            return AiResult<string>.Fail(refusal);
        }

        long free = FreeSpace(cache);
        if (free > 0 && bytes > free - (500L << 20))
        {
            return AiResult<string>.Fail($"{repo} needs {AiGuidance.FormatBytes(bytes)} and the disk holding {cache} has {AiGuidance.FormatBytes(free)} free.");
        }

        string path;
        if (gguf)
        {
            path = await HuggingFace.DownloadFileAsync(repo, chosen[0].Path, "models", "main", null, downloader, ct).ConfigureAwait(false);
        }
        else
        {
            var pull = new Progress<ModelPullProgress>(p =>
            {
                progress?.Report(new ModelDownloadProgress(key, p.Received, p.Total, p.File));
                operation?.Report(p.Fraction * 100, $"{p.FilesDone}/{p.Files} files • {Downloader.Size(p.Received)} / {Downloader.Size(p.Total)}");
            });
            path = await HuggingFaceModels.DownloadFolderAsync(repo, string.Empty, "main", null, downloader, pull, ct).ConfigureAwait(false);
        }

        _locator.Invalidate();
        return new AiResult<string>(AiCapabilityStatus.Ready, path, $"Downloaded {repo} ({AiGuidance.FormatBytes(bytes)}).");
    }

    private static RepoFile? SelectGguf(IReadOnlyList<RepoFile> files)
    {
        List<RepoFile> ggufs = [.. files.Where(f => f.Path.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase) && !f.Path.Contains("mmproj", StringComparison.OrdinalIgnoreCase))];
        foreach (string marker in new[] { "q4_k_m", "q4_k_s", "q4_0", "q5_k_m", "q8_0" })
        {
            if (ggufs.FirstOrDefault(f => f.Path.Contains(marker, StringComparison.OrdinalIgnoreCase)) is { } match)
            {
                return match;
            }
        }

        return ggufs.OrderBy(f => f.Size > 0 ? f.Size : long.MaxValue).FirstOrDefault();
    }

    private static long FreeSpace(string folder)
    {
        try
        {
            return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(folder))!).AvailableFreeSpace;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            return 0;
        }
    }
}
