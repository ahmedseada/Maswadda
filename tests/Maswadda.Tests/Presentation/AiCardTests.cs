using System.Windows;
using Maswadda.App.ViewModels;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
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

    [Fact]
    public async Task AVoiceCard_AndItsLine_AreOneUndoStep()
    {
        await using PadWorkspaceHarness h = await StartAsync(new FakeAudio());
        CanvasItemViewModel note = (await h.Board.CreateTextNoteWithContentAsync(0, 0, "Note", "Meeting on Thursday"))!;
        CanvasItemViewModel voice = (await h.Board.SynthesizeSpeechCardAsync("Meeting on Thursday", note))!;
        Assert.Single(h.Board.Connections);

        Assert.True(await h.Board.UndoAsync());

        Assert.Equal(note.Id, Assert.Single(h.Board.Items).Id);
        Assert.Empty(h.Board.Connections);
        Assert.Null(await h.Items.GetByIdAsync(voice.Id));

        Assert.True(await h.Board.RedoAsync());
        Assert.Contains(h.Board.Items, i => i.Id == voice.Id);
        Assert.Single(h.Board.Connections);
    }

    [Fact]
    public async Task AutoTag_OfSeveralCards_IsOneUndoStep()
    {
        await using PadWorkspaceHarness h = await StartAsync(classifier: new FakeClassifier());
        CanvasItemViewModel first = (await h.Board.CreateTextNoteWithContentAsync(0, 0, "First", "Call the bank"))!;
        CanvasItemViewModel second = (await h.Board.CreateTextNoteWithContentAsync(400, 0, "Second", "Buy milk"))!;
        string? colour = first.AccentColor;
        h.Board.SelectAllCommand.Execute(null);

        await ((AsyncRelayCommand)h.Board.AutoClassifySelectedCommand).ExecuteAsync(null);
        Assert.All(new[] { first, second }, c => Assert.True(c.IsTask));

        Assert.True(await h.Board.UndoAsync());

        foreach (Guid id in new[] { first.Id, second.Id })
        {
            CanvasItemViewModel shown = h.Board.Items.Single(i => i.Id == id);
            Assert.False(shown.IsTask);
            Assert.Equal(colour, shown.AccentColor);
            Assert.False((await h.Items.GetByIdAsync(id))!.IsTask);
        }
    }

    [Theory]
    [InlineData(8, false)]
    [InlineData(24, true)]
    [InlineData(96, true)]
    public async Task NewAiCards_NeverCoverAnotherCard(double grid, bool snap)
    {
        await using PadWorkspaceHarness h = await StartAsync(new FakeAudio());
        await h.Settings.SaveAsync(h.Settings.Current with { GridSize = grid });
        await h.Board.SetGridSnapAsync(snap);
        CanvasItemViewModel note = (await h.Board.CreateTextNoteWithContentAsync(0, 0, "Note", "Meeting on Thursday"))!;
        await h.Board.CreateTextNoteWithContentAsync(330, 20, "Neighbour", "Next to it");
        await h.Board.CreateTextNoteWithContentAsync(400, 300, "Below", "Under the neighbour");

        for (int i = 0; i < 3; i++)
        {
            await h.Board.SynthesizeSpeechCardAsync("Meeting on Thursday", note);
        }

        List<CanvasItemViewModel> voices = h.Board.Items.Where(i => i.ItemType == CanvasItemType.Audio).ToList();
        Assert.Equal(3, voices.Count);
        foreach (CanvasItemViewModel voice in voices)
        {
            Assert.DoesNotContain(h.Board.Items, other => other.Id != voice.Id && Area(other).IntersectsWith(Area(voice)));
        }
    }

    [Fact]
    public async Task ANewAiCard_GoesRightBesideItsSource_WhenThatPlaceIsFree()
    {
        await using PadWorkspaceHarness h = await StartAsync(new FakeAudio());
        await h.Board.SetGridSnapAsync(false);
        CanvasItemViewModel note = (await h.Board.CreateTextNoteWithContentAsync(0, 0, "Note", "Meeting on Thursday"))!;

        CanvasItemViewModel voice = (await h.Board.SynthesizeSpeechCardAsync("Meeting on Thursday", note))!;

        Assert.Equal((note.Width + 44, 0.0), (voice.X, voice.Y));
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

    /// <summary>What the card covers, a pixel smaller so touching edges don't count.</summary>
    private static Rect Area(CanvasItemViewModel card) => new(card.X + 0.5, card.Y + 0.5, card.Width - 1, card.EffectiveHeight - 1);

    private sealed class FakeClassifier : ICardClassifierPort
    {
        public Task<AiResult<CardClassificationResult>> ClassifyCardAsync(string title, string? textContent, CancellationToken ct = default) =>
            Task.FromResult(AiResult<CardClassificationResult>.Ok(
                new CardClassificationResult(CardSemanticCategory.Task, true, "#10B981", "#10B981", null, "Actionable")));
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
