namespace Maswadda.Application.AgenticCode;

/// <summary>Makes the workers of the Agentic Code card that are a model on this computer.</summary>
public interface ICodeModelWorkers
{
    /// <param name="modelPath">An installed model the user chose.</param>
    /// <param name="name">What it is called in the list.</param>
    ICodeWorker Create(string modelPath, string name);
}

/// <summary>
/// How models did in our small test of coding jobs: three jobs in a small C# project (fix a bug, add a method with tests, write
/// tests), some of them twice. The conditions and the test computer are in docs/MASWADDA-AI-FEATURES.md (C12).
/// </summary>
public static class CodeModelTrials
{
    public const string NotTested = "not tested";

    // Exactly the models that ran, with their weight format: another size or format is another model.
    private static readonly Dictionary<string, string> Results = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Qwen3-1.7B"] = "solved 0 of 6 test jobs",
        ["Qwen2.5-Coder-7B-Instruct-Q4_K_M"] = "solved 1 of 6 test jobs",
        ["Qwen3-8B-Q4_K_M"] = "solved 1 of 3 test jobs, and 2 of 6 without thinking",
        ["Qwen3.5-35B-A3B-Q4_K_M"] = "solved 1 of 1 test job, without thinking"
    };

    /// <summary>For example "solved 1 of 6 test jobs", or <see cref="NotTested"/>.</summary>
    public static string Of(string model) => Results.GetValueOrDefault(model ?? string.Empty, NotTested);
}
