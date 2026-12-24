using System.Globalization;

namespace Maswadda.Application.Ai;

/// <summary>
/// The user-facing wording of every AI availability message: what is wrong, what this machine has against what is
/// needed, and the fix (turn AI on, download a named model, or choose another). Every AI port and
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
            InsufficientMemoryException =>                                  // Idrak's refusal: what the model needs and what is free
                $"{feature} can't run now: {exception.Message}",
            OutOfMemoryException =>
                $"{feature} ran out of memory. Close other apps, or choose a smaller model in {SettingsPath}.",
            FileNotFoundException or DirectoryNotFoundException =>
                $"{feature} failed: a model or input file is missing ({exception.Message}). Check the model in {SettingsPath}.",
            UnauthorizedAccessException =>
                $"{feature} failed: access denied ({exception.Message}).",
            _ => $"{feature} failed: {exception.Message}"
        };
    }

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
