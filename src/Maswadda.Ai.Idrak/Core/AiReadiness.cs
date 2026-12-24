using Maswadda.Application.Ai;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;

namespace Maswadda.Ai.Idrak;

/// <summary>
/// Decides whether a feature can run on this machine and words the reason and the fix (pure: settings, the slot's
/// resolution and Idrak's load plan of the chosen model in, a <see cref="AiFeatureReadiness"/> out).
/// </summary>
public static class AiReadinessEvaluator
{
    public static AiFeatureReadiness Evaluate(
        AiFeatureDescriptor feature,
        AppSettings settings,
        SlotResolution? resolution,
        DiscoveredIdrakModel? installedChatModel = null,
        Func<DiscoveredIdrakModel, DeviceChoice>? deviceFor = null,
        Func<DiscoveredIdrakModel, IdrakLoadPlan>? planFor = null)
    {
        ArgumentNullException.ThrowIfNull(feature);
        ArgumentNullException.ThrowIfNull(settings);
        string name = feature.DisplayName;
        RecommendedModel? tinyModel = RecommendedModels.TinyFor(feature.Slot);

        if (!settings.EnableAiFeatures)
        {
            return feature.RequiresAi || feature.FallbackDescription is null
                ? new(feature.Id, name, AiReadinessState.AiOff, AiGuidance.AiOff(name), Fix: new(AiFixKind.TurnOnAi, $"Turn on \"{AiGuidance.EnableAiLabel}\""))
                : new(feature.Id, name, AiReadinessState.ReadyWithFallback, $"{name} is using {feature.FallbackDescription} because AI is turned off.",
                    Fix: new(AiFixKind.TurnOnAi, $"Turn on \"{AiGuidance.EnableAiLabel}\""));
        }

        if (!AiFeatureCatalog.IsToggleOn(feature.Toggle, settings))
        {
            string label = AiFeatureCatalog.ToggleLabel(feature.Toggle);
            return !feature.RequiresAi && feature.FallbackDescription is not null
                ? new(feature.Id, name, AiReadinessState.ReadyWithFallback, $"{name} is using {feature.FallbackDescription} because \"{label}\" is off.",
                    Fix: new(AiFixKind.TurnOnFeature, $"Turn on \"{label}\""))
                : new(feature.Id, name, AiReadinessState.FeatureOff, AiGuidance.FeatureOff(name, label), Fix: new(AiFixKind.TurnOnFeature, $"Turn on \"{label}\""));
        }

        if (feature.MinimumTier > settings.ModelTier)
        {
            return new(feature.Id, name, AiReadinessState.NeedsHigherTier, AiGuidance.NeedsHigherTier(name, feature.MinimumTier, settings.ModelTier),
                Needed: AiGuidance.TierLabel(feature.MinimumTier) + " tier", Available: AiGuidance.TierLabel(settings.ModelTier) + " tier",
                Fix: new(AiFixKind.SwitchTier, $"Switch to {AiGuidance.TierLabel(feature.MinimumTier)}", Tier: feature.MinimumTier));
        }

        if (feature.Slot == AiModelSlot.None || resolution is null)
        {
            return new(feature.Id, name, AiReadinessState.Ready, $"{name} is ready (no model needed).");
        }

        if (resolution.Chosen is { } chosen)
        {
            return ReadyWith(feature, chosen, settings, deviceFor?.Invoke(chosen) ?? DeviceChoice.Cpu(), PlanOf(planFor, chosen));
        }

        string? downloadKey = tinyModel is { CanDownload: true } ? tinyModel.Key : null;
        AiFixAction downloadFix = tinyModel is { CanDownload: true }
            ? new(AiFixKind.DownloadModel, $"Download {tinyModel.DisplayName} ({AiGuidance.FormatBytes(tinyModel.ApproxDownloadBytes)})", tinyModel.Key)
            : new(AiFixKind.OpenSettings, $"Open {AiGuidance.SettingsPath}");

        if (feature.FallbackDescription is not null)
        {
            string message = tinyModel is null
                ? $"{name} is using {feature.FallbackDescription}."
                : tinyModel.CanDownload
                    ? AiGuidance.UsingFallback(name, feature.FallbackDescription, tinyModel.DisplayName, tinyModel.ApproxDownloadBytes)
                    : $"{name} is using {feature.FallbackDescription}. {tinyModel.ManualInstallNote}";
            return new(feature.Id, name, AiReadinessState.ReadyWithFallback, message, Fix: downloadFix);
        }

        if (resolution.TooBigForTier.Count > 0)
        {
            DiscoveredIdrakModel smallest = resolution.TooBigForTier.OrderBy(m => m.Parameters ?? long.MaxValue).First();
            AiModelTier next = settings.ModelTier == AiModelTier.Tiny ? AiModelTier.Standard : AiModelTier.Large;
            string message = AiGuidance.ModelTooBigForTier(name, smallest.Name, smallest.Parameters, settings.ModelTier,
                tinyModel?.DisplayName, tinyModel?.ApproxDownloadBytes ?? 0);
            return new(feature.Id, name, AiReadinessState.ModelTooBigForTier, message, smallest.Name,
                Needed: AiGuidance.TierLimitText(settings.ModelTier),
                Available: smallest.Parameters is > 0 ? AiGuidance.FormatParameters(smallest.Parameters.Value) + " parameters" : null,
                Fix: downloadKey is not null ? downloadFix : new(AiFixKind.SwitchTier, $"Switch to {AiGuidance.TierLabel(next)}", Tier: next));
        }

        if (resolution.DoesNotFitMachine.Count > 0)
        {
            DiscoveredIdrakModel smallest = resolution.DoesNotFitMachine.OrderBy(m => m.Parameters ?? long.MaxValue).First();
            return NotEnoughMemory(feature, smallest, settings, tinyModel, deviceFor?.Invoke(smallest) ?? DeviceChoice.Cpu(), PlanOf(planFor, smallest));
        }

        if (feature.Slot == AiModelSlot.Coder && installedChatModel is not null && tinyModel is not null)
        {
            return new(feature.Id, name, AiReadinessState.ModelMissing,
                AiGuidance.FimNeedsCoder(installedChatModel.Name, tinyModel.DisplayName, tinyModel.ApproxDownloadBytes),
                Needed: "a fill-in-the-middle coder model", Available: installedChatModel.Name + " (chat model)", Fix: downloadFix);
        }

        string missing = tinyModel is null
            ? $"{name} needs a {AiFeatureCatalog.SlotPurpose(feature.Slot)} model, and none is installed. Open {AiGuidance.SettingsPath}."
            : tinyModel.CanDownload
                ? AiGuidance.ModelMissing(name, AiFeatureCatalog.SlotPurpose(feature.Slot), tinyModel.DisplayName, tinyModel.ApproxDownloadBytes)
                : $"{name} needs a {AiFeatureCatalog.SlotPurpose(feature.Slot)} model, and none is installed. {tinyModel.ManualInstallNote} ({AiGuidance.SettingsPath})";
        return new(feature.Id, name, AiReadinessState.ModelMissing, missing,
            Needed: $"a {AiFeatureCatalog.SlotPurpose(feature.Slot)} model", Available: "none installed",
            Fix: tinyModel is { CanDownload: false } ? new(AiFixKind.OpenSettings, "Link folder… in " + AiGuidance.SettingsPath, tinyModel.Key) : downloadFix);
    }

