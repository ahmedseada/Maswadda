using System.Diagnostics;
using Maswadda.Ai.Idrak;
using Maswadda.Application.Ai;
using Maswadda.Application.CodeCheck;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Infrastructure;
using Maswadda.Infrastructure.Configuration;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.CodeCheck;

/// <summary>Opt-in (MASWADDA_REAL_MODELS_DIR): how often Validate is right with a real chat model, on code that crashes and on the same code fixed.</summary>
[Trait("Category", "RealModels")]
public sealed class RealModelValidateTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"MaswaddaRealValidate_{Guid.NewGuid():N}");

    private static readonly (string Name, string Criterion, string Crashes, string Fixed)[] Cases =
    [
        ("average", "An empty list gives 0 and does not crash",
            "public static int Average(List<int> values)\n{\n    int sum = 0;\n    foreach (int v in values) sum += v;\n    return sum / values.Count;\n}",
            "public static int Average(List<int> values)\n{\n    if (values.Count == 0) return 0;\n    int sum = 0;\n    foreach (int v in values) sum += v;\n    return sum / values.Count;\n}"),
        ("null name", "A customer without a name gives an empty string and does not crash",
            "public static string Label(Customer customer)\n{\n    return customer.Name.ToUpper();\n}",
            "public static string Label(Customer customer)\n{\n    return customer.Name?.ToUpper() ?? \"\";\n}"),
        ("last item", "Returns the last item of the array",
            "public static int Last(int[] items)\n{\n    return items[items.Length];\n}",
            "public static int Last(int[] items)\n{\n    return items[items.Length - 1];\n}"),
        ("parse", "Text that is not a number gives 0 and does not crash",
            "public static int ReadAge(string text)\n{\n    return int.Parse(text);\n}",
            "public static int ReadAge(string text)\n{\n    return int.TryParse(text, out int age) ? age : 0;\n}"),
        ("lookup", "An unknown code gives \"unknown\" and does not crash",
            "public static string Country(Dictionary<string, string> names, string code)\n{\n    return names[code];\n}",
            "public static string Country(Dictionary<string, string> names, string code)\n{\n    return names.TryGetValue(code, out string? name) ? name : \"unknown\";\n}")
    ];

    [Theory]
    [InlineData("Qwen3-0.6B")]
    [InlineData("Qwen3-1.7B")]
    [InlineData("Qwen3-4B")]
    public async Task Validate_OnCrashingAndFixedCode(string modelName)
    {
        if (Environment.GetEnvironmentVariable("MASWADDA_REAL_MODELS_DIR") is not { Length: > 0 } models)
        {
            return;
        }

        var services = new ServiceCollection();
        services.AddMaswaddaInfrastructure(new MaswaddaStorageOptions { DataDirectory = Path.Combine(_root, "Data") });
        services.AddMaswaddaIdrakAi();
        await using ServiceProvider sp = services.BuildServiceProvider();
        await sp.InitializeMaswaddaStorageAsync();
        ISettingsService settings = sp.GetRequiredService<ISettingsService>();
        await settings.SaveAsync(AppSettings.Default with { EnableAiFeatures = true, IdrakModelsDirectory = models });
        DiscoveredIdrakModel? model = sp.GetRequiredService<IdrakModelLocator>().Resolve(AiModelSlot.Chat).Candidates
            .FirstOrDefault(m => m.Path.Contains(modelName, StringComparison.OrdinalIgnoreCase));
        if (model is null)
        {
            output.WriteLine($"{modelName} is not installed.");
            return;
        }

        await settings.SaveAsync(ModelSlotBindings.With(settings.Current, nameof(AiModelSlot.Chat), model.Path));
        var checker = new CodeTaskChecker(sp.GetRequiredService<ICodeCheckModelPort>());
        int caught = 0, passed = 0;
        var watch = Stopwatch.StartNew();
        foreach ((string name, string criterion, string crashes, string right) in Cases)
        {
            foreach ((string code, bool good) in new[] { (crashes, false), (right, true) })
            {
                var packet = new CodeTaskPacket { Goal = criterion, AcceptanceCriteria = [criterion], Snippets = [new CodeSnippet(code, "csharp")] };
                AiResult<CheckerResult> result = await checker.RunAsync(packet, CheckerMode.Validate, AiModelTier.Tiny);
                Assert.True(result.IsSuccess, result.Message);
                CheckVerdict? verdict = result.Value!.Verdict;
                caught += !good && verdict == CheckVerdict.NotSatisfied ? 1 : 0;
                passed += good && verdict == CheckVerdict.Satisfied ? 1 : 0;
                output.WriteLine($"{name} {(good ? "fixed" : "crashes")}: {verdict} | {result.Value.RawModelOutput?.ReplaceLineEndings(" / ")}");
            }
        }

        output.WriteLine($"{modelName}: crashing code failed {caught} of {Cases.Length}, fixed code passed {passed} of {Cases.Length}, {watch.Elapsed.TotalSeconds:0} s");
        if (modelName != "Qwen3-0.6B")
        {
            Assert.True(caught >= 4 && passed >= 4, $"caught {caught}, passed {passed}");
        }
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }
}
