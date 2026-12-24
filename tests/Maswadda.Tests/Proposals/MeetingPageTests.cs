using System.IO;
using Maswadda.Ai.Idrak;
using Maswadda.Ai.Idrak.Proposals;
using Maswadda.App.Actions;
using Maswadda.App.Elements;
using Maswadda.App.Proposals;
using Maswadda.App.ViewModels;
using Maswadda.Application.Ports;
using Maswadda.Application.Proposals;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.Proposals;

/// <summary>"Meeting page…" (V9): every line comes from the recording, keeps its time, and is added only when the user accepts.</summary>
[Trait("Category", "Ai")]
public sealed class MeetingPageTests
{
    private static readonly string[] Said =
        ["Welcome to the budget meeting.", "The hall costs too much.", "So we take the small hall.", "Omar signs the contract by Thursday.", "Sara called the printer yesterday."];

    [Fact]
    public async Task Items_KeepTheirTime_AndWhatWasNotSaidIsDropped()
    {
        await using ProposalAi ai = await ProposalAi.CreateAsync();
        using var chat = new ScriptedChat(["""
            {"items":[
              {"kind":"point","text":"The hall costs too much","at":2},
              {"kind":"decision","text":"Take the small hall","at":"[3]"},
              {"kind":"task","text":"Sign the contract","who":"Omar","when":"Thursday","at":4},
              {"kind":"task","text":"Pay the hall","who":"Sara","when":"Thursday","at":2},
              {"kind":"task","text":"Sign the contract again","who":"Mona","when":"Friday","at":99},
              {"kind":"decision","text":"Pay for the hall","at":4},
              {"kind":"task","text":"Call the printer","who":"Sara","when":"yesterday","at":5},
              {"kind":"point","text":"Everybody wants holidays","at":1},
              {"kind":"joke","text":"The hall","at":2},
            """]);

        AiResult<IReadOnlyList<MeetingItem>> result = await new Scripted(ai.Context, new Speech(Said), chat).WriteAsync("meeting.wav");

        Assert.True(result.IsSuccess, result.Message);
        Assert.Equal(
            [
                new(MeetingItemKind.Point, "The hall costs too much", null, null, TimeSpan.FromSeconds(60)),
                new(MeetingItemKind.Decision, "Take the small hall", null, null, TimeSpan.FromSeconds(120)),
                new(MeetingItemKind.Task, "Sign the contract", "Omar", "Thursday", TimeSpan.FromSeconds(180)),
                new(MeetingItemKind.Task, "Pay the hall", null, null, TimeSpan.FromSeconds(60)), // Sara and Thursday belong to other sentences
                new(MeetingItemKind.Task, "Sign the contract again", null, null, null),
                new(MeetingItemKind.Decision, "Pay for the hall", null, null, null)
            ],
            result.Value);
    }