    private static IdrakLoadPlan PlanOf(Func<DiscoveredIdrakModel, IdrakLoadPlan>? planFor, DiscoveredIdrakModel model) =>
        planFor?.Invoke(model) ?? IdrakLoadPlan.Unknown("no load plan");

    private static AiFeatureReadiness ReadyWith(AiFeatureDescriptor feature, DiscoveredIdrakModel chosen, AppSettings settings, DeviceChoice device, IdrakLoadPlan plan)
    {
        string sizeText = chosen.Parameters is > 0 ? $", {AiGuidance.FormatParameters(chosen.Parameters.Value)} parameters" : string.Empty;
        string where = device.Describe();
        if (plan.Verdict == MachineFitVerdict.DoesNotFit)
        {
            return NotEnoughMemory(feature, chosen, settings, RecommendedModels.TinyFor(feature.Slot), device, plan);
        }

        // Idrak's own words for a model it splits or streams (its placement), never Maswadda's estimate.
        string tight = plan.Verdict == MachineFitVerdict.Tight ? $" Idrak: {plan.Summary}." : string.Empty;
        string gpuNote = settings.ModelTier == AiModelTier.Large && !device.IsGpu ? " Large models run slowly without a GPU." : string.Empty;
        return new(feature.Id, feature.DisplayName, AiReadinessState.Ready,
            $"{feature.DisplayName} is ready: {chosen.Name}{sizeText} on {where}.{tight}{gpuNote}{LoadTimeNote(chosen, device.IsGpu)}", chosen.Name);
    }

