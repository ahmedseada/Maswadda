using Maswadda.App.ViewModels;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.Presentation;

/// <summary>What the pad does with a finished AI result: the voice it asks for, undo, and where new cards go. The models are fakes.</summary>
[Trait("Category", "Presentation")]
public sealed class AiCardTests
{
    [Theory]
    [InlineData("اجتماع يوم الخميس مع فريق التصميم", "ar")]
    [InlineData("Meeting with the design team on Thursday", "en")]
    [InlineData("اجتماع مع فريق Microsoft يوم الخميس", "ar")]
    public async Task ACard_IsSpokenInItsOwnLanguage_WhateverTheTextDirectionSetting(string text, string expected)
    {
        var audio = new FakeAudio();
        await using PadWorkspaceHarness h = await StartAsync(audio);
        foreach (bool rightToLeft in new[] { false, true })
        {
            await h.Settings.SaveAsync(h.Settings.Current with { DefaultRtlText = rightToLeft });
            await h.Board.SynthesizeSpeechCardAsync(text);
            Assert.Equal(expected, audio.Language);
        }
    }

    private static async Task<PadWorkspaceHarness> StartAsync(ISpatialAudioWorkflowPort? audio = null, ICardClassifierPort? classifier = null)
    {
        PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync(spatialAudio: audio, cardClassifier: classifier);
        await h.Settings.SaveAsync(h.Settings.Current with { EnableAiFeatures = true });
        Board pad = await h.CreatePadAsync("Pad");
        await h.Main.InitializeAsync();
        await h.Main.OpenPadAsync(pad.Id);
        return h;
    }

    private sealed class FakeAudio : ISpatialAudioWorkflowPort
    {
        public string? Language { get; private set; }

        public Task<AiResult<SpeechSynthesisResult>> SynthesizeSpeechAsync(
            Guid boardId, string text, string? languageHint = null, float rate = 1.0f, CancellationToken ct = default)
        {
            Language = languageHint;
            return Task.FromResult(AiResult<SpeechSynthesisResult>.Ok(new SpeechSynthesisResult("tts.wav", 1400, 24000, 22050)));
        }

        public Task<AiResult<IReadOnlyList<SplitAudioSegmentResult>>> SplitAudioBySilenceAsync(
            Guid boardId, string audioFilePath, double minSilenceSeconds = 0.6, double maxSegmentSeconds = 45.0, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<AiResult<IReadOnlyList<TimestampedTranscriptSegment>>> TranscribeWithTimestampsAsync(string audioFilePath, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<AiResult<SubtitleExportResult>> GenerateSubtitlesAsync(
            string mediaFilePath, IReadOnlyList<TimestampedTranscriptSegment>? existingSegments = null, bool vtt = false, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<AiResult<IReadOnlyList<AlignedScriptWord>>> AlignAudioToScriptAsync(string audioFilePath, string scriptText, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }
}
