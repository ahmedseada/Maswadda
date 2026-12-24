using System.Diagnostics;
using Maswadda.Ai.Idrak;
using Maswadda.Application.Ai;
using Maswadda.Application.Documents;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Infrastructure;
using Maswadda.Infrastructure.Configuration;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.AskText;

/// <summary>Opt-in (MASWADDA_REAL_MODELS_DIR): how often a real chat model answers right from a long text, and cites the right place.</summary>
[Trait("Category", "RealModels")]
public sealed class RealModelAskTextTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"MaswaddaRealAsk_{Guid.NewGuid():N}");

    private sealed record Case(string Question, string Answer, string Place);

    [Theory]
    [InlineData("Qwen3-0.6B")]
    [InlineData("Qwen3-1.7B")]
    [InlineData("Qwen3-4B")]
    public async Task AskAPdf(string modelName)
    {
        PdfText contract = await ReadContractAsync();

        // The two pages Idrak read from the PDF, between made-up pages about other things.
        string[] others =
        [
            "The kitchen has an oven, a fridge and a dishwasher. The tenant cleans the filter every three months.",
            "Pets are allowed when the neighbours agree. A dog stays on the lead in the garden. The fee for a second key is 25 EUR.",
            "The landlord repairs the heating. The tenant reports a leak within 24 hours by phone to Omar Hadad.",
            "Smoking is not allowed inside. Bicycles are kept in the cellar, room 14.",
            "يدفع المستأجر فاتورة الكهرباء كل شهر. رقم موقف السيارة هو 38 في الطابق السفلي."
        ];
        List<LongTextPart> parts = [.. others.Select((t, i) => new LongTextPart($"page {i + 1}", t)), .. contract.Pages.Select(p => new LongTextPart($"page {p.Page + 5}", p.Text))];
        await RunAsync(modelName, AiFeatureId.AskPdf, parts,
        [
            new("What is the notice period?", "60", "page 6"),
            new("When is the deposit returned?", "30", "page 7"),
            new("Who do I call about a leak?", "Omar", "page 3"),
            new("Where do I put my bicycle?", "14", "page 4"),
            new("ما هو رقم موقف السيارة؟", "38", "page 5"),
            new("What does a second key cost?", "25", "page 2")
        ]);
    }

    private static async Task<PdfText> ReadContractAsync()
    {
        using var helper = new PdfTextTests();
        return (await helper.ReadAsync(PdfTextTests.Sample("contract.pdf"))).Value!;
    }

    private async Task RunAsync(string modelName, AiFeatureId feature, IReadOnlyList<LongTextPart> parts, IReadOnlyList<Case> cases)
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
        await settings.SaveAsync(AppSettings.Default with { EnableAiFeatures = true, EnableLocalRagSearch = true, IdrakModelsDirectory = models });
        DiscoveredIdrakModel? model = sp.GetRequiredService<IdrakModelLocator>().Resolve(AiModelSlot.Chat).Candidates
            .FirstOrDefault(m => m.Path.Contains(modelName, StringComparison.OrdinalIgnoreCase));
        if (model is null)
        {
            output.WriteLine($"{modelName} is not installed.");
            return;
        }

        await settings.SaveAsync(ModelSlotBindings.With(settings.Current, nameof(AiModelSlot.Chat), model.Path));
        ILongTextAnswerPort port = sp.GetRequiredService<ILongTextAnswerPort>();
        int right = 0, cited = 0;
        var watch = Stopwatch.StartNew();
        foreach (Case c in cases)
        {
            TimeSpan start = watch.Elapsed;
            AiResult<LongTextAnswer> result = await port.AskAsync(feature, parts, c.Question);
            Assert.True(result.IsSuccess, result.Message);
            LongTextAnswer answer = result.Value!;
            string[] places = [.. answer.Sources.Where(s => s.IsCited).Select(s => s.Label)];
            right += answer.Text.Contains(c.Answer, StringComparison.OrdinalIgnoreCase) ? 1 : 0;
            cited += places.Any(p => p.StartsWith(c.Place, StringComparison.Ordinal)) ? 1 : 0;
            output.WriteLine($"{c.Question} ({(watch.Elapsed - start).TotalSeconds:0.0} s, {answer.Notice ?? "by meaning too"})\n  {answer.Text.ReplaceLineEndings(" / ")}\n  cites {string.Join(", ", places)}; read {string.Join(", ", answer.Sources.Select(s => s.Label))}");
        }

        output.WriteLine($"{modelName}: {right} of {cases.Count} right, {cited} cite the right place, {watch.Elapsed.TotalSeconds:0} s");
        if (modelName != "Qwen3-0.6B")
        {
            Assert.True(right >= cases.Count - 2, $"{right} of {cases.Count} right");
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
