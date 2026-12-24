using System.Diagnostics;
using Maswadda.Ai.Idrak;
using Maswadda.Ai.Idrak.Proposals;
using Maswadda.Application.Ports;
using Maswadda.Application.Proposals;
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.Proposals;

/// <summary>Opt-in (MASWADDA_REAL_MODELS_DIR): the cards a real chat model proposes for made-up notes, English and Arabic.</summary>
[Trait("Category", "RealModels")]
public sealed class RealModelCardSuggestionsTests(ITestOutputHelper output)
{
    private static readonly (string Name, string Note, SuggestedCardKind[] Expected)[] Notes =
    [
        ("call", "Call Sara on Sunday at 5, her number is 0100 123 4567.", [SuggestedCardKind.Reminder, SuggestedCardKind.Contact]),
        ("shopping", "For the trip we need sun cream, two towels, a charger and water.", [SuggestedCardKind.Checklist]),
        ("prices", "Laptop A costs 900 and weighs 1.2 kg. Laptop B costs 700 and weighs 1.9 kg. Laptop C costs 1100 and weighs 1.1 kg.", [SuggestedCardKind.Table]),
        ("choice", "Should we rent or buy the office? Renting is cheaper at first, buying is safer in the long run.", [SuggestedCardKind.Decision]),
        ("nothing", "The sunset was beautiful and the sea was calm.", []),
        ("مكالمة", "اتصل بسارة يوم الأحد الساعة 5، رقمها 01001234567.", [SuggestedCardKind.Reminder, SuggestedCardKind.Contact]),
        ("مشتريات", "نحتاج للرحلة واقي شمس ومنشفتين وشاحن وماء.", [SuggestedCardKind.Checklist]),
        ("اختيار", "هل نستأجر المكتب أم نشتريه؟ الإيجار أرخص في البداية والشراء أكثر أمانا.", [SuggestedCardKind.Decision])
    ];

    [Theory]
    [InlineData("Qwen3-0.6B")]
    [InlineData("Qwen3-1.7B")]
    public async Task Cards_ForEightNotes(string model)
    {
        await using ProposalAi? ai = await ProposalAi.CreateRealAsync(model);
        if (ai is null)
        {
            return;
        }

        int expected = 0, right = 0, extra = 0;
        foreach ((string name, string note, SuggestedCardKind[] wanted) in Notes)
        {
            var watch = Stopwatch.StartNew();
            var service = new Recorded(ai.Context);
            AiResult<IReadOnlyList<CardSuggestion>> result = await service.SuggestAsync(note);
            List<SuggestedCardKind> kinds = [.. (result.Value ?? []).Select(c => c.Kind)];
            output.WriteLine($"{model} | {name} | {watch.Elapsed.TotalSeconds:0.0} s | wanted {string.Join(", ", wanted)} | {(result.IsSuccess ? string.Join(" / ", result.Value!.Select(Describe)) : result.Message)}");
            output.WriteLine($"   raw: {string.Join(" || ", service.Chat!.Replies).ReplaceLineEndings(" ")}");
            expected += wanted.Length;
            int hits = wanted.Count(kinds.Remove);
            right += hits;
            extra += kinds.Count;
        }

        output.WriteLine($"{model}: {right} of {expected} wanted cards proposed, {extra} others");
        if (model != "Qwen3-0.6B")
        {
            Assert.True(right >= expected / 2, $"{right} of {expected}");
        }
    }

    private static string Describe(CardSuggestion c) =>
        $"{c.Kind}: {c.Title} [{c.When}{c.Phone}{c.Email}{string.Join(", ", c.Items)}{string.Join("; ", c.Rows.Select(r => string.Join("|", r)))}] {string.Join(", ", c.Criteria)}";

    private sealed class Recorded(IdrakAiContext ai) : IdrakCardSuggestionsService(ai)
    {
        public ScriptedChat? Chat { get; private set; }

        protected override async Task<ProposalChat> OpenAsync(AiRun run) => Chat = new ScriptedChat([], real: await base.OpenAsync(run));
    }
}
