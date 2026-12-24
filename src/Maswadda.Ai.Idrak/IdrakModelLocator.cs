using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Idrak.Abstraction;
using Idrak.Audio.Plugins.RnNoise;
using Idrak.Data;
using Idrak.Models;
using Maswadda.Application.Ai;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Microsoft.Extensions.Logging;

namespace Maswadda.Ai.Idrak;

/// <summary>What a discovered model is, by its registered Idrak architecture.</summary>
public enum IdrakModelRole
{
    Unknown = 0,
    Chat = 1,
    Coding = 2,
    Embedding = 3,
    SpeechWhisper = 4,
    SpeechCtc = 5,
    SpeechVits = 6,
    LineOcrCrnn = 7,
    VisionDetector = 8,
    VisionSegmenter = 9,
    ImageClassifier = 10,
    Seq2Seq = 11,
    VisionLanguage = 12,
    Denoiser = 13
}

/// <summary>A model folder or file found on disk, with what the policy knows about it.</summary>
public sealed record DiscoveredIdrakModel(
    string Name,
    string Path,
    IdrakModelRole Role,
    string? Architecture,
    bool IsGguf)
{
    /// <summary>Parameters (from the decoder spec, the GGUF tensors, or the weights' bytes), or null when unknown.</summary>
    public long? Parameters { get; init; }

    /// <summary>Bytes of the weight files.</summary>
    public long DiskBytes { get; init; }

    /// <summary>Whisper's d_model (tiny 384, base 512, small 768 …), or null.</summary>
    public int? AudioWidth { get; init; }

    /// <summary>Why the model can never be used (whatever the tier), or null when it can.</summary>
    public string? Rejection { get; init; }

    /// <summary>Whether the model came from a folder the user linked (never deleted by Maswadda).</summary>
    public bool IsLinked { get; init; }

    public bool IsUsable => Rejection is null && Role is not (IdrakModelRole.Unknown or IdrakModelRole.VisionLanguage or IdrakModelRole.Seq2Seq);
}

/// <summary>Which model serves a slot at a tier, and why the others were passed over.</summary>
public sealed record SlotResolution(
    AiModelSlot Slot,
    DiscoveredIdrakModel? Chosen,
    IReadOnlyList<DiscoveredIdrakModel> Candidates,
    IReadOnlyList<DiscoveredIdrakModel> TooBigForTier,
    IReadOnlyList<DiscoveredIdrakModel> DoesNotFitMachine);

/// <summary>Options of the AI layer's model discovery.</summary>
public sealed class IdrakAiOptions
{
    /// <summary>Search Idrak's own caches (the CLI cache, IDRAK_CACHE or ~/.cache/idrak, and the Idrak desktop app's). On by default.</summary>
    public bool SearchIdrakCaches { get; set; } = true;

    /// <summary>More folders to search (tests, tools).</summary>
    public IList<string> ExtraRoots { get; } = [];

    /// <summary>Where downloads go: null for Idrak's shared CLI cache (so the Idrak CLI and Maswadda share models).</summary>
    public string? DownloadCacheFolder { get; set; }
}

/// <summary>
/// Finds the models on this machine and picks one per slot under the tier policy (<see cref="ModelTierPolicy"/>). Searched
/// by default: Idrak's caches (the CLI cache and the Idrak desktop app's data cache); optionally the folder in
/// <see cref="AppSettings.IdrakModelsDirectory"/> and the folders in <see cref="AppSettings.LinkedModelFolders"/>. A model is
/// classified only through Idrak's registries (<see cref="ModelClassifier"/>); folders without safetensors weights, partial
/// downloads and unregistered architectures are listed with the reason and never used. The scan is cached.
/// </summary>
public sealed class IdrakModelLocator : IDisposable
{
    private static readonly TimeSpan CacheLifetime = TimeSpan.FromSeconds(30);
    private static readonly HashSet<string> SkippedFolders = new(StringComparer.OrdinalIgnoreCase) { "datasets", "packed", ".git", "node_modules", "tuning", "bench" };