    /// <summary>
    /// The load-time note for a Large-tier GGUF model (bigger than the Standard tier allows): loading it takes minutes.
    /// Empty for every other model.
    /// </summary>
    public static string LoadTimeNote(DiscoveredIdrakModel model, bool onGpu)
    {
        ArgumentNullException.ThrowIfNull(model);
        if (!model.IsGguf || ModelTierPolicy.IsWithinTier(model, AiModelTier.Standard))
        {
            return string.Empty;
        }

        return onGpu
            ? " First load takes about 1–2 minutes; it then stays loaded while in use."
            : " First load takes a minute or more; it then stays loaded while in use.";
    }

    private static AiFeatureReadiness NotEnoughMemory(
        AiFeatureDescriptor feature,
        DiscoveredIdrakModel model,
        AppSettings settings,
        RecommendedModel? tinyModel,
        DeviceChoice device,
        IdrakLoadPlan plan)
    {
        // Idrak's figures: what its smallest weights' format needs and what the device reported free.
        long needed = plan.NeededBytes;
        long available = plan.AvailableBytes ?? 0;
        string memoryKind = device.IsGpu ? $"{device.DeviceId} memory" : "RAM";
        string? alternative = settings.ModelTier > AiModelTier.Tiny ? tinyModel?.DisplayName : null;
        return new(feature.Id, feature.DisplayName, AiReadinessState.NotEnoughMemory,
            AiGuidance.NotEnoughMemory(feature.DisplayName, model.Name, needed, available, memoryKind, alternative),
            model.Name,
            Needed: AiGuidance.FormatBytes(needed),
            Available: $"{AiGuidance.FormatBytes(available)} free of {memoryKind} ({plan.Summary})",
            Fix: settings.ModelTier > AiModelTier.Tiny
                ? new(AiFixKind.UseTinyAlternative, "Switch to the Tiny tier", tinyModel?.Key, AiModelTier.Tiny)
                : new(AiFixKind.OpenSettings, $"Open {AiGuidance.SettingsPath}"));
    }
}

/// <summary>
/// The readiness port over the live settings, the installed models and this machine. The shared adapter base checks it
/// before every feature runs; buttons and tooltips bind to it.
/// </summary>
public sealed class IdrakFeatureReadinessService : IAiFeatureReadinessPort, IDisposable
{
    private readonly ISettingsService _settings;
    private readonly IdrakModelLocator _locator;
    private readonly IdrakDeviceResolver _devices;

