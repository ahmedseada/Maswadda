using System.Windows;
using Maswadda.App.ViewModels;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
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

    /// <summary>Everything an AI feature adds or changes is ONE undo step: undo gives back the pad as it was, redo the result.</summary>
    [Theory]
    [InlineData("reply")]
    [InlineData("summary")]
    [InlineData("ink")]
    [InlineData("split")]
    [InlineData("mindmap")]
    [InlineData("audio tool")]
    [InlineData("deskew")]
    [InlineData("palette")]
    [InlineData("written code")]
    public async Task EveryAiResult_IsOneUndoStep(string feature)
    {
        await using PadWorkspaceHarness h = await StartWithAllFakesAsync();
        BoardViewModel board = h.Board;
        CanvasItemViewModel note = (await board.CreateTextNoteWithContentAsync(0, 0, "Note", "Meeting on Thursday"))!;
        CanvasItemViewModel image = await AddFileCardAsync(h, CanvasItemType.Image, ".png", 0, 400);
        CanvasItemViewModel audio = await AddFileCardAsync(h, CanvasItemType.Audio, ".wav", 0, 900);
        string before = State(board);

        await RunAsync(feature, board, note, image, audio);
        string after = State(board);
        Assert.NotEqual(before, after);

        Assert.True(await board.UndoAsync());
        Assert.Equal(before, State(board));
        Assert.Equal(before, await SavedStateAsync(h));

        Assert.True(await board.RedoAsync());
        Assert.Equal(after, State(board));
        Assert.Equal(after, await SavedStateAsync(h));
    }

    [Fact]
    public async Task AnOriginalPicture_IsKept_WhenTheUndoHistoryExpires()
    {
        await using PadWorkspaceHarness h = await StartWithAllFakesAsync();
        CanvasItemViewModel image = await AddFileCardAsync(h, CanvasItemType.Image, ".png", 0, 0);
        string original = image.ResolvedFilePath!;
        h.Board.SelectItem(image, additive: false);
        await ((AsyncRelayCommand)h.Board.RectifyPrimaryImageCommand).ExecuteAsync(null);
        Assert.NotEqual(original, image.ResolvedFilePath);

        await h.History.ExpireAllAsync();

        Assert.True(File.Exists(original));
        Assert.True(File.Exists(image.ResolvedFilePath));
    }

    [Theory]
    [InlineData(8, false)]
    [InlineData(24, true)]
    [InlineData(96, true)]
    public async Task AMindMap_NeverCoversTheCardsOrFramesOfThePad(double grid, bool snap)
    {
        await using PadWorkspaceHarness h = await StartWithAllFakesAsync();
        await h.Settings.SaveAsync(h.Settings.Current with { GridSize = grid });
        await h.Board.SetGridSnapAsync(snap);
        await h.Board.CreateTextNoteWithContentAsync(0, 0, "In the middle", "text");
        await h.Board.CreateElementAtAsync(CanvasItemType.Frame, 300, 200, title: "Frame", enterEditMode: false);
        List<CanvasItemViewModel> old = h.Board.Items.ToList();

        IReadOnlyList<CanvasItemViewModel> map = await h.Board.MaterializeMindMapAsync(MindMap, 100, 100);

        Assert.Equal(MindMap.Nodes.Count, map.Count);
        Assert.All(map, card => Assert.DoesNotContain(old, o => Area(o).IntersectsWith(Area(card))));
    }

    [Fact]
    public async Task AnAiCard_FromACardInAFrame_StaysBesideIt()
    {
        await using PadWorkspaceHarness h = await StartWithAllFakesAsync();
        await h.Board.SetGridSnapAsync(false);
        await h.Board.CreateElementAtAsync(CanvasItemType.Frame, 0, 0, title: "Frame", enterEditMode: false, size: new Size(1200, 900));
        CanvasItemViewModel note = (await h.Board.CreateTextNoteWithContentAsync(50, 80, "Note", "Meeting on Thursday"))!;

        CanvasItemViewModel voice = (await h.Board.SynthesizeSpeechCardAsync("Meeting on Thursday", note))!;

        Assert.Equal((note.X + note.Width + 44, note.Y), (voice.X, voice.Y));
    }

    private static MindMapGraphResult MindMap { get; } = new(
        [
            new MindMapNodeSpec("r", "Root", "Body"), new MindMapNodeSpec("a", "A", "Body"),
            new MindMapNodeSpec("b", "B", "Body"), new MindMapNodeSpec("c", "C", "Body")
        ],
        [new MindMapEdgeSpec("r", "a", "has"), new MindMapEdgeSpec("r", "b", "has"), new MindMapEdgeSpec("r", "c", "has")],
        false);

    private static Task RunAsync(string feature, BoardViewModel board, CanvasItemViewModel note, CanvasItemViewModel image, CanvasItemViewModel audio)
    {
        (CanvasItemViewModel card, System.Windows.Input.ICommand? command) = feature switch
        {
            "reply" => (note, board.BranchConversationFromPrimaryCommand),
            "summary" => (note, board.SummarizePrimaryTextCommand),
            "ink" => (image, board.IsolatePrimaryInkCommand),
            "deskew" => (image, board.RectifyPrimaryImageCommand),
            "palette" => (image, board.ApplyPrimaryImagePaletteCommand),
            "split" => (audio, board.SplitPrimaryAudioBySilenceCommand),
            _ => (note, null)
        };
        board.SelectItem(card, additive: false);
        return feature switch
        {
            "mindmap" => board.MaterializeMindMapAsync(MindMap, 0, 0),
            "audio tool" => board.AddDerivedFileCardAsync(audio, CanvasItemType.Audio, "trimmed.wav", "Trimmed", "trim"),
            "written code" => new Maswadda.App.StagedWriting.BoardStagedWriterBridge(board).AddCodeCardAsync(note.Id, "Code", "var x = 1;", "csharp", "code", 0),
            _ => ((AsyncRelayCommand)command!).ExecuteAsync(null)
        };
    }

    private static string State(BoardViewModel board) => Describe(board.Items.Select(i => i.Model), board.Connections.Select(c => c.Model));

    private static async Task<string> SavedStateAsync(PadWorkspaceHarness h)
    {
        Guid pad = h.Board.ActiveBoard!.Id;
        return Describe(await h.Items.GetByBoardIdAsync(pad), await h.ReloadConnectionsAsync(pad));
    }

    private static string Describe(IEnumerable<CanvasItem> cards, IEnumerable<CanvasConnection> lines) =>
        string.Join('\n', cards.OrderBy(c => c.Id).Select(c => $"{c.Id} {c.Title} {c.Bounds.X},{c.Bounds.Y} {c.TextContent} {c.FilePath} {c.AccentColor} {c.BorderColor}")
            .Concat(lines.OrderBy(l => l.Id).Select(l => $"{l.SourceItemId} > {l.TargetItemId} {l.Label}")));

    private static async Task<CanvasItemViewModel> AddFileCardAsync(PadWorkspaceHarness h, CanvasItemType type, string extension, double x, double y)
    {
        Guid pad = h.Board.ActiveBoard!.Id;
        string path = await h.Vault.SaveBytesAsync(pad, extension, [1, 2, 3, 4]);
        CanvasItem item = CanvasItem.Create(pad, type, "File", CanvasRect.Create(x, y, 260, 180), StorageMode.VaultManaged, h.Clock.UtcNow, filePath: path);
        await h.Items.SaveBatchAsync([item]);
        return h.Board.AddSavedItem(item, select: false);
    }

    private static Task<PadWorkspaceHarness> StartWithAllFakesAsync()
    {
        var fake = new Level2PresentationTests.FakeLevel2AiDouble();
        return OpenAsync(PadWorkspaceHarness.CreateAsync(conversation: fake, spatialAudio: fake, spatialVision: fake, textAssistant: new FakeAssistant()));
    }

    private static async Task<PadWorkspaceHarness> StartAsync(ISpatialAudioWorkflowPort? audio = null, ICardClassifierPort? classifier = null)
    {
        return await OpenAsync(PadWorkspaceHarness.CreateAsync(spatialAudio: audio, cardClassifier: classifier));
    }

    private static async Task<PadWorkspaceHarness> OpenAsync(Task<PadWorkspaceHarness> creating)
    {
        PadWorkspaceHarness h = await creating;
        await h.Settings.SaveAsync(h.Settings.Current with { EnableAiFeatures = true, EnableThinkingReasoningCards = true });
        Board pad = await h.CreatePadAsync("Pad");
        await h.Main.InitializeAsync();
        await h.Main.OpenPadAsync(pad.Id);
        return h;
    }

    /// <summary>What the card covers, a pixel smaller so touching edges don't count.</summary>
    private static Rect Area(CanvasItemViewModel card) => new(card.X + 0.5, card.Y + 0.5, card.Width - 1, card.EffectiveHeight - 1);

    private sealed class FakeAssistant : IAiTextAssistant
    {
        public Task<AiResult<string>> SummarizeAsync(IReadOnlyList<string> texts, CancellationToken ct = default) =>
            Task.FromResult(AiResult<string>.Ok("A short summary"));

        public Task<AiResult<string>> RewriteAsync(string text, string instruction, CancellationToken ct = default) => throw new NotSupportedException();
    }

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
