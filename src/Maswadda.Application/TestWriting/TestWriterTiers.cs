using Maswadda.Application.CodeCheck;
using Maswadda.Application.Models;

namespace Maswadda.Application.TestWriting;

/// <summary>
/// The test writer's model tiers: Large (a 7B instruct coder) by default, Standard and Tiny allowed with an honest
/// quality warning. Hardware needs are stated per tier; the live can-run report comes from the model port.
/// </summary>
public static class TestWriterTiers
{
    public const AiModelTier Default = AiModelTier.Large;

    /// <summary>Tiers offered, best first.</summary>
    public static IReadOnlyList<AiModelTier> Offered { get; } = [AiModelTier.Large, AiModelTier.Standard, AiModelTier.Tiny];

    public static string Label(AiModelTier tier) => tier switch
    {
        AiModelTier.Large => "Large (default for tests)",
        AiModelTier.Standard => "Standard (lower quality)",
        _ => "Tiny (lowest quality)"
    };

    public static string Hardware(AiModelTier tier) => tier switch
    {
        AiModelTier.Large => "About 7B parameters, e.g. Qwen2.5-Coder-7B-Instruct (~4.4 GB as Q4). All on a GPU needs ~6 GB of VRAM; with less VRAM Idrak splits the layers between GPU and CPU; CPU only needs ~6–16 GB of free RAM and is slow. " + LargeFirstLoadNote,
        AiModelTier.Standard => "About 1.5B–4B parameters, e.g. Qwen3-1.7B (~3.9 GB): ~8 GB of free RAM or a GPU.",
        _ => "About 1B parameters or less, e.g. Qwen2.5-Coder-0.5B: any CPU, ~2–3 GB of free RAM."
    };

    /// <summary>Loading a 7B model is slow the first time; later steps reuse the loaded model.</summary>
    public const string LargeFirstLoadNote = "The first model call loads it, which takes about 1–2 minutes; later steps reuse the loaded model.";

    /// <summary>The honest quality note for a tier below Large (null for Large).</summary>
    public static string? QualityWarning(AiModelTier tier) => tier switch
    {
        AiModelTier.Large => null,
        AiModelTier.Standard => "Quality warning: Standard models (~1.7B) write simpler tests that often need a fix iteration or two. Check every diff; prefer Large when this machine can run it.",
        _ => "Quality warning: Tiny models (≤1B) often write tests that do not compile or check the wrong thing. Expect fix iterations, review every diff, and treat the verdict with care; use Large when you can."
    };

    /// <summary>One block for the panel: the can-run line, the placement (VRAM/RAM, GPU+CPU split) and the quality note.</summary>
    public static string Describe(AiModelTier tier, AiModelReadiness? readiness)
    {
        var lines = new List<string>
        {
            readiness?.StatusLine ?? "No local AI is set up: the plan comes from the task's criteria, and you or Claude Code write the tests.",
        };
        if (readiness?.Placement is { } placement)
        {
            lines.Add(placement.Summary);
        }
        else if (readiness is { CanRun: true, NeededMemoryBytes: long needed })
        {
            lines.Add($"Needs ~{AiModelReadiness.FormatBytes(needed)} of RAM" + (readiness.AvailableMemoryBytes is long free ? $", {AiModelReadiness.FormatBytes(free)} free." : "."));
        }

        lines.Add("Tier needs: " + Hardware(tier));
        if (QualityWarning(tier) is { } warning)
        {
            lines.Add(warning);
        }

        return string.Join(Environment.NewLine, lines);
    }
}
