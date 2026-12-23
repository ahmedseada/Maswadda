using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Idrak.Abstraction;
using Idrak.Abstraction.Devices;
using Idrak.Audio.Plugins.RnNoise;
using Idrak.Diagnostics;
using Idrak.Models;
using Maswadda.Application.Ai;
using Maswadda.Application.Ports;
using Maswadda.Application.Services.Extras;
using Microsoft.Extensions.Logging;

namespace Maswadda.Ai.Idrak.Extras;

/// <summary>Machine facts the device-fit services share: physical memory, a device's memory budget, the power source.</summary>
internal static class IdrakMachine
{
    /// <summary>Physical memory visible to the process.</summary>
    public static long PhysicalMemoryBytes()
    {
        long total = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        return total > 0 ? total : 8L * 1024 * 1024 * 1024;
    }

    /// <summary>The memory <paramref name="device"/> offers: its VRAM for a GPU, physical memory for the CPU.</summary>
    public static DeviceMemoryBudget Budget(Device device)
    {
        if (device.IsGpu)
        {
            try
            {
                DeviceInfo info = DeviceListing.Describe(device);
                if (info.MemoryBytes is { } vram && vram > 0)
                {
                    return new DeviceMemoryBudget(string.IsNullOrWhiteSpace(info.Name) ? device.ToString() : info.Name, vram, true);
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // Fall back to the CPU budget below.
                Debug.WriteLine(ex.Message);
            }
        }

        return new DeviceMemoryBudget($"CPU ({Environment.ProcessorCount} cores)", PhysicalMemoryBytes(), false);
    }

    /// <summary>Whether the machine runs on battery now (read live on Windows; Idrak's once-per-process value elsewhere).</summary>
    public static bool OnBattery()
    {
        if (OperatingSystem.IsWindows())
        {
            try
            {
                return GetSystemPowerStatus(out SystemPowerStatus status) && status.ACLineStatus == 0;
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
            {
                Debug.WriteLine(ex.Message);
            }
        }

        return string.Equals(PowerSource.Current, "battery", StringComparison.Ordinal);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus status);

    /// <summary>The bytes of the files under <paramref name="folder"/>, giving up after <paramref name="budget"/> (null then).</summary>
    public static long? FolderBytes(string folder, TimeSpan budget)
    {
        if (!Directory.Exists(folder))
        {
            return 0;
        }

        var clock = Stopwatch.StartNew();
        long total = 0;
        try
        {
            foreach (string file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
            {
                total += new FileInfo(file).Length;
                if (clock.Elapsed > budget)
                {
                    return null;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return total;
        }

        return total;
    }
}

/// <summary>
/// "Will it run here?" (S-F1): reads each model's headers (<see cref="GgufFile"/> metadata and tensor index, or
/// config.json and <see cref="SafeTensorsReader"/> indexes), never its weights, and judges it with
/// <see cref="ModelFitRules"/> (with the tier policy's limits, <see cref="AiTierLimits"/>) against the memory of the device
/// the model's slot runs on (<see cref="IdrakDeviceResolver.ChooseFor"/>).
/// </summary>
public sealed class IdrakModelFitAdvisor : IModelFitAdvisorPort
{
    private readonly IdrakModelLocator _locator;
    private readonly IdrakDeviceResolver _devices;
    private readonly ISettingsService _settings;
    private readonly IOperationTracker _operations;
    private readonly ILogger<IdrakModelFitAdvisor> _logger;

    public IdrakModelFitAdvisor(
        IdrakModelLocator locator,
        IdrakDeviceResolver devices,
        ISettingsService settings,
        IOperationTracker operations,
        ILogger<IdrakModelFitAdvisor> logger)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _locator = locator ?? throw new ArgumentNullException(nameof(locator));
        _devices = devices ?? throw new ArgumentNullException(nameof(devices));
        _operations = operations ?? throw new ArgumentNullException(nameof(operations));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public Task<AiResult<IReadOnlyList<ModelFitAssessment>>> AssessInstalledAsync(int contextTokens = 4096, CancellationToken ct = default) =>
        IdrakExtrasOperation.RunAsync<IReadOnlyList<ModelFitAssessment>>(_operations, _logger, "Check model fit", null, (op, token) =>
        {
            IReadOnlyList<DiscoveredIdrakModel> models = _locator.DiscoverInstalledModels();
            var results = new List<ModelFitAssessment>(models.Count);
            foreach (DiscoveredIdrakModel model in models)
            {
                token.ThrowIfCancellationRequested();
                results.Add(Assess(model, contextTokens));
            }

            return results;
        }, ct);

    /// <inheritdoc />
    public Task<AiResult<ModelFitAssessment>> AssessAsync(string modelPath, int contextTokens = 4096, CancellationToken ct = default) =>
        IdrakExtrasOperation.RunAsync(_operations, _logger, "Check model fit", Path.GetFileName(modelPath), (op, token) =>
        {
            if (!File.Exists(modelPath) && !Directory.Exists(modelPath))
            {
                throw new FileNotFoundException($"Model not found: '{modelPath}'.", modelPath);
            }

            bool gguf = File.Exists(modelPath) && modelPath.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase);
            DiscoveredIdrakModel model = _locator.DiscoverInstalledModels()
                .FirstOrDefault(m => string.Equals(Path.GetFullPath(m.Path), Path.GetFullPath(modelPath), StringComparison.OrdinalIgnoreCase))
                ?? new DiscoveredIdrakModel(Path.GetFileNameWithoutExtension(modelPath.TrimEnd('\\', '/')), modelPath, IdrakModelRole.Chat, null, gguf);
            return Assess(model, contextTokens);
        }, ct);

    private ModelFitAssessment Assess(DiscoveredIdrakModel model, int contextTokens)
    {
        AiModelSlot slot = ModelTierPolicy.SlotFor(model.Role);
        DeviceChoice device = _devices.ChooseFor(slot == AiModelSlot.None ? AiModelSlot.Chat : slot, ModelTierPolicy.EstimateRuntimeBytes(model, onGpu: true));
        DeviceMemoryBudget budget = device is { IsGpu: true, MemoryBytes: > 0 }
            ? new DeviceMemoryBudget($"{device.Name} ({device.DeviceId})", device.MemoryBytes.Value, true)
            : new DeviceMemoryBudget("CPU (RAM)", IdrakMachine.PhysicalMemoryBytes(), false);
        ModelSizeFacts facts = ReadFacts(model);
        return ModelFitRules.Judge(model.Name, model.Path, model.Role.ToString(), facts, budget, Math.Clamp(contextTokens, 256, 1 << 20), _settings.Current.ModelTier);
    }

    /// <summary>The size facts of <paramref name="model"/> from its headers (missing facts stay null).</summary>
    internal ModelSizeFacts ReadFacts(DiscoveredIdrakModel model)
    {
        long weightBytes = IdrakModelLocator.EstimateWeightBytes(model);
        bool decoder = model.Role is IdrakModelRole.Chat or IdrakModelRole.Coding or IdrakModelRole.VisionLanguage;
        try
        {
            string? gguf = model.IsGguf && File.Exists(model.Path) ? model.Path
                : Directory.Exists(model.Path) ? Directory.EnumerateFiles(model.Path, "*.gguf").FirstOrDefault()
                : null;
            if (gguf is not null)
            {
                return ReadGguf(gguf, weightBytes, decoder);
            }

            if (Directory.Exists(model.Path))
            {
                return ReadFolder(model.Path, weightBytes, decoder);
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException or UnauthorizedAccessException or FormatException or InvalidOperationException or ArgumentException)
        {
            _logger.LogDebug(ex, "Reading model headers of {ModelPath} failed; judging by file size only.", model.Path);
        }

        return new ModelSizeFacts(weightBytes, null, null, null, null, null);
    }

    private static ModelSizeFacts ReadGguf(string path, long weightBytes, bool decoder)
    {
        using GgufFile file = GgufFile.Open(path);
        long parameters = file.Tensors.Values.Sum(t => t.Count);
        if (!decoder)
        {
            return new ModelSizeFacts(weightBytes, parameters, null, null, null, null);
        }

        string arch = file.Get("general.architecture", string.Empty);
        int layers = (int)file.Get($"{arch}.block_count", 0L);
        int heads = (int)file.Get($"{arch}.attention.head_count", 0L);
        int kvHeads = (int)file.Get($"{arch}.attention.head_count_kv", (long)heads);
        long embedding = file.Get($"{arch}.embedding_length", 0L);
        int headDim = (int)file.Get($"{arch}.attention.key_length", heads > 0 ? embedding / heads : 0L);
        int context = (int)Math.Min(int.MaxValue, file.Get($"{arch}.context_length", 0L));
        return new ModelSizeFacts(weightBytes, parameters, NullIfZero(layers), NullIfZero(kvHeads), NullIfZero(headDim), NullIfZero(context));
    }

    private static ModelSizeFacts ReadFolder(string folder, long weightBytes, bool decoder)
    {
        long? parameters = null;
        foreach (string file in Directory.EnumerateFiles(folder, "*.safetensors"))
        {
            using SafeTensorsReader reader = SafeTensorsReader.Open(file);
            parameters = (parameters ?? 0) + reader.Tensors.Values.Sum(t => t.Count);
        }

        string configPath = Path.Combine(folder, "config.json");
        if (!decoder || !File.Exists(configPath) || JsonNode.Parse(File.ReadAllText(configPath)) is not JsonObject config)
        {
            return new ModelSizeFacts(weightBytes, parameters, null, null, null, null);
        }

        JsonObject text = config["text_config"] as JsonObject ?? config;
        int layers = Int(text, "num_hidden_layers");
        int heads = Int(text, "num_attention_heads");
        int kvHeads = Int(text, "num_key_value_heads") is > 0 and var kv ? kv : heads;
        int hidden = Int(text, "hidden_size");
        int headDim = Int(text, "head_dim") is > 0 and var hd ? hd : heads > 0 ? hidden / heads : 0;
        int context = Int(text, "max_position_embeddings");
        return new ModelSizeFacts(weightBytes, parameters, NullIfZero(layers), NullIfZero(kvHeads), NullIfZero(headDim), NullIfZero(context));

        static int Int(JsonObject json, string key) =>
            json[key] is JsonValue value && value.TryGetValue(out long number) ? (int)Math.Clamp(number, 0, int.MaxValue) : 0;
    }

    private static int? NullIfZero(int value) => value > 0 ? value : null;
}

/// <summary>
/// Eco mode (S-F2): <see cref="ComputeResources.MaxCpuThreads"/> and <see cref="ComputeResources.CpuMemoryLimit"/>
/// set from <see cref="EcoModePolicy"/>, the power source watched so background AI waits on battery.
/// </summary>
public sealed class IdrakEcoModeService : IEcoModePort, IDisposable
{
    private static readonly TimeSpan PowerPollInterval = TimeSpan.FromSeconds(30);

    private readonly ILogger<IdrakEcoModeService> _logger;
    private readonly int _originalThreads;
    private readonly long? _originalMemoryLimit;
    private readonly Lock _gate = new();
    private EcoModeOptions _options = new();
    private EcoModeStatus _status;
    private Timer? _powerTimer;
    private bool _lastOnBattery;

    public IdrakEcoModeService(ILogger<IdrakEcoModeService> logger)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _originalThreads = ComputeResources.MaxCpuThreads;
        _originalMemoryLimit = ComputeResources.CpuMemoryLimit;
        _lastOnBattery = IdrakMachine.OnBattery();
        _status = BuildStatus(_options, _lastOnBattery);
    }

    /// <inheritdoc />
    public event Action<EcoModeStatus>? StatusChanged;

    /// <inheritdoc />
    public EcoModeStatus Current
    {
        get
        {
            lock (_gate)
            {
                return _status;
            }
        }
    }

    /// <inheritdoc />
    public bool ShouldDeferBackgroundWork
    {
        get
        {
            EcoModeOptions options;
            lock (_gate)
            {
                options = _options;
            }

            return options.PauseBackgroundAiOnBattery && IdrakMachine.OnBattery();
        }
    }

    /// <inheritdoc />
    public EcoModeStatus Apply(EcoModeOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        EcoModeStatus status;
        lock (_gate)
        {
            _options = options;
            _lastOnBattery = IdrakMachine.OnBattery();
            status = ApplyLocked();
            bool watch = options.Enabled || options.PauseBackgroundAiOnBattery;
            if (watch && _powerTimer is null)
            {
                _powerTimer = new Timer(_ => PollPower(), null, PowerPollInterval, PowerPollInterval);
            }
            else if (!watch && _powerTimer is not null)
            {
                _powerTimer.Dispose();
                _powerTimer = null;
            }
        }

        StatusChanged?.Invoke(status);
        return status;
    }

    /// <inheritdoc />
    public void ReleaseCachedMemory()
    {
        try
        {
            ComputeResources.ReleaseCachedMemory();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogDebug(ex, "Releasing Idrak cached memory failed.");
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _powerTimer?.Dispose();
            _powerTimer = null;
        }
    }

    private EcoModeStatus ApplyLocked()
    {
        EcoModeCaps caps = EcoModePolicy.Compute(_options, Environment.ProcessorCount, IdrakMachine.PhysicalMemoryBytes(), _lastOnBattery);
        try
        {
            ComputeResources.MaxCpuThreads = caps.CpuThreads > 0 ? caps.CpuThreads : _originalThreads;
            ComputeResources.CpuMemoryLimit = _options.Enabled ? caps.MemoryLimitBytes : _originalMemoryLimit;
            if (_options.Enabled)
            {
                ComputeResources.ReleaseCachedMemory();
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogWarning(ex, "Applying eco mode caps failed.");
        }

        _status = BuildStatus(_options, _lastOnBattery);
        return _status;
    }

    private static EcoModeStatus BuildStatus(EcoModeOptions options, bool onBattery)
    {
        EcoModeCaps caps = EcoModePolicy.Compute(options, Environment.ProcessorCount, IdrakMachine.PhysicalMemoryBytes(), onBattery);
        return new EcoModeStatus(
            options.Enabled,
            onBattery,
            caps.CpuThreads > 0 ? caps.CpuThreads : ComputeResources.MaxCpuThreads,
            options.Enabled ? caps.MemoryLimitBytes : ComputeResources.CpuMemoryLimit,
            caps.DeferBackgroundWork,
            EcoModePolicy.Describe(options, caps, onBattery));
    }

    private void PollPower()
    {
        EcoModeStatus? changed = null;
        lock (_gate)
        {
            bool onBattery = IdrakMachine.OnBattery();
            if (onBattery != _lastOnBattery)
            {
                _lastOnBattery = onBattery;
                changed = ApplyLocked();
            }
        }

        if (changed is not null)
        {
            StatusChanged?.Invoke(changed);
        }
    }
}

/// <summary>
/// AI Doctor (S-F3): devices, models per role (tiny rule applied), optional files (RNNoise model, espeak-ng), storage,
/// memory, and a short compute self-test per available device.
/// </summary>
public sealed class IdrakAiDoctorService : IAiDoctorPort
{
    private static readonly (AiModelSlot Slot, string Label, string Features)[] Roles =
    [
        (AiModelSlot.Chat, "Chat model", "rewrite, summaries, translation, titles, mind maps, branching chats"),
        (AiModelSlot.Coder, "Code completion model", "fill-in-the-middle code completion"),
        (AiModelSlot.Embedding, "Embedding model", "search by meaning"),
        (AiModelSlot.Speech, "Speech-to-text model", "transcription, dictation and subtitles"),
        (AiModelSlot.SpeechSynthesis, "Text-to-speech model", "read aloud"),
        (AiModelSlot.LineOcr, "Line OCR model", "OCR of images and the OCR overlay"),
    ];

    private readonly IdrakModelLocator _locator;
    private readonly IdrakDeviceResolver _devices;
    private readonly IOperationTracker _operations;
    private readonly ILogger<IdrakAiDoctorService> _logger;

    public IdrakAiDoctorService(
        IdrakModelLocator locator,
        IdrakDeviceResolver devices,
        IOperationTracker operations,
        ILogger<IdrakAiDoctorService> logger)
    {
        _locator = locator ?? throw new ArgumentNullException(nameof(locator));
        _devices = devices ?? throw new ArgumentNullException(nameof(devices));
        _operations = operations ?? throw new ArgumentNullException(nameof(operations));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public Task<AiResult<AiDoctorReport>> RunAsync(bool includeSelfTest = true, CancellationToken ct = default) =>
        IdrakExtrasOperation.RunAsync(_operations, _logger, "AI Doctor", null, (op, token) =>
        {
            var clock = Stopwatch.StartNew();
            var checks = new List<DoctorCheck>();

            op.Report(10, "Devices");
            CheckDevices(checks);
            CheckMemory(checks);
            token.ThrowIfCancellationRequested();

            op.Report(35, "Models");
            CheckModels(checks);
            token.ThrowIfCancellationRequested();

            op.Report(60, "Files and storage");
            CheckFiles(checks);
            CheckStorage(checks);

            if (includeSelfTest)
            {
                op.Report(80, "Self-test");
                SelfTest(checks, token);
            }

            return new AiDoctorReport(DateTimeOffset.Now, clock.Elapsed, checks);
        }, ct);

    private void CheckDevices(List<DoctorCheck> checks)
    {
        foreach (DetectedComputeDevice device in _devices.GetDetectedDevices())
        {
            string memory = device.MemoryBytes is { } bytes and > 0 ? $", {ModelFitRules.FormatBytes(bytes)}" : string.Empty;
            checks.Add(device.IsAvailable
                ? new DoctorCheck("Devices", device.Backend, DoctorCheckStatus.Ok, $"{device.Name}{memory}")
                : new DoctorCheck("Devices", device.Backend, DoctorCheckStatus.Info, $"Not available: {device.UnavailableReason ?? "no compatible device"}"));
        }

        checks.Add(new DoctorCheck("Devices", "Preferred device", DoctorCheckStatus.Info, _devices.DescribeWorkloadDevice(IdrakWorkloadKind.General)));
    }

    private static void CheckMemory(List<DoctorCheck> checks)
    {
        long ram = IdrakMachine.PhysicalMemoryBytes();
        checks.Add(ram < 7L * 1024 * 1024 * 1024
            ? new DoctorCheck("Devices", "Memory", DoctorCheckStatus.Warning, $"{ModelFitRules.FormatBytes(ram)} of RAM",
                "Keep to the smallest models and turn on eco mode (Settings ▸ Performance).")
            : new DoctorCheck("Devices", "Memory", DoctorCheckStatus.Ok, $"{ModelFitRules.FormatBytes(ram)} of RAM"));
    }

    private void CheckModels(List<DoctorCheck> checks)
    {
        IReadOnlyList<string> roots = _locator.GetSearchRoots();
        IReadOnlyList<DiscoveredIdrakModel> installed = _locator.DiscoverInstalledModels();
        checks.Add(new DoctorCheck("Models", "Model folders", roots.Count > 0 ? DoctorCheckStatus.Info : DoctorCheckStatus.Warning,
            roots.Count > 0 ? $"{string.Join("; ", roots)} ({installed.Count(m => m.IsUsable)} usable model(s))" : "No model folder exists yet",
            roots.Count > 0 ? null : $"Download the recommended tiny models in {AiGuidance.SettingsPath}."));

        foreach ((AiModelSlot slot, string label, string features) in Roles)
        {
            SlotResolution resolution = _locator.Resolve(slot);
            if (resolution.Chosen is { } chosen)
            {
                checks.Add(new DoctorCheck("Models", label, DoctorCheckStatus.Ok,
                    $"{chosen.Name} ({ModelFitRules.FormatBytes(chosen.DiskBytes)})"));
                continue;
            }

            DiscoveredIdrakModel? large = resolution.TooBigForTier.FirstOrDefault();
            RecommendedModel? tiny = RecommendedModels.TinyFor(slot);
            string fix = tiny is null ? $"See {AiGuidance.SettingsPath}." : $"Get {tiny.DisplayName} ({AiGuidance.FormatBytes(tiny.ApproxDownloadBytes)}) in {AiGuidance.SettingsPath}.";
            checks.Add(large is not null
                ? new DoctorCheck("Models", label, DoctorCheckStatus.Warning,
                    $"Only {large.Name} is installed, which is above the {AiGuidance.TierLabel(_locator.CurrentTier)} tier; {features} stay off.", fix)
                : new DoctorCheck("Models", label, DoctorCheckStatus.Info, $"None installed; {features} stay off.", fix));
        }
    }

    private static void CheckFiles(List<DoctorCheck> checks)
    {
        checks.Add(IdrakAudioFiles.HasRnNoise()
            ? new DoctorCheck("Files", "RNNoise model", DoctorCheckStatus.Ok, "Installed: voice cleanup uses RNNoise.")
            : new DoctorCheck("Files", "RNNoise model", DoctorCheckStatus.Info, "Not installed: voice cleanup uses spectral denoising.",
                $"Optional: put rnnoise.rnnn (300 KB) at {SafeRnNoisePath()} for better voice cleanup."));

        string? espeak = FindEspeak();
        checks.Add(espeak is not null
            ? new DoctorCheck("Files", "espeak-ng", DoctorCheckStatus.Ok, espeak)
            : new DoctorCheck("Files", "espeak-ng", DoctorCheckStatus.Info, "Not found: English read-aloud voices that need phonemes are unavailable.",
                "Optional: install espeak-ng, or set IDRAK_ESPEAK to its path."));
    }

    private void CheckStorage(List<DoctorCheck> checks)
    {
        string cache = ComputeResources.CacheFolder;
        long? cacheBytes = IdrakMachine.FolderBytes(cache, TimeSpan.FromSeconds(2));
        checks.Add(new DoctorCheck("Storage", "Idrak cache", DoctorCheckStatus.Info,
            cacheBytes is { } c ? $"{ModelFitRules.FormatBytes(c)} at {cache}" : $"Large (still counting) at {cache}"));

        long? modelBytes = IdrakMachine.FolderBytes(_locator.GetModelsRootDirectory(), TimeSpan.FromSeconds(2));
        if (modelBytes is { } m && m > 0)
        {
            checks.Add(new DoctorCheck("Storage", "Models", DoctorCheckStatus.Info, ModelFitRules.FormatBytes(m)));
        }
    }

    private void SelfTest(List<DoctorCheck> checks, CancellationToken token)
    {
        checks.Add(RunMatrixTest(Device.Cpu, "CPU"));
        Device preferred = _devices.ResolveCurrent();
        if (preferred.IsGpu)
        {
            token.ThrowIfCancellationRequested();
            Task<DoctorCheck> gpu = Task.Run(() => RunMatrixTest(preferred, preferred.ToString()), token);
            checks.Add(gpu.Wait(TimeSpan.FromSeconds(5), token)
                ? gpu.Result
                : new DoctorCheck("Self-test", preferred.ToString(), DoctorCheckStatus.Warning, "Did not finish within 5 seconds.",
                    "The GPU driver may be busy or outdated; AI falls back to the CPU."));
        }
    }

    /// <summary>A 64 × 64 matrix product on <paramref name="device"/> checked against a managed computation.</summary>
    internal static DoctorCheck RunMatrixTest(Device device, string name)
    {
        const int n = 64;
        try
        {
            var random = new Random(7);
            float[,] a = new float[n, n], b = new float[n, n];
            for (int i = 0; i < n; i++)
            {
                for (int j = 0; j < n; j++)
                {
                    a[i, j] = (float)(random.NextDouble() - 0.5);
                    b[i, j] = (float)(random.NextDouble() - 0.5);
                }
            }

            var clock = Stopwatch.StartNew();
            using Tensor ta = Tensor.From(a, device);
            using Tensor tb = Tensor.From(b, device);
            using Tensor product = ta.MatMul(tb);
            float[] values = product.ToArray();
            clock.Stop();

            double worst = 0;
            for (int i = 0; i < n; i++)
            {
                for (int j = 0; j < n; j++)
                {
                    double expected = 0;
                    for (int k = 0; k < n; k++)
                    {
                        expected += a[i, k] * b[k, j];
                    }

                    worst = Math.Max(worst, Math.Abs(expected - values[(i * n) + j]));
                }
            }

            return worst < 1e-2
                ? new DoctorCheck("Self-test", name, DoctorCheckStatus.Ok, $"Matrix product correct in {clock.Elapsed.TotalMilliseconds:0} ms.")
                : new DoctorCheck("Self-test", name, DoctorCheckStatus.Problem, $"Matrix product off by {worst:0.####}.",
                    "Update the GPU driver, or choose the CPU in Settings ▸ AI ▸ Device.");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return new DoctorCheck("Self-test", name, DoctorCheckStatus.Problem, $"Failed: {ex.Message}",
                "Choose another device in Settings ▸ AI ▸ Device.");
        }
    }

    private static string SafeRnNoisePath()
    {
        try
        {
            return RnNoisePlugin.DefaultModelPath;
        }
        catch (Exception)
        {
            return "the RNNoise model folder";
        }
    }

    private static string? FindEspeak()
    {
        string? configured = Environment.GetEnvironmentVariable("IDRAK_ESPEAK");
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured))
        {
            return configured;
        }

        string name = OperatingSystem.IsWindows() ? "espeak-ng.exe" : "espeak-ng";
        foreach (string folder in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                string candidate = Path.Combine(folder.Trim('"'), name);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
            catch (ArgumentException)
            {
                // A malformed PATH entry.
            }
        }

        string programFiles = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "eSpeak NG", "espeak-ng.exe");
        return File.Exists(programFiles) ? programFiles : null;
    }
}
