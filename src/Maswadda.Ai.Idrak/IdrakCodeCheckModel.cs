using Idrak.Abstraction.Generation;
using Idrak.Models;
using Maswadda.Application.Ai;
using Maswadda.Application.CodeCheck;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Microsoft.Extensions.Logging;

namespace Maswadda.Ai.Idrak;

/// <summary>
/// Idrak implementation of <see cref="ICodeCheckModelPort"/> for the Checker and the staged writer, on E1's adapter base:
/// the requested tier is checked against the Settings tier (the opt-in ceiling) and <see cref="AiTierLimits"/> through
/// <see cref="ModelTierPolicy"/>, memory against this machine on the model's device, and every message is worded by
/// <see cref="AiGuidance"/>. The model is leased from the shared <see cref="IdrakModelHost"/> (keep-alive, device choice)
/// and the run is visible in the activity tracker under "Code checker".
/// </summary>
public sealed class IdrakCodeCheckModel : IdrakAiServiceBase, ICodeCheckModelPort
{
    private const string FeatureName = "The code checker";
    private const string FallbackNote = "Rule-based checks still work.";

    private readonly IMachineProfileProvider _machine;

    public IdrakCodeCheckModel(IdrakAiContext ai, IMachineProfileProvider machine)
        : base(ai)
    {
        _machine = machine ?? throw new ArgumentNullException(nameof(machine));
    }

    /// <inheritdoc />
    public AiModelReadiness CheckReadiness(AiModelTier tier, CodeModelPurpose purpose = CodeModelPurpose.Analyze) =>
        Evaluate(tier, purpose).Readiness;

    private (AiModelReadiness Readiness, DiscoveredIdrakModel? Model, DeviceChoice? Device) Evaluate(AiModelTier tier, CodeModelPurpose purpose)
    {
        AppSettings settings = Settings;
        if (!settings.EnableAiFeatures)
        {
            return (AiModelReadiness.Unavailable(tier, AiGuidance.AiOff(FeatureName), FallbackNote), null, null);
        }

        if (tier > settings.ModelTier)
        {
            return (AiModelReadiness.Unavailable(tier, AiGuidance.NeedsHigherTier(FeatureName, tier, settings.ModelTier),
                $"Switch tier in {AiGuidance.SettingsPath}, or pick the {AiGuidance.TierLabel(settings.ModelTier)} tier here."), null, null);
        }

        IReadOnlyList<DiscoveredIdrakModel> installed;
        try
        {
            installed = Ai.Locator.DiscoverInstalledModels();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Logger.LogWarning(ex, "Checker model discovery failed.");
            return (AiModelReadiness.Unavailable(tier, $"Could not scan the models folder ({ex.Message}).", $"Check the models folder in {AiGuidance.SettingsPath}."), null, null);
        }

        MachineProfileInfo machine = _machine.GetProfile();
        List<DiscoveredIdrakModel> tooBig = [];
        List<DiscoveredIdrakModel> noFit = [];
        foreach (Func<DiscoveredIdrakModel, bool> group in RoleGroups(purpose))
        {
            List<DiscoveredIdrakModel> candidates = [.. installed.Where(m => m.IsUsable && !ModelTierPolicy.IsToyChatModel(m) && group(m))];
            tooBig.AddRange(candidates.Where(m => !ModelTierPolicy.IsWithinTier(m, tier)));
            List<DiscoveredIdrakModel> withinTier = [.. candidates.Where(m => ModelTierPolicy.IsWithinTier(m, tier))];
            List<DiscoveredIdrakModel> fitting = [.. withinTier.Where(m => ModelTierPolicy.MachineFit(m, machine, Ai.Readiness.DeviceFor(m)) != MachineFitVerdict.DoesNotFit)];
            noFit.AddRange(withinTier.Except(fitting));
            if (ModelTierPolicy.Pick(fitting, tier, machine, Ai.Readiness.DeviceFor) is { } chosen)
            {
                DeviceChoice device = Ai.Readiness.DeviceFor(chosen);
                return (Ready(tier, chosen, device, machine), chosen, device);
            }
        }

        if (noFit.Count > 0)
        {
            DiscoveredIdrakModel smallest = noFit.OrderBy(m => m.Parameters ?? long.MaxValue).First();
            DeviceChoice device = Ai.Readiness.DeviceFor(smallest);
            long needed = ModelTierPolicy.EstimateRuntimeBytes(smallest, device.IsGpu);
            string name = ShortName(smallest.Name);
            return (new AiModelReadiness(tier, false, name, IdrakModelLocator.EstimateWeightBytes(smallest), needed, machine.AvailableRamBytes,
                0, device.Describe(), AiGuidance.NotEnoughMemory(FeatureName, name, needed, machine.AvailableRamBytes, device.IsGpu ? "GPU memory" : "RAM", null),
                tier == AiModelTier.Tiny ? "Close other apps to free memory. " + FallbackNote : $"Close other apps, or switch to the Tiny tier in {AiGuidance.SettingsPath}."), null, null);
        }

        if (tooBig.Count > 0)
        {
            DiscoveredIdrakModel smallest = tooBig.OrderBy(m => m.Parameters ?? long.MaxValue).First();
            return (AiModelReadiness.Unavailable(tier,
                AiGuidance.ModelTooBigForTier(FeatureName, ShortName(smallest.Name), smallest.Parameters, tier, tier == AiModelTier.Tiny ? "Qwen2.5-Coder-0.5B" : null, 1L << 30),
                MissingFix(tier)), null, null);
        }

        return (AiModelReadiness.Unavailable(tier,
            $"no {AiGuidance.TierLabel(tier)}-tier chat or coder model ({AiGuidance.TierLimitText(tier)}) is installed.", MissingFix(tier)), null, null);
    }

