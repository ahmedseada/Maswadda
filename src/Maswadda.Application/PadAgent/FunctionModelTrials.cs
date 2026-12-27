namespace Maswadda.Application.PadAgent;

/// <summary>
/// How models did in our test of 223 requests to call functions, 67 of them Arabic. The test computer and the conditions are in
/// docs/MASWADDA-AI-FEATURES.md (R5).
/// </summary>
public static class FunctionModelTrials
{
    public const string NotTested = "not tested";

    /// <summary>For a tooltip.</summary>
    public const string Conditions =
        "The function test: 223 requests with 21 functions, nine of them the pad agent's, asked once without reasoning on 26 December 2026. Test computer: laptop with an "
        + "i7-13620H, an RTX 5050 with 8 GB, and 24 GB RAM. Your own requests may go worse.";

    private const string Trained = "193 of 223 function tests right; weaker at editing a card's text (11 of 20, Qwen3-8B 19)";

    // Exactly the models that ran: another size or weight format is another model. The trained one goes by the name of its folder.
    private static readonly Dictionary<string, string> Results = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Maswadda Functions 1.7B"] = Trained,
        ["function-model-1.7b"] = Trained,
        ["Qwen3-8B-Q4_K_M"] = "170 of 223 function tests right",
        ["Qwen/Qwen3-1.7B"] = "114 of 223 function tests right",
        ["Qwen/Qwen3-0.6B"] = "78 of 223 function tests right"
    };

    /// <summary>For example "170 of 223 function tests right", or <see cref="NotTested"/>.</summary>
    public static string Of(string? model) => Results.GetValueOrDefault(model ?? string.Empty, NotTested);
}
