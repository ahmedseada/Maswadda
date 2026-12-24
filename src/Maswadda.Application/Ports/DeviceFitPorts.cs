namespace Maswadda.Application.Ports;

// Model-free device-fit features for the Settings page (idrak-capabilities.md Part 2, group F).
// WAVE2-MERGE: UI surfaces (no UI is wired yet), all on B2's Settings page:
//   ▸ Models: a verdict chip per model (Reason as tooltip) -> IModelFitAdvisorPort, also in the
//     model download dialog; ▸ Performance: eco mode settings -> IEcoModePort.Apply (at startup and on change) and a
//     status-bar leaf icon bound to Current / StatusChanged; ▸ Diagnostics: the AI Doctor page -> IAiDoctorPort.
//   E: background AI (batch enrichment, indexing) checks IEcoModePort.ShouldDeferBackgroundWork.

/// <summary>A model's fit on this machine (S-F1).</summary>
/// <param name="Name">Display name.</param>
/// <param name="Path">Folder or .gguf file.</param>
/// <param name="Role">Detected role (Chat, Whisper …).</param>
/// <param name="ParameterCount">Weights, when the header says.</param>
/// <param name="WeightBytes">Weight bytes as stored (quantized models stay packed).</param>
/// <param name="KeyValueCacheBytes">The attention cache at <see cref="ContextTokens"/> (0 for non-decoder models).</param>
/// <param name="EstimatedBytes">Weights + cache + runtime overhead.</param>
/// <param name="BudgetBytes">The memory this device offers AI work.</param>
/// <param name="ContextTokens">The context the estimate is for.</param>
/// <param name="DeviceName">The device the estimate is for.</param>
/// <param name="Verdict">How Idrak would load it.</param>
/// <param name="Reason">One sentence a user can read.</param>
public sealed record ModelFitAssessment(
    string Name,
    string Path,
    string Role,
    long? ParameterCount,
    long WeightBytes,
    long KeyValueCacheBytes,
    long EstimatedBytes,
    long BudgetBytes,
    int ContextTokens,
    string DeviceName,
    MachineFitVerdict Verdict,
    string Reason);

/// <summary>"Will it run here?" model-fit advisor (S-F1): a verdict before a model is downloaded or loaded.</summary>
public interface IModelFitAdvisorPort
{
    /// <summary>Every installed model, assessed for the preferred device at <paramref name="contextTokens"/>.</summary>
    Task<AiResult<IReadOnlyList<ModelFitAssessment>>> AssessInstalledAsync(int contextTokens = 4096, CancellationToken ct = default);

    /// <summary>One model folder or .gguf file (reads headers only; nothing is loaded).</summary>
    Task<AiResult<ModelFitAssessment>> AssessAsync(string modelPath, int contextTokens = 4096, CancellationToken ct = default);
}

/// <summary>Eco mode settings (S-F2). The Settings page (Performance) persists them and calls <see cref="IEcoModePort.Apply"/>.</summary>
/// <param name="Enabled">Cap AI threads and memory so the canvas stays smooth.</param>
/// <param name="PauseBackgroundAiOnBattery">Defer background enrichment and indexing while on battery.</param>
/// <param name="MaxCpuThreads">Thread cap; null for half the logical cores (a quarter on battery).</param>
/// <param name="MaxMemoryMegabytes">AI memory cap; null for a quarter of physical memory, at most 2 GB.</param>
public sealed record EcoModeOptions(
    bool Enabled = false,
    bool PauseBackgroundAiOnBattery = true,
    int? MaxCpuThreads = null,
    int? MaxMemoryMegabytes = null);

/// <summary>What eco mode is doing now (S-F2), for the status-bar leaf icon and its tooltip.</summary>
public sealed record EcoModeStatus(
    bool Enabled,
    bool OnBattery,
    int CpuThreads,
    long? MemoryLimitBytes,
    bool BackgroundAiDeferred,
    string Summary);

/// <summary>Eco mode: CPU/RAM caps and battery-aware AI (S-F2).</summary>
public interface IEcoModePort
{
    EcoModeStatus Current { get; }

    /// <summary>Whether background AI work (batch enrichment, indexing) should wait: eco mode's battery rule is in effect.</summary>
    bool ShouldDeferBackgroundWork { get; }

    /// <summary>Applies <paramref name="options"/> to the AI runtime (thread and memory caps) and returns the new status.</summary>
    EcoModeStatus Apply(EcoModeOptions options);

    /// <summary>Hands memory the AI runtime keeps cached back to the system.</summary>
    void ReleaseCachedMemory();

    /// <summary>Raised when the status changes (options applied, or the machine moved between mains and battery).</summary>
    event Action<EcoModeStatus>? StatusChanged;
}

/// <summary>A doctor check's outcome (S-F3).</summary>
public enum DoctorCheckStatus
{
    Ok = 0,
    Info = 1,
    Warning = 2,
    Problem = 3
}

/// <summary>One line of the AI Doctor page (S-F3).</summary>
/// <param name="Area">Group heading: Devices, Models, Files, Storage, Self-test.</param>
/// <param name="Name">What was checked.</param>
/// <param name="Status">Ok / info / warning / problem.</param>
/// <param name="Detail">What was found.</param>
/// <param name="Fix">What to do about it, when something is wrong.</param>
public sealed record DoctorCheck(string Area, string Name, DoctorCheckStatus Status, string Detail, string? Fix = null);

/// <summary>The AI Doctor report (S-F3).</summary>
public sealed record AiDoctorReport(DateTimeOffset CreatedAt, TimeSpan Duration, IReadOnlyList<DoctorCheck> Checks)
{
    public int Problems => Checks.Count(c => c.Status == DoctorCheckStatus.Problem);

    public int Warnings => Checks.Count(c => c.Status == DoctorCheckStatus.Warning);

    public string Summary =>
        Problems > 0 ? $"{Problems} problem{(Problems == 1 ? "" : "s")}, {Warnings} warning{(Warnings == 1 ? "" : "s")}"
        : Warnings > 0 ? $"Works, with {Warnings} warning{(Warnings == 1 ? "" : "s")}"
        : "Everything works";
}

/// <summary>AI Doctor (S-F3): what works on this PC and what to fix.</summary>
public interface IAiDoctorPort
{
    /// <summary>Runs every check; <paramref name="includeSelfTest"/> adds a short compute self-test on each available device.</summary>
    Task<AiResult<AiDoctorReport>> RunAsync(bool includeSelfTest = true, CancellationToken ct = default);
}