    [Theory]
    [InlineData("""{"items":[]}""")]
    [InlineData("It was a good meeting.")]
    public async Task WithoutItems_ItSaysSo(string answer)
    {
        await using ProposalAi ai = await ProposalAi.CreateAsync();
        using var chat = new ScriptedChat([answer]);

        Assert.Contains("found nothing for a meeting page", (await new Scripted(ai.Context, new Speech(Said), chat).WriteAsync("meeting.wav")).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ALongRecording_IsReadInParts_WithProgress_AndCancelStopsBetweenThem()
    {
        await using ProposalAi ai = await ProposalAi.CreateAsync();
        string[] said = [.. Enumerable.Range(1, 40).Select(i => $"Omar sends invoice{i} today.")];
        using var chat = new ScriptedChat(Enumerable.Repeat("""{"items":[{"kind":"task","text":"Omar sends it","who":"Omar","at":1}]}""", 40), room: 60);
        var seen = new Steps();

        AiResult<IReadOnlyList<MeetingItem>> result = await new Scripted(ai.Context, new Speech(said), chat).WriteAsync("meeting.wav", seen);

        Assert.True(chat.Questions.Count >= 3);
        Assert.StartsWith("Writing down", seen[0], StringComparison.Ordinal);
        Assert.Contains($"Reading part {chat.Questions.Count} of {chat.Questions.Count}…", seen);
        Assert.Contains("[40] Omar sends invoice40 today.", chat.Questions[^1], StringComparison.Ordinal);
        Assert.Single(result.Value!);

        using var cancel = new CancellationTokenSource();
        using var stopped = new ScriptedChat(["""{"items":[]}""", """{"items":[]}"""], room: 60, onAsk: cancel.Cancel);
        Assert.False((await new Scripted(ai.Context, new Speech(said), stopped).WriteAsync("meeting.wav", null, cancel.Token)).IsSuccess);
        Assert.Single(stopped.Questions);
    }

    [Fact]
    public async Task CancelWhileListening_AsksTheChatModelNothing()
    {
        await using ProposalAi ai = await ProposalAi.CreateAsync();
        using var cancel = new CancellationTokenSource();
        using var chat = new ScriptedChat([]);

        AiResult<IReadOnlyList<MeetingItem>> result = await new Scripted(ai.Context, new Speech(Said, cancel.Cancel), chat).WriteAsync("meeting.wav", null, cancel.Token);

        Assert.False(result.IsSuccess);
        Assert.Empty(chat.Questions);
    }

    [Fact]
    public async Task WithoutAChatOrASpeechModel_TheAnswerSaysHowToFixIt()
    {
        await using ProposalAi none = await ProposalAi.CreateAsync(withModel: false);
        Assert.Equal(AiCapabilityStatus.NotConfigured, (await none.Get<IMeetingPagePort>().WriteAsync("meeting.wav")).Status);

        await using ProposalAi ai = await ProposalAi.CreateAsync();
        using var chat = new ScriptedChat([]);
        AiResult<IReadOnlyList<MeetingItem>> result = await new Scripted(ai.Context, new Speech(null), chat).WriteAsync("meeting.wav");
        Assert.Equal((AiCapabilityStatus.NotConfigured, "Install a speech model."), (result.Status, result.Message));
        Assert.Empty(chat.Questions);
    }

    [Fact]
    public async Task TickedLines_BecomeLinkedCards_InOneUndoStep_AndARowPlaysFromItsTime()
    {
        await using PadWorkspaceHarness harness = await PadWorkspaceHarness.CreateAsync();
        harness.Clock.UtcNow = new DateTimeOffset(new DateTime(2026, 12, 24, 10, 0, 0, DateTimeKind.Local));
        CanvasItem audio = await TaskStepsTests.CardAsync(harness, CanvasItemType.Audio, "Budget", string.Empty);
        (CanvasItemViewModel Card, TimeSpan At)? played = null;
        ProposalViewModel? opened = null;
        MeetingPageProposal feature = Feature(harness);
        var actions = new MeetingPageActions(c => opened = new ProposalViewModel(feature.For(c)), (c, at) => played = (c, at));
        harness.Board.CardActionProviders.Add(actions);
        harness.Board.ListRowActionProviders.Insert(0, actions);
        CanvasItemViewModel shown = harness.Board.Items.Single();

        ActionDescriptor action = shown.GetActions(shown.Host!.CreateActionContext()).SelectMany(a => a.Children.Prepend(a)).First(a => a.Id == MeetingPageProposal.ActionId);
        Assert.True(action.RequiresAi);
        action.Command!.Execute(null);
        ProposalViewModel window = opened!;
        await window.AskAsync();
        Assert.Equal(["Summary", "Summary", "Decision", "Task"], window.Items.Select(i => i.Badge));
        window.Items[1].IsTicked = false;
        Assert.Single(await harness.Items.GetByBoardIdAsync(audio.BoardId)); // nothing before the user accepts
        await window.AcceptCommand.ExecuteAsync();

        IReadOnlyList<CanvasItem> cards = await harness.Items.GetByBoardIdAsync(audio.BoardId);
        Assert.Equal("The hall costs too much (1:00)", cards.Single(c => c.Title == "Summary: Budget").TextContent);
        Assert.Equal("Take the small hall (1:02:03)", cards.Single(c => c.Title == "Decisions: Budget").TextContent);
        Assert.Equal("[ ] Sign the contract (Omar, Thu 31 Dec 2026)", cards.Single(c => c.ItemType == CanvasItemType.TaskList).TextContent);
        Assert.Equal(3, (await harness.ReloadConnectionsAsync(audio.BoardId)).Count);

        var decisions = (StructuredListElementViewModel)harness.Board.Items.Single(i => i.Title == "Decisions: Budget");
        ActionDescriptor play = Assert.Single(actions.GetRowActions(decisions, decisions.Rows[0]));
        Assert.Equal("Play from 1:02:03", play.Label);
        play.Command!.Execute(null);
        Assert.Equal((audio.Id, new TimeSpan(1, 2, 3)), (played!.Value.Card.Id, played.Value.At));
        var tasks = (StructuredListElementViewModel)harness.Board.Items.Single(i => i.ItemType == CanvasItemType.TaskList);
        Assert.Empty(actions.GetRowActions(tasks, tasks.Rows[0])); // no time, no button

        await harness.Board.UndoAsync();
        Assert.Equal(audio.Id, Assert.Single(await harness.Items.GetByBoardIdAsync(audio.BoardId)).Id);
    }

    [Fact]
    public async Task OnANewPad_ThePageGetsACopyOfTheRecording()
    {
        await using PadWorkspaceHarness harness = await PadWorkspaceHarness.CreateAsync();
        CanvasItem card = await TaskStepsTests.CardAsync(harness, CanvasItemType.Text, "Notes", "x");
        string source = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.wav");
        await File.WriteAllBytesAsync(source, [1, 2, 3]);
        string file = await harness.Vault.CopyFileToVaultAsync(card.BoardId, source);
        File.Delete(source);
        CanvasItem audio = CanvasItem.Create(card.BoardId, CanvasItemType.Audio, "Budget", CanvasRect.Create(500, 0, 300, 200), StorageMode.VaultManaged, harness.Clock.UtcNow, filePath: file);
        await harness.Items.SaveAsync(audio);
        Board other = await harness.CreatePadAsync("Other");
        await harness.Main.InitializeAsync();
        await harness.Main.OpenPadAsync(other.Id);
        await harness.Main.OpenPadAsync(card.BoardId);
        var window = new ProposalViewModel(Feature(harness).For(harness.Board.Items.Single(i => i.Id == audio.Id)));

        await window.AskAsync();
        window.Options[0].IsOn = true;
        await window.AcceptCommand.ExecuteAsync();

        Board pad = harness.Board.ActiveBoard!;
        Assert.Equal("Meeting: Budget", pad.Title);
        Assert.Equal(2, (await harness.Items.GetByBoardIdAsync(card.BoardId)).Count);
        IReadOnlyList<CanvasItem> cards = await harness.Items.GetByBoardIdAsync(pad.Id);
        CanvasItem copy = cards.Single(c => c.ItemType == CanvasItemType.Audio);
        Assert.NotEqual(audio.FilePath, copy.FilePath);
        Assert.True(harness.Vault.FileExists(copy.FilePath!));
        Assert.All(cards.Where(c => c != copy), c => Assert.Equal(copy.Id, MeetingTime.AudioOf(c.Metadata)));
        Assert.Equal(3, (await harness.ReloadConnectionsAsync(pad.Id)).Count);
    }

    [Theory]
    [InlineData("Take the hall (1:05)", 65)]
    [InlineData("Take the hall (Omar) (1:00:05)", 3605)]
    [InlineData("Take the hall (1:05) today", null)]
    [InlineData("Take the hall (Omar, Thu 31 Dec 2026 17:00)", null)]
    public void Time_IsReadFromTheEndOfARow(string row, int? seconds) =>
        Assert.Equal(seconds, (int?)MeetingTime.Read(row)?.TotalSeconds);

    [Fact]
    public async Task PlayFrom_OpensThePreview_AtTheMoment_Once()
    {
        await using PadWorkspaceHarness harness = await PadWorkspaceHarness.CreateAsync();
        await TaskStepsTests.CardAsync(harness, CanvasItemType.Audio, "Budget", string.Empty);
        QuickPreviewViewModel preview = harness.Main.Preview;
        CanvasItemViewModel audio = harness.Board.Items.Single();

        preview.PlayFrom(audio, 65);
        Assert.True(preview.IsOpen);
        Assert.Equal(65, preview.TakeStart());
        Assert.Null(preview.TakeStart());

        preview.PlayFrom(audio, 65);
        preview.Open(audio);
        Assert.Null(preview.StartAtSeconds); // a plain open starts at the beginning
    }

    private static MeetingPageProposal Feature(PadWorkspaceHarness harness) => new(new Fixed(), harness.Items, harness.Main, harness.Vault, harness.Clock);

    private sealed class Steps : List<string>, IProgress<string>
    {
        public void Report(string value) => Add(value);
    }

    private sealed class Fixed : IMeetingPagePort
    {
        public Task<AiResult<IReadOnlyList<MeetingItem>>> WriteAsync(string audioPath, IProgress<string>? progress = null, CancellationToken ct = default) =>
            Task.FromResult(AiResult<IReadOnlyList<MeetingItem>>.Ok(
            [
                new(MeetingItemKind.Point, "The hall costs too much", null, null, TimeSpan.FromSeconds(60)),
                new(MeetingItemKind.Point, "There was cake", null, null, null),
                new(MeetingItemKind.Decision, "Take the small hall", null, null, new TimeSpan(1, 2, 3)),
                new(MeetingItemKind.Task, "Sign the contract", "Omar", "Thursday", null)
            ]));
    }

    /// <summary>A speech model that heard one sentence a minute; null: none is installed.</summary>
    private sealed class Speech(string[]? said, Action? onListen = null) : ISpatialAudioWorkflowPort
    {
        public Task<AiResult<IReadOnlyList<TimestampedTranscriptSegment>>> TranscribeWithTimestampsAsync(string audioFilePath, CancellationToken ct = default)
        {
            onListen?.Invoke();
            return Task.FromResult(said is null
                ? AiResult<IReadOnlyList<TimestampedTranscriptSegment>>.NotConfigured("Install a speech model.")
                : AiResult<IReadOnlyList<TimestampedTranscriptSegment>>.Ok([.. said.Select((text, i) => new TimestampedTranscriptSegment(i, i * 60, (i * 60) + 50, text))]));
        }

        public Task<AiResult<IReadOnlyList<SplitAudioSegmentResult>>> SplitAudioBySilenceAsync(Guid boardId, string audioFilePath, double minSilenceSeconds = 0.6, double maxSegmentSeconds = 45, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<AiResult<SubtitleExportResult>> GenerateSubtitlesAsync(string mediaFilePath, IReadOnlyList<TimestampedTranscriptSegment>? existingSegments = null, bool vtt = false, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<AiResult<SpeechSynthesisResult>> SynthesizeSpeechAsync(Guid boardId, string text, string? languageHint = null, float rate = 1, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<AiResult<IReadOnlyList<AlignedScriptWord>>> AlignAudioToScriptAsync(string audioFilePath, string scriptText, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class Scripted(IdrakAiContext ai, ISpatialAudioWorkflowPort speech, ScriptedChat chat) : IdrakMeetingPageService(ai, speech)
    {
        protected override Task<ProposalChat> OpenAsync(AiRun run) => Task.FromResult<ProposalChat>(chat);
    }
}
