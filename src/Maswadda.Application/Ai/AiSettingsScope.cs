using Maswadda.Application.Models;

namespace Maswadda.Application.Ai;

/// <summary>
/// Which settings decide the installed models, the device they run on and what each AI feature can do. Reading that again
/// takes seconds on a machine with big models, so a change of any other setting (theme, toolbar) must not start it.
/// </summary>
public static class AiSettingsScope
{
    /// <summary>True when nothing that AI depends on differs between the two.</summary>
    public static bool Same(AppSettings a, AppSettings b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        return Of(a).Equals(Of(b)) && Enum.GetValues<AiFeatureToggle>().All(t => AiFeatureCatalog.IsToggleOn(t, a) == AiFeatureCatalog.IsToggleOn(t, b));
    }

    private static object Of(AppSettings s) => new
    {
        s.EnableAiFeatures,
        s.IdrakModelsDirectory,
        s.LinkedModelFolders,
        s.AiDevice,
        s.AiSlotDevices,
        s.AiSlotModels,
        s.AiMaxCpuThreads,
        s.HeavyModelIdleMinutes,
        s.PreferredIdrakDevice,
        s.TextModelDevice,
        s.VisionModelDevice,
        s.SpeechModelDevice,
        s.EmbeddingModelDevice,
        s.EcoModeEnabled,
        s.EcoMaxCpuThreads,
        s.EcoMaxMemoryMegabytes
    };
}
