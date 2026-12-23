using System.Runtime.InteropServices;
using Idrak.Models;
using Maswadda.Application.CodeCheck;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Microsoft.Extensions.Logging;

namespace Maswadda.Ai.Idrak;

/// <summary>
/// Idrak implementation of <see cref="ICodeCheckModelPort"/> for the Checker: picks the smallest installed model of the
/// requested tier (Tiny ≤ 2.4 GB of weights, Standard ≤ 9 GB, Large above), reports can-run with needed vs free memory
/// and the fix, and runs one chat-style generation through <see cref="IdrakModelHost"/> (visible in the activity tracker).
/// </summary>
/// <remarks>
/// WAVE2-MERGE: agent E1 owns the shared Idrak adapter base (tiny-model policy, device choice, leases, can-run report).
/// Re-implement this class on top of it (keep the port) when the branches merge.
/// </remarks>
public sealed class IdrakCodeCheckModel : ICodeCheckModelPort
{
    /// <summary>Largest weights accepted for the Standard tier.</summary>
    public const long StandardModelMaxBytes = 9L * 1024 * 1024 * 1024;

    private readonly ISettingsService _settings;
    private readonly IdrakModelLocator _locator;
    private readonly IdrakModelHost _host;
    private readonly IOperationTracker _operations;
    private readonly ILogger<IdrakCodeCheckModel> _logger;
    private readonly IHardwareTelemetryPort? _telemetry;

