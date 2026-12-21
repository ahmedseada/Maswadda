using Idrak.Abstraction.Formats;
using Idrak.Data;
using Idrak.Models;
using Maswadda.Application.Ports;
using Microsoft.Extensions.Logging;

namespace Maswadda.Ai.Idrak;

/// <summary>
/// Real Idrak.Data implementation of <see cref="IIdrakModelCatalogPort"/>: lists locally installed models
/// under <see cref="IdrakModelLocator"/> and downloads Hugging Face models (transformers or GGUF) or URLs
/// with live progress reported to <see cref="IOperationTracker"/>.
/// </summary>
public sealed class IdrakModelCatalogService : IIdrakModelCatalogPort
{
    private readonly ISettingsService _settingsService;
    private readonly IdrakModelLocator _modelLocator;
    private readonly IOperationTracker _operations;
    private readonly ILogger<IdrakModelCatalogService> _logger;

    public IdrakModelCatalogService(
        ISettingsService settingsService,
        IdrakModelLocator modelLocator,
        IOperationTracker operations,
        ILogger<IdrakModelCatalogService> logger)
    {
        _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
        _modelLocator = modelLocator ?? throw new ArgumentNullException(nameof(modelLocator));
        _operations = operations ?? throw new ArgumentNullException(nameof(operations));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public Task<AiResult<IReadOnlyList<string>>> ListLocalModelsAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            IReadOnlyList<DiscoveredIdrakModel> models = _modelLocator.DiscoverInstalledModels();
            IReadOnlyList<string> formatted =
            [
                .. models.Select(m => $"[{m.Role}] {m.Name} ({m.Architecture ?? "unknown"}) — {m.Path}")
            ];
            return Task.FromResult(AiResult<IReadOnlyList<string>>.Ok(formatted));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to enumerate local Idrak models.");
            return Task.FromResult(AiResult<IReadOnlyList<string>>.Fail($"Model scan failed: {ex.Message}"));
        }
    }

    /// <inheritdoc />
    public async Task<AiResult<string>> FetchModelAsync(string modelIdOrRepo, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(modelIdOrRepo))
        {
            return AiResult<string>.Fail("Model ID, GGUF path, or repository cannot be empty.");
        }

        if (!_settingsService.Current.EnableAiFeatures)
        {
            return AiResult<string>.NotConfigured("Idrak");
        }

        string target = modelIdOrRepo.Trim();
        using IOperationHandle op = _operations.Begin("Idrak Model Download", target, 0);
        try
        {
            IdrakPluginBootstrapper.EnsureRegistered(_logger);

            string cacheDir = _modelLocator.GetDownloadsCacheDirectory();
            Directory.CreateDirectory(cacheDir);

            var downloadProgress = new Progress<DownloadProgress>(p =>
            {
                double? pct = p.Total is > 0
                    ? Math.Clamp(100.0 * p.Received / p.Total.Value, 0.0, 100.0)
                    : null;
                string detail = p.Total is > 0
                    ? $"{p.File}: {Downloader.Size(p.Received)} / {Downloader.Size(p.Total.Value)}"
                    : $"{p.File}: {Downloader.Size(p.Received)}";
                op.Report(pct, detail);
            });

            var pullProgress = new Progress<ModelPullProgress>(p =>
            {
                double pct = Math.Clamp(p.Fraction * 100.0, 0.0, 100.0);
                string filePart = string.IsNullOrWhiteSpace(p.File) ? string.Empty : $" ({p.File})";
                op.Report(pct, $"{p.FilesDone}/{p.Files} files{filePart} • {Downloader.Size(p.Received)} / {Downloader.Size(p.Total)}");
            });

            var downloader = new Downloader(cacheFolder: cacheDir)
            {
                Progress = downloadProgress,
                Log = line => _logger.LogInformation("Idrak.Data Downloader: {Line}", line)
            };

            string resolvedPath;
            if (Uri.TryCreate(target, UriKind.Absolute, out Uri? url) && url.Scheme is "http" or "https")
            {
                resolvedPath = await downloader.DownloadAsync(target, cancellationToken: ct).ConfigureAwait(false);
            }
            else if (ModelSource.IsModelId(target))
            {
                resolvedPath = await DownloadHuggingFaceModelOrGgufAsync(target, downloader, pullProgress, ct).ConfigureAwait(false);
            }
            else
            {
                var sourceOptions = new ModelSourceOptions
                {
                    Download = true,
                    Downloader = downloader,
                    Progress = pullProgress
                };
                resolvedPath = await Task.Run(() => ModelSource.Resolve(target, sourceOptions), ct).ConfigureAwait(false);
            }

            op.Report(100, "Model ready");
            op.Complete(resolvedPath);
            return AiResult<string>.Ok(resolvedPath);
        }
        catch (OperationCanceledException)
        {
            op.Fail("Download cancelled");
            return AiResult<string>.Fail($"Model download for '{target}' was cancelled.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Idrak FetchModelAsync failed for '{Target}'.", target);
            op.Fail(ex.Message, ex);
            return AiResult<string>.Fail($"Model fetch failed: {ex.Message}");
        }
    }

    private async Task<string> DownloadHuggingFaceModelOrGgufAsync(
        string repo,
        Downloader downloader,
        IProgress<ModelPullProgress> pullProgress,
        CancellationToken ct)
    {
        try
        {
            return await HuggingFaceModels.DownloadFolderAsync(
                repo,
                subfolder: string.Empty,
                revision: "main",
                token: null,
                downloader: downloader,
                progress: pullProgress,
                cancellationToken: ct).ConfigureAwait(false);
        }
        catch (FileNotFoundException ex) when (ex.Message.Contains("GGUF", StringComparison.OrdinalIgnoreCase))
        {
            _logger.LogInformation("Repository {Repo} contains GGUF files; selecting best GGUF artifact.", repo);
            IReadOnlyList<RepoFile> files = await HuggingFace.ListFilesAsync(repo, "models", "main", null, downloader, ct).ConfigureAwait(false);
            RepoFile? chosen = SelectBestGgufFile(files);
            if (chosen is null)
            {
                throw new FileNotFoundException($"No downloadable .gguf file was found in Hugging Face repository '{repo}'.", ex);
            }

            string localGguf = await HuggingFace.DownloadFileAsync(repo, chosen.Path, "models", "main", null, downloader, ct).ConfigureAwait(false);
            // Prepare metadata once so GGUF models are ready for immediate loading.
            await Task.Run(() => GgufModel.Prepare(localGguf, _modelLocator.GetModelsRootDirectory()), ct).ConfigureAwait(false);
            return localGguf;
        }
    }

    private static RepoFile? SelectBestGgufFile(IReadOnlyList<RepoFile> files)
    {
        List<RepoFile> ggufs =
        [
            .. files.Where(f => f.Path.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase))
        ];

        if (ggufs.Count == 0)
        {
            return null;
        }

        string[] preferredQuantMarkers = ["q4_k_m", "q4_k_s", "q4_0", "q5_k_m", "q8_0"];
        foreach (string marker in preferredQuantMarkers)
        {
            RepoFile? match = ggufs.FirstOrDefault(f => f.Path.Contains(marker, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
            {
                return match;
            }
        }

        return ggufs.OrderBy(f => f.Size > 0 ? f.Size : long.MaxValue).First();
    }
}
