using Idrak.Abstraction.Formats;
using Idrak.Data;
using Idrak.Models;
using Maswadda.Application.Ai;
using Maswadda.Application.Ports;
using Microsoft.Extensions.Logging;

namespace Maswadda.Ai.Idrak;

/// <summary>
/// Downloads models into Idrak's shared cache (so the Idrak CLI and Maswadda share them), only when the user asks. Idrak
/// chooses the files of a repository; a GGUF file is named by the user (owner/name/file.gguf).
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

    /// <summary>Downloads <paramref name="repo"/>; returns the local path.</summary>
    public async Task<AiResult<string>> DownloadAsync(
        string repo,
        string key,
        IProgress<ModelDownloadProgress>? progress,
        IOperationHandle? operation,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repo);
        string cache = _locator.GetDownloadsCacheDirectory();
        Directory.CreateDirectory(cache);
        string[] parts = repo.Split('/', 3);
        var downloader = new Downloader(cacheFolder: cache)
        {
            // A whole repository reports all its files together below, not each file as well.
            Progress = parts.Length != 3 ? null : new Progress<DownloadProgress>(p =>
            {
                progress?.Report(new ModelDownloadProgress(key, p.Received, p.Total ?? 0, p.File));
                operation?.Report(p.Total is > 0 ? 100.0 * p.Received / p.Total.Value : null, $"{p.File}: {Downloader.Size(p.Received)}");
            }),
            Log = line => _logger.LogInformation("Model download: {Line}", line)
        };

        operation?.Report(null, $"Checking {repo}");
        string path;
        if (parts.Length == 3)
        {
            path = await HuggingFace.DownloadFileAsync($"{parts[0]}/{parts[1]}", parts[2], "models", "main", null, downloader, ct).ConfigureAwait(false);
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
        return new AiResult<string>(AiCapabilityStatus.Ready, path, $"Downloaded {repo}.");
    }
}
