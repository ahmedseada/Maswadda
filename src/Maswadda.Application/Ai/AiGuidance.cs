using System.Globalization;
using Maswadda.Application.Models;

namespace Maswadda.Application.Ai;

/// <summary>
/// The user-facing wording of every AI availability message: what is wrong, what this machine has against what is
/// needed, and the fix (turn AI on, download a named model, switch tier, or use the tiny alternative). Every AI port and
/// view model builds its messages here so they stay accurate and consistent.
/// </summary>
public static class AiGuidance
{
    /// <summary>Said when a script cannot be timed because no CTC speech model is installed.</summary>
    public const string WordAlignmentNeedsModel =
        "Word highlighting needs a CTC speech model, and none is installed. Whisper cannot do it. Use \"Link folder\" in Settings → AI & Models to add one that Idrak can load.";

    /// <summary>Where the AI settings and model downloads live.</summary>
    public const string SettingsPath = "Settings → AI & Models";

    /// <summary>The label of the master AI switch.</summary>
    public const string EnableAiLabel = "Enable AI features";

    /// <summary>The generic message when a port has no implementation at all (AI module not installed).</summary>
    public static string Unavailable =>
        $"This AI feature isn't available in this build. Open {SettingsPath} to check which AI features and models are ready.";

    /// <summary>AI is switched off.</summary>
    public static string AiOff(string feature) =>
        $"{feature} uses AI, which is turned off. Turn on \"{EnableAiLabel}\" in {SettingsPath}.";

    /// <summary>The feature's own switch is off.</summary>
    public static string FeatureOff(string feature, string toggleLabel) =>
        $"{feature} is turned off. Turn on \"{toggleLabel}\" in {SettingsPath}.";

    /// <summary>No model for the feature is installed.</summary>
    public static string ModelMissing(string feature, string modelPurpose, string recommendedName, long downloadBytes) =>
        $"{feature} needs a {modelPurpose} model, and none is installed. Download {recommendedName} ({FormatBytes(downloadBytes)}) "
        + $"with the Download button in {SettingsPath}.";

    /// <summary>Models exist but all are over the current tier's size limit.</summary>
    public static string ModelTooBigForTier(
        string feature,
        string foundName,
        long? foundParameters,
        AiModelTier tier,
        string? recommendedName,
        long recommendedBytes) =>
        $"{feature}: the installed model {foundName}{(foundParameters is > 0 ? $" ({FormatParameters(foundParameters.Value)} parameters)" : string.Empty)} "
        + $"is over the {TierLabel(tier)} tier limit of {TierLimitText(tier)}. "
        + (recommendedName is null
            ? $"Switch to a higher tier in {SettingsPath}."
            : $"Download {recommendedName} ({FormatBytes(recommendedBytes)}) in {SettingsPath}, or switch to a higher tier there.");

    /// <summary>The model does not fit this machine's memory.</summary>
    public static string NotEnoughMemory(string feature, string modelName, long neededBytes, long availableBytes, string memoryKind, string? tinyAlternative) =>
        $"{feature} can't run here: {modelName} needs about {FormatBytes(neededBytes)} of {memoryKind}, and this machine has {FormatBytes(availableBytes)} free. "
        + (tinyAlternative is null
            ? $"Close other apps or switch to the Tiny tier in {SettingsPath}."
            : $"Use the tiny model {tinyAlternative} instead: switch to the Tiny tier in {SettingsPath}.");

    /// <summary>The feature needs a higher tier than the one chosen.</summary>
    public static string NeedsHigherTier(string feature, AiModelTier required, AiModelTier current) =>
        $"{feature} needs the {TierLabel(required)} tier ({TierLimitText(required)}); the current tier is {TierLabel(current)}. "
        + $"Switch tier in {SettingsPath}.";

    /// <summary>The tier needs hardware this machine lacks (e.g. Large without a GPU).</summary>
    public static string TierNeedsHardware(AiModelTier tier, string needed, string has) =>
        $"The {TierLabel(tier)} tier needs {needed}; this machine has {has}. Switch to a lower tier in {SettingsPath}.";

    /// <summary>The fill-in-the-middle case: a chat model is installed but cannot complete code in the middle.</summary>
    public static string FimNeedsCoder(string chatModelName, string coderName, long coderBytes) =>
        $"Code completion (FIM) needs a fill-in-the-middle coder model; {chatModelName} is a chat model and can't fill code in. "
        + $"Download {coderName} ({FormatBytes(coderBytes)}) in {SettingsPath}.";

    /// <summary>The feature was cancelled.</summary>
    public static string Cancelled(string feature) => $"{feature} was cancelled.";

    /// <summary>The feature ran with a fallback instead of a model.</summary>
    public static string UsingFallback(string feature, string fallback, string recommendedName, long downloadBytes) =>
        $"{feature} is using {fallback}. For better results download {recommendedName} ({FormatBytes(downloadBytes)}) in {SettingsPath}.";

    /// <summary>An exception turned into a plain message.</summary>
    public static string Failed(string feature, Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return exception switch
        {
            OutOfMemoryException or InsufficientMemoryException =>
                $"{feature} ran out of memory. Close other apps, or use a smaller model (Tiny tier) in {SettingsPath}.",
            FileNotFoundException or DirectoryNotFoundException =>
                $"{feature} failed: a model or input file is missing ({exception.Message}). Check the model in {SettingsPath}.",
            UnauthorizedAccessException =>
                $"{feature} failed: access denied ({exception.Message}).",
            _ => $"{feature} failed: {exception.Message}"
        };
    }

    /// <summary>The tier's display label.</summary>
    public static string TierLabel(AiModelTier tier) => tier switch
    {
        AiModelTier.Standard => "Standard",
        AiModelTier.Large => "Large",
        _ => "Tiny"
    };

    /// <summary>The tier's size limit in words.</summary>
    public static string TierLimitText(AiModelTier tier) => tier switch
    {
        AiModelTier.Standard => "models up to about 4B parameters",
        AiModelTier.Large => "7B+ models, GPU recommended",
        _ => "models up to about 1.1B parameters, CPU only"
    };

    /// <summary>"1.4 GB", "470 MB", "3 MB".</summary>
    public static string FormatBytes(long bytes)
    {
        if (bytes <= 0)
        {
            return "size unknown";
        }

        const double mb = 1024d * 1024d;
        const double gb = mb * 1024d;
        return bytes >= gb
            ? (bytes / gb).ToString("0.#", CultureInfo.InvariantCulture) + " GB"
            : Math.Max(1, Math.Round(bytes / mb)).ToString("0", CultureInfo.InvariantCulture) + " MB";
    }

    /// <summary>"0.6B", "118M".</summary>
    public static string FormatParameters(long parameters) =>
        parameters >= 1_000_000_000
            ? (parameters / 1e9).ToString("0.#", CultureInfo.InvariantCulture) + "B"
            : Math.Max(1, Math.Round(parameters / 1e6)).ToString("0", CultureInfo.InvariantCulture) + "M";
}
