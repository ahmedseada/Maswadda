using System.Globalization;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;

namespace Maswadda.Application.CodeCheck;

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
            string text = $"{head}: {Message}";
            return Fix is null ? text : $"{text} Fix: {Fix}";
        }
    }

    public static AiModelReadiness Unavailable(AiModelTier tier, string message, string? fix) =>
        new(tier, false, null, null, null, null, 0, "none", message, fix);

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

/// <summary>A prompt for <see cref="ICodeCheckModelPort"/>; with Think the model reasons before it answers, inside MaxTokens.</summary>
public sealed record CodeModelRequest(
    AiModelTier Tier,
    CodeModelPurpose Purpose,
    string SystemPrompt,
    string UserPrompt,
    int MaxTokens = 640,
    float Temperature = 0.1f,
    bool Think = false)
{
    /// <summary>Gets the reasoning and the text so far while they are written.</summary>
    public IProgress<string>? Preview { get; init; }

    /// <summary>The installed model to use this time; null for the one from Settings.</summary>
    public string? ModelPath { get; init; }
}

/// <summary>The model's reply and which model produced it.</summary>
public sealed record CodeModelReply(string Text, string ModelName, AiModelTier Tier, double TokensPerSecond);

/// <summary>
/// Local code-model port for the Checker: a tier-aware can-run check and a single chat-style generation call. The Idrak
/// adapter picks the smallest installed model of the tier; a NoOp fallback reports "can't run" with the fix.
/// </summary>
/// <remarks>
/// The tier is the app-wide <see cref="AiModelTier"/>; the Idrak adapter (Maswadda.Ai.Idrak/IdrakCodeCheckModel.cs) sits on
/// E1's adapter base and answers with its tier policy (<c>AiTierLimits</c>, the Settings tier as the opt-in ceiling), machine
/// fit and <c>AiGuidance</c> wording.
/// </remarks>
public interface ICodeCheckModelPort
{
    /// <summary>Can <paramref name="tier"/> run on this machine for <paramref name="purpose"/>? Cheap; no model is loaded.</summary>
    AiModelReadiness CheckReadiness(AiModelTier tier, CodeModelPurpose purpose = CodeModelPurpose.Analyze);

    /// <summary>Runs one system + user prompt on the tier's model. Fails (never throws) when the tier can't run.</summary>
    Task<AiResult<CodeModelReply>> GenerateAsync(CodeModelRequest request, CancellationToken ct = default);
}
