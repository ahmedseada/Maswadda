using Maswadda.Application.Ports;

namespace Maswadda.Application.Services.Extras;

/// <summary>The caps eco mode puts on the AI runtime (S-F2).</summary>
/// <param name="CpuThreads">AI worker threads (0 = the runtime's own default).</param>
/// <param name="MemoryLimitBytes">AI memory cap, or null for none.</param>
/// <param name="DeferBackgroundWork">Whether background enrichment and indexing should wait.</param>
public sealed record EcoModeCaps(int CpuThreads, long? MemoryLimitBytes, bool DeferBackgroundWork);

/// <summary>
/// Eco mode as arithmetic (S-F2): from the options, the machine and the power source to thread and memory caps. Pure,
/// so the Settings page preview and the runtime agree.
/// </summary>
public static class EcoModePolicy
{
    /// <summary>The largest default memory cap.</summary>
    public const long DefaultMemoryCapBytes = 2L * 1024 * 1024 * 1024;

    /// <summary>The caps for <paramref name="options"/> on a machine of <paramref name="logicalCores"/> cores and <paramref name="physicalMemoryBytes"/>.</summary>
    public static EcoModeCaps Compute(EcoModeOptions options, int logicalCores, long physicalMemoryBytes, bool onBattery)
    {
        ArgumentNullException.ThrowIfNull(options);
        int cores = Math.Max(1, logicalCores);
        bool defer = options.PauseBackgroundAiOnBattery && onBattery;

        if (!options.Enabled)
        {
            return new EcoModeCaps(0, null, defer);
        }

        int threads = options.MaxCpuThreads is { } asked && asked > 0
            ? Math.Min(asked, cores)
            : Math.Max(1, onBattery ? cores / 4 : cores / 2);

        long? memory = options.MaxMemoryMegabytes is { } megabytes && megabytes > 0
            ? megabytes * 1024L * 1024L
            : physicalMemoryBytes > 0 ? Math.Min(DefaultMemoryCapBytes, physicalMemoryBytes / 4) : DefaultMemoryCapBytes;

        return new EcoModeCaps(threads, memory, defer);
    }

    /// <summary>The status-bar tooltip for <paramref name="caps"/>.</summary>
    public static string Describe(EcoModeOptions options, EcoModeCaps caps, bool onBattery)
    {
        string power = onBattery ? "On battery" : "On mains power";
        if (!options.Enabled)
        {
            return caps.DeferBackgroundWork
                ? $"{power}: background AI paused until mains power returns"
                : $"Eco mode off ({power.ToLowerInvariant()})";
        }

        string memory = caps.MemoryLimitBytes is { } bytes ? ModelFitRules.FormatBytes(bytes) : "no limit";
        string background = caps.DeferBackgroundWork ? "; background AI paused" : string.Empty;
        return $"Eco mode: {caps.CpuThreads} AI thread{(caps.CpuThreads == 1 ? "" : "s")}, memory cap {memory} ({power.ToLowerInvariant()}){background}";
    }
}
