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
        RecommendedModel? starter = RecommendedModels.StarterFor(feature.Slot);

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

        if (feature.Slot == AiModelSlot.None || resolution is null)
        {
            return new(feature.Id, name, AiReadinessState.Ready, $"{name} is ready (no model needed).");
        }

        if (resolution.Chosen is { } chosen)
        {
            return ReadyWith(feature, chosen, deviceFor?.Invoke(chosen) ?? DeviceChoice.Cpu(), PlanOf(planFor, chosen));
        }

        AiFixAction downloadFix = starter is { CanDownload: true }
            ? new(AiFixKind.DownloadModel, $"Download {starter.DisplayName} ({AiGuidance.FormatBytes(starter.ApproxDownloadBytes)})", starter.Key)
            : new(AiFixKind.OpenSettings, $"Open {AiGuidance.SettingsPath}");

        if (feature.FallbackDescription is not null)
        {
            string message = starter is null
                ? $"{name} is using {feature.FallbackDescription}."
                : starter.CanDownload
                    ? AiGuidance.UsingFallback(name, feature.FallbackDescription, starter.DisplayName, starter.ApproxDownloadBytes)
                    : $"{name} is using {feature.FallbackDescription}. {starter.ManualInstallNote}";
            return new(feature.Id, name, AiReadinessState.ReadyWithFallback, message, Fix: downloadFix);
        }

        if (feature.Slot == AiModelSlot.Coder && installedChatModel is not null && starter is not null)
        {
            return new(feature.Id, name, AiReadinessState.ModelMissing,
                AiGuidance.FimNeedsCoder(installedChatModel.Name, starter.DisplayName, starter.ApproxDownloadBytes),
                Needed: "a fill-in-the-middle coder model", Available: installedChatModel.Name + " (chat model)", Fix: downloadFix);
        }

        string missing = starter is null
            ? $"{name} needs a {AiFeatureCatalog.SlotPurpose(feature.Slot)} model, and none is installed. Open {AiGuidance.SettingsPath}."
            : starter.CanDownload
                ? AiGuidance.ModelMissing(name, AiFeatureCatalog.SlotPurpose(feature.Slot), starter.DisplayName, starter.ApproxDownloadBytes)
                : $"{name} needs a {AiFeatureCatalog.SlotPurpose(feature.Slot)} model, and none is installed. {starter.ManualInstallNote} ({AiGuidance.SettingsPath})";
        return new(feature.Id, name, AiReadinessState.ModelMissing, missing,
            Needed: $"a {AiFeatureCatalog.SlotPurpose(feature.Slot)} model", Available: "none installed",
            Fix: starter is { CanDownload: false } ? new(AiFixKind.OpenSettings, "Link folder… in " + AiGuidance.SettingsPath, starter.Key) : downloadFix);
    }

    private static IdrakLoadPlan PlanOf(Func<DiscoveredIdrakModel, IdrakLoadPlan>? planFor, DiscoveredIdrakModel model) =>
        planFor?.Invoke(model) ?? IdrakLoadPlan.Unknown("no load plan");

    private static AiFeatureReadiness ReadyWith(AiFeatureDescriptor feature, DiscoveredIdrakModel chosen, DeviceChoice device, IdrakLoadPlan plan)
    {
        string sizeText = chosen.Parameters is > 0 ? $", {AiGuidance.FormatParameters(chosen.Parameters.Value)} parameters" : string.Empty;

        // Idrak's own words for a model it splits, streams or has no room for now. The load decides, never this check.
        string plannedText = plan.Verdict is MachineFitVerdict.Tight or MachineFitVerdict.DoesNotFit ? $" Idrak: {plan.Summary}" : string.Empty;
        return new(feature.Id, feature.DisplayName, AiReadinessState.Ready,
            $"{feature.DisplayName} uses {chosen.Name}{sizeText} on {device.Describe()}.{plannedText}", chosen.Name);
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
        AiModelSlot slot = ModelRoles.SlotFor(model.Role);
        return _devices.ChooseFor(slot == AiModelSlot.None ? AiModelSlot.Chat : slot);
    }

    /// <summary>How Idrak will load <paramref name="model"/> on its slot's device (<see cref="IdrakLoadPlanner"/>).</summary>
    public IdrakLoadPlan PlanFor(DiscoveredIdrakModel model, int? contextTokens = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        if (model.Role is not (IdrakModelRole.Chat or IdrakModelRole.Coding))
        {
            return IdrakLoadPlan.Unknown("Idrak plans memory for language models only.");
        }

        int context = contextTokens ?? IdrakModelHost.ContextLength;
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
        return descriptor.Slot == AiModelSlot.None ? null : _locator.Resolve(descriptor.Slot).Chosen;
    }

    private AiFeatureReadiness Evaluate(AiFeatureDescriptor feature, Dictionary<AiModelSlot, SlotResolution> resolutions)
    {
        AppSettings settings = _settings.Current;
        SlotResolution? resolution = null;
        if (feature.Slot != AiModelSlot.None)
        {
            if (!resolutions.TryGetValue(feature.Slot, out resolution))
            {
                resolution = _locator.Resolve(feature.Slot);
                resolutions[feature.Slot] = resolution;
            }
        }

        DiscoveredIdrakModel? chat = feature.Slot == AiModelSlot.Coder && resolution?.Chosen is null
            ? _locator.Resolve(AiModelSlot.Chat).Chosen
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
