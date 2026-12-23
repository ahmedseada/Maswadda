using Maswadda.Application.Models;

namespace Maswadda.Application.Ai;

/// <summary>The size limits of one model tier.</summary>
/// <param name="MaxDecoderParameters">Largest chat/coder model (parameters).</param>
/// <param name="MaxDecoderDiskBytes">Largest chat/coder weights on disk when the parameter count is unknown.</param>
/// <param name="MaxEncoderParameters">Largest embedding encoder (parameters).</param>
/// <param name="MaxWhisperWidth">Largest Whisper d_model (tiny 384, base 512, small 768, medium 1024, large 1280).</param>
/// <param name="MaxOtherBytes">Largest weights of any other model (TTS, CRNN, detectors).</param>
/// <param name="ContextLength">Tokens each generation may use (prompt and reply).</param>
public sealed record TierLimits(
    long MaxDecoderParameters,
    long MaxDecoderDiskBytes,
    long MaxEncoderParameters,
    int MaxWhisperWidth,
    long MaxOtherBytes,
    int ContextLength);

/// <summary>
/// The one definition of the model size rule, per tier: Tiny (the default; about 1.1B parameters or less, CPU),
/// Standard (about 1.5B-4B) and Large (7B+, GPU recommended). The AI layer's tier policy, the model-fit advisor, the
/// download size check and the readiness messages all read these numbers.
/// </summary>
public static class AiTierLimits
{
    /// <summary>The Tiny tier's decoder limit.</summary>
    public const long TinyMaxDecoderParameters = 1_100_000_000;

    /// <summary>The Tiny tier's decoder weights on disk (about a 1.1B model in bfloat16).</summary>
    public const long TinyMaxDecoderDiskBytes = 2_400L * 1024 * 1024;

    public static TierLimits Tiny { get; } = new(TinyMaxDecoderParameters, TinyMaxDecoderDiskBytes, 350_000_000, 512, 600L << 20, 2048);

    public static TierLimits Standard { get; } = new(4_500_000_000, 10L << 30, 1_200_000_000, 768, 2L << 30, 2048);

    public static TierLimits Large { get; } = new(long.MaxValue, long.MaxValue, long.MaxValue, int.MaxValue, long.MaxValue, 4096);

    public static TierLimits For(AiModelTier tier) => tier switch
    {
        AiModelTier.Standard => Standard,
        AiModelTier.Large => Large,
        _ => Tiny
    };
}
