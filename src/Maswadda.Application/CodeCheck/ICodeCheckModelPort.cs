using System.Globalization;
using Maswadda.Application.Ports;

namespace Maswadda.Application.CodeCheck;

/// <summary>
/// Model size tier. Tiny (the default) runs on any CPU-only machine; Standard and Large are opt-in and need more memory.
/// </summary>
/// <remarks>WAVE2-MERGE: agent E1 defines the app-wide tier enum and can-run report; switch to it when the branches merge.</remarks>
public enum AiModelTier
{
    /// <summary>About 1B parameters or less (about 2.4 GB of weights at most), CPU-friendly. Default.</summary>
    Tiny = 0,

    /// <summary>About 1.5B–4B parameters; needs roughly 6–12 GB of free memory.</summary>
    Standard = 1,

    /// <summary>Above 4B parameters; needs a large GPU or lots of RAM.</summary>
    Large = 2
}

/// <summary>What the model will be used for (picks a coder or a chat model first).</summary>
public enum CodeModelPurpose
{
    /// <summary>Explain, diagnose, validate, draft goals: prefers an instruction-tuned chat model.</summary>
    Analyze = 0,

    /// <summary>Write or fix a snippet: prefers a coder model.</summary>
    WriteCode = 1
}

/// <summary>Clear "can run / can't run on this machine" report for one tier, with the fix when it can't.</summary>
public sealed record AiModelReadiness(
    AiModelTier Tier,
    bool CanRun,
    string? ModelName,
    long? ModelBytes,
    long? NeededMemoryBytes,
    long? AvailableMemoryBytes,
    int ContextTokens,
    string Device,
    string Message,
    string? Fix)
{
    /// <summary>Where the model would run (GPU, CPU or a GPU+CPU split) with needed vs available VRAM/RAM; null when unknown.</summary>
    /// <remarks>WAVE2-MERGE: agent E1's can-run report carries the same facts; map it here when it lands.</remarks>
    public ModelPlacement? Placement { get; init; }

    /// <summary>One line for the panel banner and tooltips.</summary>
    public string StatusLine
    {
        get
        {
            string head = CanRun ? "✔ Can run" : "✖ Can't run";
            string text = $"{head} · {TierLabel(Tier)}: {Message}";
            return Fix is null ? text : $"{text} Fix: {Fix}";
        }
    }

    public static AiModelReadiness Unavailable(AiModelTier tier, string message, string? fix) =>
        new(tier, false, null, null, null, null, 0, "none", message, fix);

    /// <summary>"Tiny (default, CPU)" etc.</summary>
    public static string TierLabel(AiModelTier tier) => tier switch
    {
        AiModelTier.Tiny => "Tiny tier",
        AiModelTier.Standard => "Standard tier",
        _ => "Large tier"
    };

    /// <summary>Human size like "0.95 GB" or "380 MB".</summary>
    public static string FormatBytes(long? bytes)
    {
        if (bytes is not > 0)
        {
            return "?";
        }

        double gb = bytes.Value / (1024.0 * 1024 * 1024);
        return gb >= 1
            ? gb.ToString("0.0#", CultureInfo.InvariantCulture) + " GB"
            : (bytes.Value / (1024.0 * 1024)).ToString("0", CultureInfo.InvariantCulture) + " MB";
    }
}

/// <summary>A prompt for <see cref="ICodeCheckModelPort"/>.</summary>
public sealed record CodeModelRequest(
    AiModelTier Tier,
    CodeModelPurpose Purpose,
    string SystemPrompt,
    string UserPrompt,
    int MaxTokens = 640,
    float Temperature = 0.1f);

/// <summary>The model's reply and which model produced it.</summary>
public sealed record CodeModelReply(string Text, string ModelName, AiModelTier Tier, double TokensPerSecond);

/// <summary>
/// Local code-model port for the Checker: a tier-aware can-run check and a single chat-style generation call. The Idrak
/// adapter picks the smallest installed model of the tier; a NoOp fallback reports "can't run" with the fix.
/// </summary>
/// <remarks>
/// WAVE2-MERGE: agent E1 is rebuilding the shared Idrak adapter base (tiny-model policy, device choice, leases, can-run
/// report). When it lands, implement this port on top of it (or replace it with E1's port) instead of the standalone
/// adapter in Maswadda.Ai.Idrak/IdrakCodeCheckModel.cs.
/// </remarks>
public interface ICodeCheckModelPort
{
    /// <summary>Can <paramref name="tier"/> run on this machine for <paramref name="purpose"/>? Cheap; no model is loaded.</summary>
    AiModelReadiness CheckReadiness(AiModelTier tier, CodeModelPurpose purpose = CodeModelPurpose.Analyze);

    /// <summary>Runs one system + user prompt on the tier's model. Fails (never throws) when the tier can't run.</summary>
    Task<AiResult<CodeModelReply>> GenerateAsync(CodeModelRequest request, CancellationToken ct = default);
}
