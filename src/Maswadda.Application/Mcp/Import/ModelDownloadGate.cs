namespace Maswadda.Application.Mcp.Import;

/// <summary>The size limits of the model tier the user chose (tiny by default; larger tiers are an explicit opt-in).</summary>
public interface IModelTierPolicy
{
    string TierName { get; }

    /// <summary>Largest parameter count allowed (null: no limit).</summary>
    long? MaxParameters { get; }

    /// <summary>Largest download allowed in bytes (null: no limit).</summary>
    long? MaxDownloadBytes { get; }
}

/// <summary>
/// The Tiny tier (the default): CPU-friendly models of at most about 1.1 B parameters.
/// WAVE2-MERGE: E1 adds the model tier setting and policy (Tiny default / Standard / Large); register E1's policy as
/// <see cref="IModelTierPolicy"/> (or adapt it) and delete this default so the importer's gate follows the chosen tier.
/// </summary>
public sealed class TinyModelTierPolicy : IModelTierPolicy
{
    public string TierName => "Tiny";

    public long? MaxParameters => 1_100_000_000;

    public long? MaxDownloadBytes => 2_500L * 1024 * 1024;
}

/// <summary>Whether a model may be downloaded under the tier, its size, and how well it fits this machine.</summary>
public sealed record ModelDownloadVerdict(bool Allowed, string SizeText, string Reason, string? HardwareWarning);

/// <summary>Checks a model against the tier before any download; the download itself happens only on an explicit click.</summary>
public static class ModelDownloadGate
{
    /// <summary>Runtime memory is about the weights plus caches and buffers.</summary>
    private const double RuntimeOverhead = 1.3;

    public static ModelDownloadVerdict Evaluate(ModelDownloadCandidate model, IModelTierPolicy tier, long? availableMemoryBytes)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(tier);
        string size = string.Join(" · ", new[]
        {
            model.ParameterCount is { } p ? $"{ImportParsers.FormatParameters(p)} parameters" : null,
            model.DownloadBytes is { } b ? $"{ImportParsers.FormatBytes(b)} download" : null,
            model.Format
        }.Where(s => s is not null));
        if (size.Length == 0)
        {
            size = "size unknown";
        }

        string? warning = null;
        if (model.DownloadBytes is { } bytes && availableMemoryBytes is { } memory && memory > 0)
        {
            double needed = bytes * RuntimeOverhead;
            if (needed > memory)
            {
                warning = $"Needs about {ImportParsers.FormatBytes((long)needed)} of memory to run; this PC has {ImportParsers.FormatBytes(memory)} available. It will likely not run here.";
            }
            else if (needed > memory * 0.6)
            {
                warning = $"Uses about {ImportParsers.FormatBytes((long)needed)} of the {ImportParsers.FormatBytes(memory)} available memory; other apps may slow down.";
            }
        }

        if (model.ParameterCount is null && model.DownloadBytes is null)
        {
            return new ModelDownloadVerdict(false, size, $"Maswadda cannot tell this model's size, so the {tier.TierName} tier gate refuses it.", warning);
        }

        if (tier.MaxParameters is { } maxParams && model.ParameterCount is { } count && count > maxParams)
        {
            return new ModelDownloadVerdict(false, size,
                $"{ImportParsers.FormatParameters(count)} parameters is over the {tier.TierName} tier's {ImportParsers.FormatParameters(maxParams)} limit. Choose a larger model tier in Settings to allow it.",
                warning);
        }

        if (tier.MaxDownloadBytes is { } maxBytes && model.DownloadBytes is { } download && download > maxBytes)
        {
            return new ModelDownloadVerdict(false, size,
                $"{ImportParsers.FormatBytes(download)} is over the {tier.TierName} tier's {ImportParsers.FormatBytes(maxBytes)} download limit. Choose a larger model tier in Settings to allow it.",
                warning);
        }

        return new ModelDownloadVerdict(true, size, $"Fits the {tier.TierName} tier. Nothing is downloaded until you click Download.", warning);
    }
}