    public IdrakFeatureReadinessService(ISettingsService settings, IdrakModelLocator locator, IdrakDeviceResolver devices)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _locator = locator ?? throw new ArgumentNullException(nameof(locator));
        _devices = devices ?? throw new ArgumentNullException(nameof(devices));
        _locator.ModelsChanged += OnModelsChanged;
    }

    /// <summary>The device <paramref name="model"/> runs on in its slot.</summary>
    public DeviceChoice DeviceFor(DiscoveredIdrakModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        AiModelSlot slot = ModelTierPolicy.SlotFor(model.Role);
        return _devices.ChooseFor(slot == AiModelSlot.None ? AiModelSlot.Chat : slot);
    }

    /// <summary>How Idrak will load <paramref name="model"/> on its slot's device at the tier's context (<see cref="IdrakLoadPlanner"/>).</summary>
    public IdrakLoadPlan PlanFor(DiscoveredIdrakModel model, int? contextTokens = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        if (model.Role is not (IdrakModelRole.Chat or IdrakModelRole.Coding))
        {
            return IdrakLoadPlan.Unknown("Idrak plans memory for language models only.");
        }

        int context = contextTokens ?? ModelTierPolicy.Limits(_settings.Current.ModelTier).ContextLength;
        try
        {
            return IdrakLoadPlanner.Plan(model, IdrakDeviceResolver.ToDevice(DeviceFor(model)), context);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return IdrakLoadPlan.Unknown(ex.Message);                   // the chosen device does not exist or does not start
        }
    }

    /// <summary>Idrak's verdict for <paramref name="model"/> (<see cref="PlanFor"/>).</summary>
    public MachineFitVerdict Fit(DiscoveredIdrakModel model) => PlanFor(model).Verdict;

    public event Action? ReadinessChanged;

    public AiFeatureReadiness Check(AiFeatureId feature) => Evaluate(AiFeatureCatalog.Get(feature), []);

    public IReadOnlyList<AiFeatureReadiness> CheckAll()
    {
        var resolutions = new Dictionary<AiModelSlot, SlotResolution>();
        return [.. AiFeatureCatalog.All.Select(f => Evaluate(f, resolutions))];
    }

    /// <summary>The model <paramref name="feature"/> uses now, or null (no slot, fallback, or cannot run).</summary>
    public DiscoveredIdrakModel? ResolveModel(AiFeatureId feature)
    {
        AiFeatureDescriptor descriptor = AiFeatureCatalog.Get(feature);
        return descriptor.Slot == AiModelSlot.None ? null : _locator.Resolve(descriptor.Slot, _settings.Current.ModelTier, Fit).Chosen;
    }

    private AiFeatureReadiness Evaluate(AiFeatureDescriptor feature, Dictionary<AiModelSlot, SlotResolution> resolutions)
    {
        AppSettings settings = _settings.Current;
        SlotResolution? resolution = null;
        if (feature.Slot != AiModelSlot.None)
        {
            if (!resolutions.TryGetValue(feature.Slot, out resolution))
            {
                resolution = _locator.Resolve(feature.Slot, settings.ModelTier, Fit);
                resolutions[feature.Slot] = resolution;
            }
        }

        DiscoveredIdrakModel? chat = feature.Slot == AiModelSlot.Coder && resolution?.Chosen is null
            ? _locator.Resolve(AiModelSlot.Chat, settings.ModelTier, Fit).Chosen
            : null;
        AiFeatureReadiness readiness = AiReadinessEvaluator.Evaluate(feature, settings, resolution, chat, DeviceFor, m => PlanFor(m));
        if (feature.Id != AiFeatureId.WordAlignment || !readiness.CanRun)
        {
            return readiness;
        }

        // CTC speech models have no slot of their own (none is offered for download), so this one is looked up directly.
        return _locator.FindCtcSpeechModel() is { } ctc
            ? readiness with { ModelName = ctc.Name, Message = $"{feature.DisplayName} is ready with {ctc.Name}." }
            : readiness with { State = AiReadinessState.ModelMissing, Message = AiGuidance.WordAlignmentNeedsModel };
    }

    private void OnModelsChanged() => ReadinessChanged?.Invoke();

    public void Dispose() => _locator.ModelsChanged -= OnModelsChanged;
}