    private AiModelReadiness Ready(AiModelTier tier, DiscoveredIdrakModel model, DeviceChoice device, MachineProfileInfo machine)
    {
        string name = ShortName(model.Name);
        long weights = IdrakModelLocator.EstimateWeightBytes(model);
        long needed = ModelTierPolicy.EstimateRuntimeBytes(model, device.IsGpu);
        int context = Ai.Host.ContextLength;
        string memory = $"needs ~{AiModelReadiness.FormatBytes(needed)} {(device.IsGpu ? "GPU memory" : "RAM")}, {AiModelReadiness.FormatBytes(machine.AvailableRamBytes)} RAM free";

        // Needed vs available VRAM/RAM, and the GPU+CPU layer split when the weights do not fit the GPU (agent Q's test writer shows it).
        ModelPlacement placement = ModelPlacementEstimator.Estimate(weights, null, device.IsGpu ? device.Name : null,
            device.IsGpu ? device.MemoryBytes ?? machine.GpuMemoryBytes : null, machine.AvailableRamBytes, model.IsGguf);
        if (placement.Kind == ModelPlacementKind.GpuCpuSplit)
        {
            memory = $"GPU+CPU split, needs ~{AiModelReadiness.FormatBytes(placement.NeededVramBytes)} GPU memory and ~{AiModelReadiness.FormatBytes(placement.NeededRamBytes)} RAM, {AiModelReadiness.FormatBytes(machine.AvailableRamBytes)} RAM free";
        }

        return new AiModelReadiness(tier, true, name, weights, needed, machine.AvailableRamBytes, context, device.Describe(),
            $"{name} ({AiModelReadiness.FormatBytes(weights)}) on {device.Describe()} · {memory}.{AiReadinessEvaluator.LoadTimeNote(model, device.IsGpu)}", null)
        {
            Placement = placement
        };
    }

    /// <inheritdoc />
    public async Task<AiResult<CodeModelReply>> GenerateAsync(CodeModelRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        (AiModelReadiness readiness, DiscoveredIdrakModel? model, _) = Evaluate(request.Tier, request.Purpose);
        if (!readiness.CanRun || model is null)
        {
            return AiResult<CodeModelReply>.Fail(readiness.StatusLine);
        }

        string name = ShortName(model.Name);
        using IOperationHandle op = Ai.Operations.Begin("Code checker", $"Loading {name}", 5);
        try
        {
            var progress = new Progress<double>(f => op.Report(5 + (35 * f), $"Loading {name} ({f:P0})"));
            AiModelSlot slot = model.Role == IdrakModelRole.Coding ? AiModelSlot.Coder : AiModelSlot.Chat;
            using ModelLease<PretrainedModel> lease = await Ai.Host.LeaseTextAsync(model.Path, progress, ct, slot).ConfigureAwait(false);
            op.Report(40, $"Generating with {name}");
            (string text, GenerationStats? stats) = await IdrakChat.GenerateAsync(
                lease.Model,
                request.SystemPrompt,
                request.UserPrompt,
                Math.Clamp(request.MaxTokens, 16, 2048),
                request.Temperature,
                Ai.Host.ContextLength,
                ct).ConfigureAwait(false);
            double tokensPerSecond = stats?.TokensPerSecond ?? 0;
            Ai.Telemetry?.RecordGenerationMetrics(tokensPerSecond, name);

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
            op.Fail(AiGuidance.Cancelled("Code checker"));
            return AiResult<CodeModelReply>.Fail("Cancelled.");
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Checker generation failed with {Model}.", name);
            string message = AiGuidance.Failed("Code checker", ex);
            op.Fail(message, ex);
            return AiResult<CodeModelReply>.Fail(message);
        }
    }

    /// <summary>
    /// Model preference by purpose. Analyze prefers chat models; writing prefers instruction-tuned coders, then chat
    /// models, and only then base coders (a base model given a chat prompt tends to echo the prompt). Within a group the
    /// tier policy picks (the smallest at Tiny; the largest that fits this machine at Standard and Large).
    /// </summary>
    private static Func<DiscoveredIdrakModel, bool>[] RoleGroups(CodeModelPurpose purpose) => purpose == CodeModelPurpose.WriteCode
        ?
        [
            m => m.Role == IdrakModelRole.Coding && LooksInstructTuned(m.Name),
            m => m.Role == IdrakModelRole.Chat,
            m => m.Role == IdrakModelRole.Coding
        ]
        :
        [
            m => m.Role == IdrakModelRole.Chat,
            m => m.Role == IdrakModelRole.Coding && LooksInstructTuned(m.Name),
            m => m.Role == IdrakModelRole.Coding
        ];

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

    private static string MissingFix(AiModelTier tier) => tier switch
    {
        AiModelTier.Tiny => $"Download Qwen2.5-Coder-0.5B (~1 GB) or Qwen3-0.6B (~1.4 GB) in {AiGuidance.SettingsPath}. {FallbackNote}",
        AiModelTier.Standard => "Use the Tiny tier, or download e.g. Qwen3-1.7B (~3.9 GB, needs ~8 GB free RAM).",
        _ => $"Download a 7B instruct coder such as Qwen2.5-Coder-7B-Instruct (~4.4 GB as Q4 GGUF) in {AiGuidance.SettingsPath}, or use the Standard or Tiny tier (lower quality)."
    };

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
}