    private readonly ISettingsService _settingsService;
    private readonly IdrakAiOptions _options;
    private readonly IModelArchitectureCatalog _catalog;
    private readonly ILogger<IdrakModelLocator> _logger;
    private readonly Lock _gate = new();

    // Idrak reads a GGUF's whole metadata (its vocabulary too) to open it, over a second a file: read again only when the file changed.
    private readonly ConcurrentDictionary<(string Path, long Bytes, DateTime Written), Lazy<DiscoveredIdrakModel>> _ggufModels = new();
    private IReadOnlyList<DiscoveredIdrakModel>? _cache;
    private DateTimeOffset _cachedAt;
    private string _cacheKey = string.Empty;
    private string? _lastFolderSettings;

    public IdrakModelLocator(
        ISettingsService settingsService,
        ILogger<IdrakModelLocator> logger,
        IdrakAiOptions? options = null,
        IModelArchitectureCatalog? catalog = null)
    {
        _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _options = options ?? new IdrakAiOptions();
        _catalog = catalog ?? IdrakArchitectureCatalog.Instance;
        _settingsService.SettingsChanged += OnSettingsChanged;
    }

    /// <summary>Raised when the installed models may have changed (rescan, download, removal, link, settings).</summary>
    public event Action? ModelsChanged;

    /// <summary>Maswadda's own (legacy) models folder; searched when it exists.</summary>
    public static string DefaultModelsDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Maswadda", "Models", "Idrak");

    /// <summary>The tier from settings.</summary>
    public AiModelTier CurrentTier => _settingsService.Current.ModelTier;

    /// <summary>The folder in settings, or Maswadda's default folder (used for mcp-servers.json and as a search root).</summary>
    public string GetModelsRootDirectory()
    {
        string? configured = _settingsService.Current.IdrakModelsDirectory;
        return string.IsNullOrWhiteSpace(configured) ? DefaultModelsDirectory : Path.GetFullPath(configured.Trim());
    }

    /// <summary>Where downloads go: Idrak's shared CLI cache (downloads/huggingface/models/&lt;owner&gt;/&lt;name&gt;/&lt;revision&gt;).</summary>
    public string GetDownloadsCacheDirectory() =>
        _options.DownloadCacheFolder ?? Path.Combine(ComputeResources.CacheFolder, "downloads");

