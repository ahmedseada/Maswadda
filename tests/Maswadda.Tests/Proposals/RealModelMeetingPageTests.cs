using System.Diagnostics;
using Maswadda.Ai.Idrak;
using Maswadda.Ai.Idrak.Proposals;
using Maswadda.Application.Ai;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Proposals;
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.Proposals;

/// <summary>Opt-in (MASWADDA_REAL_MODELS_DIR): made-up meetings, spoken by the MMS voices into a file, heard by whisper-base, read by a real chat model.</summary>
[Trait("Category", "RealModels")]
public sealed class RealModelMeetingPageTests(ITestOutputHelper output)
{
    private const string English =
        "Good morning everybody. Today we talk about the summer party. The big hall costs too much money. We decided to use the garden. " +
        "Omar will rent the tables by Thursday. Sara will send the invitations tomorrow. We also decided to start at six in the evening. Somebody must order the food. Thank you all.";

    private const string Arabic =
        "صباح الخير للجميع. نتحدث اليوم عن حفل الصيف. القاعة الكبيرة غالية جدا. قررنا أن يكون الحفل في الحديقة. عمر يستأجر الطاولات قبل يوم الخميس. سارة ترسل الدعوات غدا. شكرا لكم.";

    [Theory]
    [InlineData("Qwen3-0.6B", "en", English)]
    [InlineData("Qwen3-0.6B", "ar", Arabic)]
    [InlineData("Qwen3-1.7B", "en", English)]
    [InlineData("Qwen3-1.7B", "ar", Arabic)]
    public async Task Page_OfASpokenMeeting(string model, string language, string said)
    {
        await using ProposalAi? ai = await ProposalAi.CreateRealAsync(model);
        if (ai is null)
        {
            return;
        }

        ISettingsService settings = ai.Get<ISettingsService>();
        DiscoveredIdrakModel whisper = ai.Get<IdrakModelLocator>().DiscoverInstalledModels().First(m => m.Path.Contains("whisper-base", StringComparison.OrdinalIgnoreCase));
        await settings.SaveAsync(ModelSlotBindings.With(settings.Current, nameof(AiModelSlot.Speech), whisper.Path));
        ISpatialAudioWorkflowPort speech = ai.Get<ISpatialAudioWorkflowPort>();
        AiResult<SpeechSynthesisResult> spoken = await speech.SynthesizeSpeechAsync(Guid.NewGuid(), said, language);
        Assert.True(spoken.IsSuccess, spoken.Message);
        string file = ai.Get<IVaultStorageService>().ResolveAbsolutePath(spoken.Value!.VaultRelativePath);
        AiResult<IReadOnlyList<TimestampedTranscriptSegment>> heard = await speech.TranscribeWithTimestampsAsync(file);
        Assert.True(heard.IsSuccess, heard.Message);
        output.WriteLine($"{model} | {language} | {spoken.Value.DurationMs / 1000} s of speech | heard: {string.Join(" / ", heard.Value!.Select(s => $"{s.StartSeconds:0.0} {s.Text}"))}");

        var watch = Stopwatch.StartNew();
        var service = new Recorded(ai.Context, speech);
        AiResult<IReadOnlyList<MeetingItem>> page = await service.WriteAsync(file);
        output.WriteLine($"{model} | {language} | {watch.Elapsed.TotalSeconds:0.0} s | {page.Message}");
        foreach (MeetingItem item in page.Value ?? [])
        {
            output.WriteLine($"{model} | {language} | {item.Kind}: {item.Text} [{item.Who}] [{item.When}] [{item.At}]");
        }

        output.WriteLine($"   raw: {string.Join(" || ", service.Chat!.Replies).ReplaceLineEndings(" ")}");
        if (language == "en" && model != "Qwen3-0.6B")
        {
            Assert.Contains(page.Value ?? [], i => i.Kind == MeetingItemKind.Decision);
            Assert.Contains(page.Value ?? [], i => i.Kind == MeetingItemKind.Task);
        }
    }

    private sealed class Recorded(IdrakAiContext ai, ISpatialAudioWorkflowPort speech) : IdrakMeetingPageService(ai, speech)
    {
        public ScriptedChat? Chat { get; private set; }

        protected override async Task<ProposalChat> OpenAsync(AiRun run) => Chat = new ScriptedChat([], real: await base.OpenAsync(run));
    }
}
