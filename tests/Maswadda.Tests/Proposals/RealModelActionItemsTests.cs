using System.Diagnostics;
using Maswadda.Ai.Idrak;
using Maswadda.Ai.Idrak.Proposals;
using Maswadda.Application.Ports;
using Maswadda.Application.Proposals;
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.Proposals;

/// <summary>Opt-in (MASWADDA_REAL_MODELS_DIR): the action items a real chat model finds in made-up notes, English and Arabic.</summary>
[Trait("Category", "RealModels")]
public sealed class RealModelActionItemsTests(ITestOutputHelper output)
{
    // Expected: a word of the action, who, when. Some notes have none.
    private static readonly (string Name, string Note, (string Word, string? Who, string? When)[] Expected)[] Notes =
    [
        ("project", "Project sync. The old server was turned off yesterday. Omar sends the invoice by Thursday. Sara calls the client tomorrow at 3. Somebody has to update the website.",
            [("invoice", "Omar", "Thursday"), ("client", "Sara", "tomorrow at 3"), ("website", null, null)]),
        ("messy", "- budget ok\n- mona -> contract to lawyer, 12 march\n- printer broken!! order new one\n- karim out next week",
            [("contract", "mona", "12 march"), ("printer", null, null)]),
        ("nothing to do", "We visited the new office. It has six rooms and a nice view. Everybody liked it.", []),
        ("مشروع", "اجتماع المشروع. تم إغلاق الخادم القديم أمس. عمر يرسل الفاتورة يوم الخميس القادم. سارة تتصل بالعميل غدا الساعة 3. يجب تحديث الموقع.",
            [("الفاتورة", "عمر", "الخميس القادم"), ("العميل", "سارة", "غدا الساعة 3"), ("الموقع", null, null)]),
        ("بيت", "أحمد يدفع فاتورة الكهرباء قبل يوم الأحد. ليلى اشترت الهدية. نحتاج إلى حجز طاولة في المطعم.",
            [("الكهرباء", "أحمد", "الأحد"), ("طاولة", null, null)])
    ];

    [Theory]
    [InlineData("Qwen3-0.6B")]
    [InlineData("Qwen3-1.7B")]
    public async Task Items_OfFiveNotes(string model)
    {
        await using ProposalAi? ai = await ProposalAi.CreateRealAsync(model);
        if (ai is null)
        {
            return;
        }

        var now = new DateTime(2026, 12, 24, 10, 0, 0);
        int expected = 0, found = 0, who = 0, when = 0, extra = 0;
        foreach ((string name, string note, (string Word, string? Who, string? When)[] wanted) in Notes)
        {
            var watch = Stopwatch.StartNew();
            var service = new Recorded(ai.Context);
            AiResult<IReadOnlyList<ActionItem>> result = await service.FindAsync(note);
            List<ActionItem> items = [.. result.Value ?? []];
            output.WriteLine($"{model} | {name} | {watch.Elapsed.TotalSeconds:0.0} s | {(result.IsSuccess ? string.Join(" / ", items.Select(i => $"{i.What} [{i.Who}] [{i.When} = {DateWords.Read(i.When, now)?.Value:yyyy-MM-dd HH:mm}]")) : result.Message)}");
            output.WriteLine($"   raw: {string.Join(" || ", service.Chat!.Replies).ReplaceLineEndings(" ")}");
            foreach ((string word, string? person, string? date) in wanted)
            {
                expected++;
                if (items.FirstOrDefault(i => new NoteWords(i.What).HasAWordOf(word)) is not { } item)
                {
                    continue;
                }

                items.Remove(item);
                found++;
                who += new NoteWords(item.Who).Has(person) || (person is null && item.Who is null) ? 1 : 0;
                when += DateWords.Read(item.When, now) == DateWords.Read(date, now) ? 1 : 0;
            }

            extra += items.Count;
        }

        output.WriteLine($"{model}: {found} of {expected} items found, right person {who}, right date {when}, {extra} extra");
        if (model != "Qwen3-0.6B")
        {
            Assert.True(found >= expected / 2, $"{found} of {expected}");
        }
    }

    private sealed class Recorded(IdrakAiContext ai) : IdrakActionItemsService(ai)
    {
        public ScriptedChat? Chat { get; private set; }

        protected override async Task<ProposalChat> OpenAsync(AiRun run) => Chat = new ScriptedChat([], real: await base.OpenAsync(run));
    }
}