    /// <summary>Idrak's standard caches on this machine: the CLI cache and each Idrak desktop app data cache.</summary>
    public static IReadOnlyList<string> IdrakCacheRoots()
    {
        var roots = new List<string> { Path.Combine(ComputeResources.CacheFolder, "downloads") };
        string appRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Idrak");
        try
        {
            if (Directory.Exists(appRoot))
            {
                foreach (string app in Directory.EnumerateDirectories(appRoot))
                {
                    string downloads = Path.Combine(app, "Data", "idrak", "downloads");
                    if (Directory.Exists(downloads))
                    {
                        roots.Add(downloads);
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // An unreadable app folder is simply not searched.
        }

        return roots;
    }

    /// <summary>Every folder searched, in order, that exists.</summary>
    public IReadOnlyList<string> GetSearchRoots()
    {
        var roots = new List<string>();
        if (_options.SearchIdrakCaches)
        {
            roots.AddRange(IdrakCacheRoots());
            roots.Add(DefaultModelsDirectory);
        }

        if (!string.IsNullOrWhiteSpace(_settingsService.Current.IdrakModelsDirectory))
        {
            roots.Add(GetModelsRootDirectory());
        }

        roots.AddRange(_options.ExtraRoots);
        return [.. roots.Select(SafeFullPath).Where(r => r is not null && Directory.Exists(r)).Select(r => r!).Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>The folders the user linked.</summary>
    public IReadOnlyList<string> GetLinkedFolders() =>
        [.. AiSettingLists.Paths(_settingsService.Current.LinkedModelFolders).Select(SafeFullPath).Where(p => p is not null).Select(p => p!).Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>Forgets the cached scan.</summary>
    public void Invalidate()
    {
        lock (_gate)
        {
            _cache = null;
        }

        ModelsChanged?.Invoke();
    }

    /// <summary>Every model found (usable or not, any size), cached for a short time.</summary>
    public IReadOnlyList<DiscoveredIdrakModel> DiscoverInstalledModels()
    {
        IReadOnlyList<string> roots = GetSearchRoots();
        IReadOnlyList<string> linked = GetLinkedFolders();
        string key = string.Join('|', roots) + "||" + string.Join('|', linked);
        lock (_gate)
        {
            if (_cache is not null && key == _cacheKey && DateTimeOffset.UtcNow - _cachedAt < CacheLifetime)
            {
                return _cache;
            }
        }

        var found = new List<DiscoveredIdrakModel>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string folder in linked)
        {
            if (File.Exists(folder))
            {
                AddFile(folder, found, seen, linkedSource: true);
            }
            else if (Directory.Exists(folder))
            {
                Scan(folder, 0, 3, found, seen, linkedSource: true);
            }
        }

        foreach (string root in roots)
        {
            Scan(root, 0, 6, found, seen, linkedSource: false);
        }

        AddRnNoiseModels(found, seen);

        IReadOnlyList<DiscoveredIdrakModel> result =
        [
            .. found.OrderBy(m => m.Role).ThenBy(m => m.Parameters ?? long.MaxValue).ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
        ];
        lock (_gate)
        {
            _cache = result;
            _cachedAt = DateTimeOffset.UtcNow;
            _cacheKey = key;
        }

        return result;
    }

    /// <summary>
    /// The model for <paramref name="slot"/> at <paramref name="tier"/> (the settings' tier when null); models Idrak would
    /// refuse to load here (<paramref name="fit"/>, Idrak's plan) are passed over.
    /// </summary>
    public SlotResolution Resolve(
        AiModelSlot slot,
        AiModelTier? tier = null,
        Func<DiscoveredIdrakModel, MachineFitVerdict>? fit = null)
    {
        AiModelTier effectiveTier = tier ?? CurrentTier;
        IdrakModelRole? role = ModelTierPolicy.RoleFor(slot);
        if (role is null)
        {
            return new SlotResolution(slot, null, [], [], []);
        }

        List<DiscoveredIdrakModel> candidates = [.. DiscoverInstalledModels().Where(m => m.Role == role && m.IsUsable && !ModelTierPolicy.IsToyChatModel(m))];
        List<DiscoveredIdrakModel> tooBig = [.. candidates.Where(m => !ModelTierPolicy.IsWithinTier(m, effectiveTier))];
        List<DiscoveredIdrakModel> withinTier = [.. candidates.Where(m => ModelTierPolicy.IsWithinTier(m, effectiveTier))];
        List<DiscoveredIdrakModel> noFit = fit is null ? [] : [.. withinTier.Where(m => fit(m) == MachineFitVerdict.DoesNotFit)];
        List<DiscoveredIdrakModel> fitting = [.. withinTier.Except(noFit)];

        // The model the user bound to this slot (the model arena's "Use this model") wins while it is installed, within
        // the tier and fits this machine; otherwise the tier policy picks as usual.
        DiscoveredIdrakModel? chosen = BoundModel(slot, fitting) ?? ModelTierPolicy.Pick(fitting, effectiveTier, fit);
        return new SlotResolution(slot, chosen, candidates, tooBig, noFit);
    }

    /// <summary>The model bound to <paramref name="slot"/> in <see cref="AppSettings.AiSlotModels"/> among <paramref name="eligible"/>, or null.</summary>
    private DiscoveredIdrakModel? BoundModel(AiModelSlot slot, IReadOnlyList<DiscoveredIdrakModel> eligible)
    {
        string? bound = ModelSlotBindings.TryGetPath(_settingsService.Current, slot.ToString());
        return bound is null ? null : eligible.FirstOrDefault(m => ModelSlotBindings.SamePath(m.Path, bound));
    }

    /// <summary>The chat model at the current tier (never a VLM, never a coder base model).</summary>
    public DiscoveredIdrakModel? FindChatModel() => Resolve(AiModelSlot.Chat).Chosen;

    /// <summary>The fill-in-the-middle coder at the current tier, or null (FIM is then disabled).</summary>
    public DiscoveredIdrakModel? FindFimModel() => Resolve(AiModelSlot.Coder).Chosen;

    /// <summary>Alias of <see cref="FindFimModel"/>.</summary>
    public DiscoveredIdrakModel? FindCodingModel() => FindFimModel();

    /// <summary>The sentence embedder at the current tier.</summary>
    public DiscoveredIdrakModel? FindEmbeddingModel() => Resolve(AiModelSlot.Embedding).Chosen;

    /// <summary>The Whisper model at the current tier (tiny/base at Tiny).</summary>
    public DiscoveredIdrakModel? FindWhisperModel() => Resolve(AiModelSlot.Speech).Chosen;

    /// <summary>Alias of <see cref="FindWhisperModel"/> (the tier policy already caps Whisper's size).</summary>
    public DiscoveredIdrakModel? FindTinyWhisperModel() => FindWhisperModel();

    /// <summary>Alias of <see cref="FindChatModel"/>.</summary>
    public DiscoveredIdrakModel? FindTinyChatModel() => FindChatModel();

    /// <summary>The CRNN line reader.</summary>
    public DiscoveredIdrakModel? FindCrnnModel() => Resolve(AiModelSlot.LineOcr).Chosen;

    /// <summary>The VITS text-to-speech model (e.g. MMS-TTS).</summary>
    public DiscoveredIdrakModel? FindVitsModel() => Resolve(AiModelSlot.SpeechSynthesis).Chosen;

    /// <summary>The RNNoise model file (.rnnn), or null.</summary>
    public DiscoveredIdrakModel? FindDenoiserModel() => Resolve(AiModelSlot.Denoise).Chosen;

    /// <summary>The smallest usable model of <paramref name="role"/> within the current tier (roles no slot serves: CTC, detectors …).</summary>
    public DiscoveredIdrakModel? FindByRole(IdrakModelRole role) =>
        ModelTierPolicy.Pick(DiscoverInstalledModels().Where(m => m.Role == role), AiModelTier.Tiny)
        ?? ModelTierPolicy.Pick(DiscoverInstalledModels().Where(m => m.Role == role), CurrentTier);

    public DiscoveredIdrakModel? FindCtcSpeechModel() => FindByRole(IdrakModelRole.SpeechCtc);

    public DiscoveredIdrakModel? FindDetectorModel() => FindByRole(IdrakModelRole.VisionDetector);

    public DiscoveredIdrakModel? FindSegmenterModel() => FindByRole(IdrakModelRole.VisionSegmenter);

    public DiscoveredIdrakModel? FindClassifierModel() => FindByRole(IdrakModelRole.ImageClassifier);

    /// <summary>The weight bytes of <paramref name="model"/> (read from its files when the scan did not record them).</summary>
    public static long EstimateWeightBytes(DiscoveredIdrakModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        if (model.DiskBytes > 0)
        {
            return model.DiskBytes;
        }

        try
        {
            if (File.Exists(model.Path))
            {
                return SafeLength(model.Path);
            }

            return Directory.Exists(model.Path)
                ? Directory.EnumerateFiles(model.Path, "*.safetensors", SearchOption.TopDirectoryOnly)
                    .Concat(Directory.EnumerateFiles(model.Path, "*.gguf", SearchOption.TopDirectoryOnly))
                    .Sum(SafeLength)
                : 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private void Scan(string current, int depth, int maxDepth, List<DiscoveredIdrakModel> found, HashSet<string> seen, bool linkedSource)
    {
        if (depth > maxDepth)
        {
            return;
        }

        string dirName = Path.GetFileName(current.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (depth > 0 && (dirName.StartsWith('.') || dirName.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) || SkippedFolders.Contains(dirName)))
        {
            return;
        }

        try
        {
            string config = Path.Combine(current, "config.json");
            if (File.Exists(config))
            {
                DiscoveredIdrakModel? model = InspectFolder(current, config, linkedSource);
                if (model is not null && seen.Add(model.Path))
                {
                    found.Add(model);
                }

                return;                                                   // a model folder is a leaf
            }

            foreach (string file in Directory.EnumerateFiles(current, "*.gguf", SearchOption.TopDirectoryOnly))
            {
                AddFile(file, found, seen, linkedSource);
            }

            foreach (string sub in Directory.EnumerateDirectories(current))
            {
                Scan(sub, depth + 1, maxDepth, found, seen, linkedSource);
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            _logger.LogDebug(ex, "Skipping unreadable model folder {Folder}.", current);
        }
    }

    private void AddFile(string file, List<DiscoveredIdrakModel> found, HashSet<string> seen, bool linkedSource)
    {
        string full = Path.GetFullPath(file);
        if (!seen.Add(full))
        {
            return;
        }

        if (full.EndsWith(".rnnn", StringComparison.OrdinalIgnoreCase))
        {
            found.Add(new DiscoveredIdrakModel(Path.GetFileNameWithoutExtension(full), full, IdrakModelRole.Denoiser, "rnnoise", false)
            {
                DiskBytes = SafeLength(full),
                IsLinked = linkedSource
            });
            return;
        }

        if (full.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase))
        {
            DiscoveredIdrakModel model = InspectGguf(full) with { IsLinked = linkedSource };
            found.Add(model);
        }
    }

    private DiscoveredIdrakModel? InspectFolder(string folder, string configPath, bool linkedSource)
    {
        string full = Path.GetFullPath(folder);
        string name = DeriveName(full);
        try
        {
            if (!HuggingFaceModels.IsFinished(full))
            {
                return new DiscoveredIdrakModel(name, full, IdrakModelRole.Unknown, null, false)
                {
                    Rejection = "the download is not finished (partial files)",
                    IsLinked = linkedSource
                };
            }

            long weightBytes = Directory.EnumerateFiles(full, "*.safetensors", SearchOption.TopDirectoryOnly).Sum(SafeLength);
            if (JsonNode.Parse(File.ReadAllText(configPath)) is not JsonObject config)
            {
                return null;
            }

            if (weightBytes == 0)
            {
                bool torchOnly = Directory.EnumerateFiles(full, "*.bin", SearchOption.TopDirectoryOnly).Any()
                    || Directory.EnumerateFiles(full, "*.pt", SearchOption.TopDirectoryOnly).Any()
                    || Directory.EnumerateFiles(full, "*.pth", SearchOption.TopDirectoryOnly).Any();
                return new DiscoveredIdrakModel(name, full, IdrakModelRole.Unknown, (string?)config["architectures"]?[0], false)
                {
                    Rejection = torchOnly ? "it has only .bin/.pt weights; Maswadda loads safetensors" : "it has no weights",
                    IsLinked = linkedSource
                };
            }

            return ModelClassifier.Classify(_catalog, name, full, config, weightBytes) with { IsLinked = linkedSource };
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogDebug(ex, "Could not inspect model folder {Folder}.", full);
            return new DiscoveredIdrakModel(name, full, IdrakModelRole.Unknown, null, false)
            {
                Rejection = $"its config.json could not be read ({ex.Message})",
                IsLinked = linkedSource
            };
        }
    }

    private DiscoveredIdrakModel InspectGguf(string file)
    {
        (string, long, DateTime) key = (file, SafeLength(file), File.GetLastWriteTimeUtc(file));
        DiscoveredIdrakModel model = _ggufModels.GetOrAdd(key, _ => new Lazy<DiscoveredIdrakModel>(() => ReadGguf(file))).Value;
        if (model.Rejection?.StartsWith(UnreadableGguf, StringComparison.Ordinal) == true)
        {
            _ggufModels.TryRemove(key, out _); // it may only have been locked: look again next time
        }

        return model;
    }

    private const string UnreadableGguf = "the GGUF file could not be read";

    private DiscoveredIdrakModel ReadGguf(string file)
    {
        string name = Path.GetFileNameWithoutExtension(file);
        long bytes = SafeLength(file);
        var model = new DiscoveredIdrakModel(name, file, IdrakModelRole.Unknown, "gguf", true) { DiskBytes = bytes };
        if (file.EndsWith(".part", StringComparison.OrdinalIgnoreCase) || name.Contains("mmproj", StringComparison.OrdinalIgnoreCase))
        {
            return model with { Rejection = name.Contains("mmproj", StringComparison.OrdinalIgnoreCase) ? "a vision projector, not a text model" : "a partial download" };
        }

        try
        {
            using GgufFile gguf = GgufFile.Open(file);
            string arch = gguf.Get("general.architecture", string.Empty);
            string? hf = _catalog.GgufArchitecture(arch);
            if (hf is null)
            {
                return model with { Architecture = arch, Rejection = $"GGUF architecture '{arch}' is not registered in Idrak" };
            }

            long parameters = gguf.Tensors.Values.Sum(t => t.Count);
            string display = gguf.Get("general.name", name);
            IdrakModelRole role = ModelClassifier.IsCoderName(display) || ModelClassifier.IsCoderName(name) ? IdrakModelRole.Coding : IdrakModelRole.Chat;
            return model with { Role = role, Architecture = hf, Parameters = parameters };
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return model with { Rejection = $"{UnreadableGguf} ({ex.Message})" };
        }
    }

    private void AddRnNoiseModels(List<DiscoveredIdrakModel> found, HashSet<string> seen)
    {
        var files = new List<string>();
        try
        {
            if (Environment.GetEnvironmentVariable(RnNoisePlugin.ModelVariable) is { Length: > 0 } variable && File.Exists(variable))
            {
                files.Add(variable);
            }

            string defaultFolder = Path.GetDirectoryName(RnNoisePlugin.DefaultModelPath)!;
            IEnumerable<string> folders = new[] { defaultFolder }
                .Concat(GetSearchRoots())
                .Concat(GetSearchRoots().Select(r => Path.Combine(r, "rnnoise")))
                .Concat(GetLinkedFolders().Where(Directory.Exists));
            foreach (string folder in folders.Where(Directory.Exists))
            {
                files.AddRange(Directory.EnumerateFiles(folder, "*.rnnn", SearchOption.TopDirectoryOnly));
            }

            files.AddRange(GetLinkedFolders().Where(f => f.EndsWith(".rnnn", StringComparison.OrdinalIgnoreCase) && File.Exists(f)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogDebug(ex, "RNNoise model search skipped a folder.");
        }

        foreach (string file in files)
        {
            AddFile(file, found, seen, linkedSource: GetLinkedFolders().Any(l => file.StartsWith(l, StringComparison.OrdinalIgnoreCase)));
        }
    }

    // Hugging Face cache layout <owner>/<name>/<revision>: shown as owner/name; otherwise the folder name.
    private static string DeriveName(string folder)
    {
        string leaf = Path.GetFileName(folder);
        bool revision = leaf.Length is >= 7 and <= 40 && leaf.All(Uri.IsHexDigit);
        DirectoryInfo? parent = Directory.GetParent(folder);
        if (revision && parent?.Parent is { } owner)
        {
            return $"{owner.Name}/{parent.Name}";
        }

        return leaf;
    }

    private static long SafeLength(string file)
    {
        try
        {
            return new FileInfo(file).Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private static string? SafeFullPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        try
        {
            return Path.GetFullPath(path.Trim());
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private void OnSettingsChanged(AppSettings settings)
    {
        string folders = (settings.IdrakModelsDirectory ?? string.Empty) + "||" + (settings.LinkedModelFolders ?? string.Empty);
        lock (_gate)
        {
            if (!string.Equals(folders, _lastFolderSettings, StringComparison.OrdinalIgnoreCase))
            {
                _cache = null;
                _lastFolderSettings = folders;
            }
        }

        ModelsChanged?.Invoke();
    }

    public void Dispose() => _settingsService.SettingsChanged -= OnSettingsChanged;
}
