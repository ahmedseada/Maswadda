using Maswadda.Application.Ai;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Services.Extras;

namespace Maswadda.Application.Mcp.Import;

/// <summary>The size limits of the model tier the user chose (Tiny by default; Standard and Large are an explicit opt-in).</summary>
public interface IModelTierPolicy
{
    string TierName { get; }

    /// <summary>Largest parameter count allowed (null: no limit).</summary>
    long? MaxParameters { get; }

    /// <summary>Largest download allowed in bytes (null: no limit).</summary>
    long? MaxDownloadBytes { get; }
}

/// <summary>
/// The download limits of the model tier chosen in Settings › AI &amp; Models (Tiny by default; Standard and Large are
/// opt-in), from <see cref="AiTierLimits"/>, the one size rule the AI layer's tier policy and readiness checks also use.
/// </summary>
public class AiTierModelPolicy : IModelTierPolicy
{
    private readonly Func<AiModelTier> _tier;

    public AiTierModelPolicy(ISettingsService settings)
        : this(TierOf(settings))
    {
    }

    protected AiTierModelPolicy(Func<AiModelTier> tier)
    {
        _tier = tier ?? throw new ArgumentNullException(nameof(tier));
    }

    public string TierName => AiGuidance.TierLabel(_tier());

    public long? MaxParameters => Limit(AiTierLimits.For(_tier()).MaxDecoderParameters);

    public long? MaxDownloadBytes => Limit(AiTierLimits.For(_tier()).MaxDecoderDiskBytes);

    private static long? Limit(long value) => value == long.MaxValue ? null : value;

    private static Func<AiModelTier> TierOf(ISettingsService settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return () => settings.Current.ModelTier;
    }
}

/// <summary>The Tiny tier whatever the setting (for callers without settings, and tests).</summary>
public sealed class TinyModelTierPolicy : AiTierModelPolicy
{
    public TinyModelTierPolicy()
        : base(() => AiModelTier.Tiny)
    {
    }
}

/// <summary>Whether a model may be downloaded under the tier, its size, and how well it fits this machine.</summary>
public sealed record ModelDownloadVerdict(bool Allowed, string SizeText, string Reason, string? HardwareWarning);

/// <summary>
/// Checks a model against the tier before any download (the download itself happens only on an explicit click), and
/// judges whether it fits this PC's memory with agent G's <see cref="ModelFitRules"/> (weights + cache + overhead).
/// </summary>
public static class ModelDownloadGate
{
    private const int ContextTokens = 2048;

    public static ModelDownloadVerdict Evaluate(ModelDownloadCandidate model, IModelTierPolicy tier, long? memoryBytes)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(tier);
        string size = string.Join(" · ", new[]
        {
            model.ParameterCount is { } p ? $"{ImportParsers.FormatParameters(p)} parameters" : null,
            model.DownloadBytes is { } b ? $"{ImportParsers.FormatBytes(b)} download" : null,
            model.Format
        }.Where(s => s is not null));

        string? warning = null;
        if (model.DownloadBytes is { } bytes && memoryBytes is { } memory && memory > 0)
        {
            var fit = ModelFitRules.Judge(model.RepoId, string.Empty, "download",
                new ModelSizeFacts(bytes, model.ParameterCount, null, null, null, null),
                new DeviceMemoryBudget("this PC", memory, IsGpu: false),
                ContextTokens);
            if (fit.Verdict == Ports.ModelFitVerdict.TooBig)
            {
                warning = $"{fit.Reason} It will likely not run here.";
            }
            else if (fit.EstimatedBytes > fit.BudgetBytes * 0.75)
            {
                warning = $"Needs about {ModelFitRules.FormatBytes(fit.EstimatedBytes)} of the {ModelFitRules.FormatBytes(fit.BudgetBytes)} this PC can spare; other apps may slow down.";
            }
        }

        if (model.ParameterCount is null && model.DownloadBytes is null)
        {
            return new ModelDownloadVerdict(false, "size unknown", $"Maswadda cannot tell this model's size, so the {tier.TierName} tier gate refuses it.", warning);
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