    public IdrakCodeCheckModel(
        ISettingsService settings,
        IdrakModelLocator locator,
        IdrakModelHost host,
        IOperationTracker operations,
        ILogger<IdrakCodeCheckModel> logger,
        IHardwareTelemetryPort? telemetry = null)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _locator = locator ?? throw new ArgumentNullException(nameof(locator));
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _operations = operations ?? throw new ArgumentNullException(nameof(operations));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _telemetry = telemetry;
    }

    /// <inheritdoc />
    public AiModelReadiness CheckReadiness(AiModelTier tier, CodeModelPurpose purpose = CodeModelPurpose.Analyze)
    {
        AppSettings settings = _settings.Current;
        if (!settings.EnableAiFeatures)
        {
            return AiModelReadiness.Unavailable(tier, "AI features are turned off.", "Settings → AI → turn on \"Enable AI features (Idrak)\". Rule-based checks still work.");
        }

        (DiscoveredIdrakModel Model, long Bytes)? pick;
        try
        {
            pick = PickModel(tier, purpose);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Checker model discovery failed.");
            return AiModelReadiness.Unavailable(tier, $"Could not scan the models folder ({ex.Message}).", "Check the Idrak models folder in Settings.");
        }

        if (pick is null)
        {
            return AiModelReadiness.Unavailable(tier, MissingMessage(tier), MissingFix(tier));
        }

        (DiscoveredIdrakModel model, long bytes) = pick.Value;
        bool alreadyLoaded = IsLoaded(model.Path);
        long needed = alreadyLoaded ? RuntimeOverheadBytes : EstimateNeededBytes(bytes);
        long? available = AvailablePhysicalMemory();
        int context = Math.Min(4096, IdrakModelLocator.ReadMaxPositions(model));
        string device = DescribeDevice(settings);
        string name = ShortName(model.Name);

        if (available is long free && needed > free)
        {
            return new AiModelReadiness(tier, false, name, bytes, needed, free, context, device,
                $"{name} ({AiModelReadiness.FormatBytes(bytes)}) needs about {AiModelReadiness.FormatBytes(needed)} of RAM but only {AiModelReadiness.FormatBytes(free)} is free.",
                tier == AiModelTier.Tiny ? "Close other apps to free memory." : "Close other apps, or switch to the Tiny tier.");
        }

        string memory = available is long f
            ? $"needs ~{AiModelReadiness.FormatBytes(needed)} RAM, {AiModelReadiness.FormatBytes(f)} free"
            : $"needs ~{AiModelReadiness.FormatBytes(needed)} RAM";
        string loadedNote = alreadyLoaded ? ", already loaded" : string.Empty;
        return new AiModelReadiness(tier, true, name, bytes, needed, available, context, device,
            $"{name} ({AiModelReadiness.FormatBytes(bytes)}{loadedNote}) on {device} · {memory}.", null);
    }

    /// <summary>True when <paramref name="modelPath"/> is already loaded in the shared host (reusing it costs only the KV cache).</summary>
    private bool IsLoaded(string modelPath)
    {
        try
        {
            string prefix = Path.GetFullPath(modelPath) + "|";
            return _host.GetLoadedModels().Any(l => l.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or ObjectDisposedException)
        {
            return false;
        }
    }

    /// <inheritdoc />
    public async Task<AiResult<CodeModelReply>> GenerateAsync(CodeModelRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        AiModelReadiness readiness = CheckReadiness(request.Tier, request.Purpose);
        if (!readiness.CanRun)
        {
            return AiResult<CodeModelReply>.Fail(readiness.StatusLine);
        }

        (DiscoveredIdrakModel model, _) = PickModel(request.Tier, request.Purpose)!.Value;
        string name = ShortName(model.Name);
        using IOperationHandle op = _operations.Begin("Checker (Idrak)", $"Loading {name}", 5);
        try
        {
            PretrainedModel loaded = await _host.GetOrLoadPretrainedAsync(model.Path, IdrakWorkloadKind.Text, isTinyOrFim: request.Tier == AiModelTier.Tiny, ct).ConfigureAwait(false);
            op.Report(40, $"Generating with {name}");
            double tokensPerSecond = 0;
            string text = await IdrakTextAssistant.GenerateChatTextAsync(
                loaded,
                request.SystemPrompt,
                request.UserPrompt,
                Math.Clamp(request.MaxTokens, 16, 2048),
                request.Temperature,
                draft: null,
                onStats: stats =>
                {
                    tokensPerSecond = stats.TokensPerSecond;
                    _telemetry?.RecordGenerationMetrics(stats.TokensPerSecond, name);
                },
                ct).ConfigureAwait(false);

            if (string.IsNullOrWhiteSpace(text))
            {
                op.Fail("Empty reply");
                return AiResult<CodeModelReply>.Fail($"{name} returned an empty reply.");
            }

            op.Complete($"{name}: done");
            return AiResult<CodeModelReply>.Ok(new CodeModelReply(text, name, request.Tier, tokensPerSecond));
        }
        catch (OperationCanceledException)
        {
            op.Fail("Cancelled");
            return AiResult<CodeModelReply>.Fail("Cancelled.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Checker generation failed with {Model}.", name);
            op.Fail(ex.Message, ex);
            return AiResult<CodeModelReply>.Fail($"{name} failed: {ex.Message}");
        }
    }

    /// <summary>
    /// The smallest installed model of the tier. Analyze prefers chat models; writing prefers instruction-tuned coders,
    /// then chat models, and only then base coders (a base model given a chat prompt tends to echo the prompt).
    /// </summary>
    private (DiscoveredIdrakModel Model, long Bytes)? PickModel(AiModelTier tier, CodeModelPurpose purpose)
    {
        Func<DiscoveredIdrakModel, bool>[] groups = purpose == CodeModelPurpose.WriteCode
            ?
            [
                m => m.Role == IdrakModelRole.Coding && LooksInstructTuned(m.Name),
                m => m.Role == IdrakModelRole.Chat,
                m => m.Role == IdrakModelRole.Coding,
                m => m.Role == IdrakModelRole.FillInMiddle
            ]
            :
            [
                m => m.Role == IdrakModelRole.Chat,
                m => m.Role == IdrakModelRole.Coding && LooksInstructTuned(m.Name),
                m => m.Role == IdrakModelRole.Coding,
                m => m.Role == IdrakModelRole.FillInMiddle
            ];
        (long min, long max) = tier switch
        {
            AiModelTier.Tiny => (0L, IdrakModelLocator.TinyModelMaxBytes),
            AiModelTier.Standard => (IdrakModelLocator.TinyModelMaxBytes + 1, StandardModelMaxBytes),
            _ => (StandardModelMaxBytes + 1, long.MaxValue)
        };

        IReadOnlyList<DiscoveredIdrakModel> all = _locator.DiscoverInstalledModels();
        foreach (Func<DiscoveredIdrakModel, bool> group in groups)
        {
            var match = all
                .Where(group)
                .Select(m => (Model: m, Bytes: IdrakModelLocator.EstimateWeightBytes(m)))
                .Where(x => x.Bytes > 0 && x.Bytes >= min && x.Bytes <= max)
                .OrderBy(x => x.Bytes)
                .ThenBy(x => x.Model.Name, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault();
            if (match.Model is not null)
            {
                return match;
            }
        }

        return null;
    }

    /// <summary>True for instruction/chat-tuned names (Instruct, Chat, -it, Qwen3 hybrids); false for "-Base" and plain coder bases.</summary>
    public static bool LooksInstructTuned(string name)
    {
        string n = name.ToLowerInvariant();
        if (n.Contains("-base", StringComparison.Ordinal) || n.EndsWith("base", StringComparison.Ordinal))
        {
            return false;
        }

        return n.Contains("instruct", StringComparison.Ordinal) || n.Contains("chat", StringComparison.Ordinal)
               || n.Contains("-it", StringComparison.Ordinal) || n.Contains("qwen3", StringComparison.Ordinal);
    }

    /// <summary>KV cache, tokenizer and runtime working memory on top of the weights.</summary>
    public const long RuntimeOverheadBytes = 384L * 1024 * 1024;

    /// <summary>Weights plus runtime, KV cache and tokenizer overhead (measured ≈ 2× the bf16 file for Qwen3-0.6B).</summary>
    /// <remarks>WAVE2-MERGE: agent G's ModelFitRules/IModelFitAdvisorPort and E1's can-run report estimate the same thing; keep one (with this measured factor).</remarks>
    public static long EstimateNeededBytes(long weightBytes) => (weightBytes * 2) + RuntimeOverheadBytes;

    private static string MissingMessage(AiModelTier tier) => tier switch
    {
        AiModelTier.Tiny => "no tiny chat or coder model (≤ 2.4 GB) is installed.",
        AiModelTier.Standard => "no standard-size chat or coder model (2.4–9 GB) is installed.",
        _ => "no large model (> 9 GB) is installed."
    };

    private static string MissingFix(AiModelTier tier) => tier switch
    {
        AiModelTier.Tiny => "Download Qwen2.5-Coder-0.5B (~1 GB) or Qwen3-0.6B (~1.4 GB) into the Idrak models folder (Settings → AI), or point that folder at one that has them. Rule-based checks still work.",
        AiModelTier.Standard => "Use the Tiny tier, or download e.g. Qwen3-1.7B (~3.9 GB, needs ~8 GB free RAM).",
        _ => "Use the Tiny or Standard tier."
    };

    private static string DescribeDevice(AppSettings settings)
    {
        IdrakComputeDevice device = settings.TextModelDevice != IdrakComputeDevice.Auto ? settings.TextModelDevice : settings.PreferredIdrakDevice;
        return device switch
        {
            IdrakComputeDevice.Cpu => "CPU",
            IdrakComputeDevice.Cuda => "CUDA GPU (falls back to CPU)",
            IdrakComputeDevice.Vulkan => "Vulkan GPU (falls back to CPU)",
            IdrakComputeDevice.Hip => "HIP GPU (falls back to CPU)",
            _ => "Auto device"
        };
    }

    /// <summary>"Qwen/Qwen3-0.6B/c1899de289a0" → "Qwen3-0.6B": the last path segment that is not a snapshot hash.</summary>
    public static string ShortName(string name)
    {
        string[] parts = name.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        for (int i = parts.Length - 1; i >= 0; i--)
        {
            string part = parts[i];
            bool isHash = part.Length is >= 8 and <= 64 && part.All(char.IsAsciiHexDigit);
            if (!isHash)
            {
                return part;
            }
        }

        return name;
    }

    private static long? AvailablePhysicalMemory()
    {
        if (OperatingSystem.IsWindows())
        {
            var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
            if (GlobalMemoryStatusEx(ref status))
            {
                return (long)status.AvailablePhysical;
            }
        }

        long total = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        return total > 0 ? total : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhysical;
        public ulong AvailablePhysical;
        public ulong TotalPageFile;
        public ulong AvailablePageFile;
        public ulong TotalVirtual;
        public ulong AvailableVirtual;
        public ulong AvailableExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);
}
