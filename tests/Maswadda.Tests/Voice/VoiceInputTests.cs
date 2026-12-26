using System.Threading.Channels;
using System.Windows.Input;
using Maswadda.App.Services.Voice;
using Maswadda.App.ViewModels;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Maswadda.Application.Services.Voice;
using Maswadda.Ai.Idrak.Voice;
using Maswadda.Domain.Entities;
using Maswadda.Infrastructure;
using Maswadda.Infrastructure.Configuration;
using Maswadda.Tests.Elements;
using Maswadda.Tests.TestDoubles;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Maswadda.Tests.Voice;

[Trait("Category", "Voice")]
public sealed class VoiceInputTests : IDisposable
{
    private const int Rate = 16_000;
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"MaswaddaVoiceTests_{Guid.NewGuid():N}");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch (IOException)
        {
            // Best effort.
        }
    }

    // ---- transcript cleanup ---------------------------------------------------------------------------------------

    [Fact]
    public void TranscriptCleanup_DropsAnnotationsAndSilenceHallucinations()
    {
        Assert.Equal("new note", TranscriptCleanup.Clean("  [BLANK_AUDIO] new   note "));
        Assert.Equal(string.Empty, TranscriptCleanup.Clean("(music)"));
        Assert.Equal(string.Empty, TranscriptCleanup.Clean("Thank you."));
        Assert.Equal(string.Empty, TranscriptCleanup.Clean("ترجمة نانسي قنقر"));
        Assert.Equal(string.Empty, TranscriptCleanup.Clean(" ... "));
        Assert.Equal("مرحبا بكم", TranscriptCleanup.Clean("مرحبا بكم"));
    }

    // ---- confirmation phrases -----------------------------------------------------------------------------------

    [Theory]
    [InlineData("Yes.", VoiceConfirmation.Yes)]
    [InlineData("yes, run it", VoiceConfirmation.Yes)]
    [InlineData("Go ahead!", VoiceConfirmation.Yes)]
    [InlineData("okay", VoiceConfirmation.Yes)]
    [InlineData("نعم", VoiceConfirmation.Yes)]
    [InlineData("نَعَم", VoiceConfirmation.Yes)]
    [InlineData("أيوه", VoiceConfirmation.Yes)]
    [InlineData("نفّذ", VoiceConfirmation.Yes)]
    [InlineData("لا بأس", VoiceConfirmation.Yes)]
    [InlineData("No.", VoiceConfirmation.No)]
    [InlineData("cancel", VoiceConfirmation.No)]
    [InlineData("don't run it", VoiceConfirmation.No)]
    [InlineData("never mind", VoiceConfirmation.No)]
    [InlineData("لا", VoiceConfirmation.No)]
    [InlineData("إلغاء", VoiceConfirmation.No)]
    [InlineData("الغي", VoiceConfirmation.No)]
    [InlineData("yes no", VoiceConfirmation.Unknown)]
    [InlineData("maybe later", VoiceConfirmation.Unknown)]
    [InlineData("", VoiceConfirmation.Unknown)]
    public void ConfirmationParser_ReadsArabicAndEnglishAnswers(string spoken, VoiceConfirmation expected) =>
        Assert.Equal(expected, VoiceConfirmationParser.Parse(spoken));

    // ---- caret insertion ----------------------------------------------------------------------------------------

    [Theory]
    [InlineData("", 0, 0, "Hello world.", "Hello world.", 12)]
    [InlineData("Meeting notes:", 14, 0, "Budget review", "Meeting notes: Budget review", 28)]
    [InlineData("foobar", 3, 0, "x", "foo x bar", 5)]
    [InlineData("call  later", 5, 0, "him", "call him later", 8)]
    [InlineData("see the old plan", 4, 7, "the new", "see the new plan", 11)]
    [InlineData("we need to", 10, 0, "Check the budget.", "we need to check the budget.", 28)]
    [InlineData("Done. ", 6, 0, "Next step", "Done. Next step", 15)]
    [InlineData("(", 1, 0, "note", "(note", 5)]
    [InlineData("I said", 6, 0, "I agree", "I said I agree", 14)]
    [InlineData("مرحبا", 5, 0, "بكم", "مرحبا بكم", 9)]
    public void DictationInsertion_AddsSpacesOnlyWhereNeeded(string text, int caret, int selection, string phrase, string expected, int caretAfter)
    {
        DictationEdit edit = DictationTextInsertion.Compute(text, caret, selection, phrase);
        Assert.Equal(expected, edit.ApplyTo(text));
        Assert.Equal(caretAfter, edit.CaretAfter);
    }

    [Fact]
    public void DictationInsertion_ContinuedDictationKeepsSingleSpaces()
    {
        string text = "foobar";
        int caret = 3;
        foreach (string phrase in new[] { "one", "two" })
        {
            DictationEdit edit = DictationTextInsertion.Compute(text, caret, 0, phrase);
            text = edit.ApplyTo(text);
            caret = edit.CaretAfter;
        }

        Assert.Equal("foo one two bar", text);
        Assert.True(DictationTextInsertion.Compute("abc", 1, 0, "   ").IsEmpty);
    }

    // ---- routing ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Router_RunsExactAndFuzzyMatches_IgnoringFillerAndArabicForms()
    {
        var actions = new FakeActions();
        var router = new VoiceCommandRouter(actions, NullLogger<VoiceCommandRouter>.Instance);

        VoiceCommandOutcome exact = await router.RouteAsync("Please fit to screen.");
        Assert.Equal(VoiceCommandOutcomeKind.Executed, exact.Kind);
        Assert.Equal(new[] { "fit" }, actions.Ran);

        VoiceCommandOutcome arabic = await router.RouteAsync("مُلاحظة جديدة من فضلك");
        Assert.Equal(VoiceCommandOutcomeKind.Executed, arabic.Kind);
        Assert.Equal("note", actions.Ran[^1]);

        VoiceCommandOutcome typo = await router.RouteAsync("exports png");
        Assert.Equal(VoiceCommandOutcomeKind.Executed, typo.Kind);
        Assert.Equal("export", actions.Ran[^1]);
    }

    [Fact]
    public async Task Router_AsksBeforeRunningACloseMatch_AndHonoursYesAndNo()
    {
        var actions = new FakeActions();
        var router = new VoiceCommandRouter(actions, NullLogger<VoiceCommandRouter>.Instance);

        VoiceCommandOutcome close = await router.RouteAsync("new text");
        Assert.Equal(VoiceCommandOutcomeKind.NeedsConfirmation, close.Kind);
        Assert.Equal("note", close.Action!.Id);
        Assert.Empty(actions.Ran);

        VoiceCommandOutcome no = await router.ConfirmAsync(close, run: false);
        Assert.Equal(VoiceCommandOutcomeKind.Cancelled, no.Kind);
        Assert.Empty(actions.Ran);

        VoiceCommandOutcome yes = await router.ConfirmAsync(close, run: true);
        Assert.Equal(VoiceCommandOutcomeKind.Executed, yes.Kind);
        Assert.Equal(new[] { "note" }, actions.Ran);
    }

    [Fact]
    public void WordsThePlannerCannotPlan_OpenQuickOpen_OnTheUiThread() => ElementScreen.OnUi(async () =>
    {
        int ui = Environment.CurrentManagedThreadId;
        var quickOpen = new FakeQuickOpen();
        var router = new VoiceCommandRouter(new FakeActions(), NullLogger<VoiceCommandRouter>.Instance, new FailingPlanner(), quickOpen);
        Assert.Equal(VoiceCommandOutcomeKind.OpenedQuickOpen, (await router.RouteAsync("quarterly roadmap")).Kind);
        Assert.Equal(ui, quickOpen.Thread);
    });

    [Fact]
    public async Task Router_FallsBackToThePlanner_ThenToQuickOpen()
    {
        var actions = new FakeActions();
        var quickOpen = new FakeQuickOpen();
        var planner = new FakePlanner();
        var router = new VoiceCommandRouter(actions, NullLogger<VoiceCommandRouter>.Instance, planner, quickOpen);

        // Not an action: the planner previews a plan, which runs only after "yes".
        VoiceCommandOutcome planned = await router.RouteAsync("group all the red cards into a frame");
        Assert.Equal(VoiceCommandOutcomeKind.NeedsConfirmation, planned.Kind);
        Assert.NotNull(planned.Plan);
        Assert.Equal(0, planner.Runs);
        VoiceCommandOutcome ran = await router.ConfirmAsync(planned, run: true);
        Assert.Equal(VoiceCommandOutcomeKind.Executed, ran.Kind);
        Assert.Equal(1, planner.Runs);

        // A sure action match never goes to the planner.
        Assert.Equal(VoiceCommandOutcomeKind.Executed, (await router.RouteAsync("fold all")).Kind);
        Assert.Equal(1, planner.Plans);

        // Without a planner, unmatched words open Quick Open; "open X" searches for X.
        var noPlanner = new VoiceCommandRouter(actions, NullLogger<VoiceCommandRouter>.Instance, quickOpen: quickOpen);
        Assert.Equal(VoiceCommandOutcomeKind.OpenedQuickOpen, (await noPlanner.RouteAsync("open the budget pad")).Kind);
        Assert.Equal("the budget pad", quickOpen.Queries[^1]);
        Assert.Equal(VoiceCommandOutcomeKind.OpenedQuickOpen, (await noPlanner.RouteAsync("quarterly roadmap")).Kind);
        Assert.Equal("quarterly roadmap", quickOpen.Queries[^1]);

        var nowhere = new VoiceCommandRouter(actions, NullLogger<VoiceCommandRouter>.Instance);
        Assert.Equal(VoiceCommandOutcomeKind.NotUnderstood, (await nowhere.RouteAsync("quarterly roadmap")).Kind);
        Assert.Equal(VoiceCommandOutcomeKind.NotUnderstood, (await nowhere.RouteAsync("please")).Kind);
    }

    [Fact]
    public void VoiceHotkey_ParsesChordsAndRejectsPlainKeys()
    {
        VoiceHotkey? hotkey = VoiceHotkey.TryParse("ctrl + shift + space");
        Assert.NotNull(hotkey);
        Assert.Equal(VoiceHotkey.Default, hotkey);
        Assert.Equal("Ctrl+Shift+Space", hotkey!.Display);
        Assert.True(hotkey.Matches(Key.Space, ModifierKeys.Control | ModifierKeys.Shift));
        Assert.False(hotkey.Matches(Key.Space, ModifierKeys.Control));
        Assert.Equal(Key.F9, VoiceHotkey.TryParse("F9")!.Key);
        Assert.Equal(Key.V, VoiceHotkey.TryParse("Alt+V")!.Key);
        Assert.Null(VoiceHotkey.TryParse("Space"));       // would capture typing
        Assert.Null(VoiceHotkey.TryParse("Shift+A"));
        Assert.Null(VoiceHotkey.TryParse("Ctrl+A+B"));
        Assert.Null(VoiceHotkey.TryParse("Ctrl+12"));
        Assert.Equal(VoiceHotkey.Default, VoiceHotkey.ParseOrDefault("nonsense"));
    }

    // ---- the shared service (fake microphone, fake recognizer under Idrak's LiveTranscriber) -------------------------------------------------

    [Fact]
    public async Task VoiceInputService_TranscribesPhrasesInOrder_ThroughCleanupAndMeter()
    {
        var listening = new TaskCompletionSource();
        var mic = new ScriptedMicrophone(Audio.Build(Rate, (0.4, 0), (1.0, 0.30), (1.6, 0), (0.8, 0.45), (1.6, 0))) { Hold = listening.Task };
        var transcriber = new AmplitudeTranscriber();
        var cleanup = new CountingCleanup();
        // Live cleanup is opt-in (Settings > General > Audio); this test turns it on to check it runs.
        var settings = new FakeSettings(AppSettings.Default with { EnableAiFeatures = true, LiveMicCleanup = true });
        var service = new VoiceInputService(mic, transcriber, cleanup, settings, NullLogger<VoiceInputService>.Instance);
        IVoiceSession? announced = null;
        service.SessionStarted += s => announced = s;

        AiResult<IVoiceSession> started = service.Start(new VoiceSessionOptions(VoiceSessionPurpose.Dictation, PartialTranscripts: false));
        Assert.True(started.IsSuccess, started.Message);
        Assert.Same(started.Value, announced);
        var levels = new List<double>();
        started.Value!.Updated += u =>
        {
            if (u.Kind == VoiceUpdateKind.Level)
            {
                lock (levels)
                {
                    levels.Add(u.Level!.RmsFraction);
                }
            }
        };

        listening.SetResult();
        VoiceSessionResult result = await started.Value.Completion.WaitAsync(TimeSpan.FromSeconds(20));

        Assert.Equal(VoiceSessionState.Completed, result.State);
        Assert.Equal(new[] { "first thought", "second thought" }, result.Phrases.Select(p => p.Text));
        Assert.Equal("first thought second thought", result.Text);
        Assert.True(cleanup.Blocks > 0, "live cleanup was not applied");
        Assert.True(cleanup.Flushed);
        Assert.Contains(levels, l => l > 0.5);
        Assert.Equal(VoiceLanguage.Auto, Assert.Single(transcriber.Languages));
        Assert.Equal("en", started.Value.DetectedLanguage);
        Assert.Null(service.ActiveSession);
    }

    [Fact]
    public void VoiceInputService_RefusesHonestly_WhenItCannotRun()
    {
        var settings = new FakeSettings(AppSettings.Default with { EnableAiFeatures = true });
        var noMic = new VoiceInputService(
            new ScriptedMicrophone(available: false),
            new AmplitudeTranscriber(),
            new CountingCleanup(),
            settings,
            NullLogger<VoiceInputService>.Instance);
        AiResult<IVoiceSession> micMissing = noMic.Start(new VoiceSessionOptions(VoiceSessionPurpose.Command));
        Assert.Equal(AiCapabilityStatus.NotConfigured, micMissing.Status);
        Assert.Contains("microphone", micMissing.Message, StringComparison.OrdinalIgnoreCase);

        var noModel = new VoiceInputService(
            new ScriptedMicrophone(Audio.Build(Rate, (0.5, 0))),
            new AmplitudeTranscriber { Readiness = VoiceReadiness.Blocked("No Whisper speech model is installed.", "Download whisper-tiny.") },
            new CountingCleanup(),
            settings,
            NullLogger<VoiceInputService>.Instance);
        AiResult<IVoiceSession> modelMissing = noModel.Start(new VoiceSessionOptions(VoiceSessionPurpose.Dictation));
        Assert.Equal(AiCapabilityStatus.NotConfigured, modelMissing.Status);
        Assert.Contains("whisper-tiny", modelMissing.Message);
    }

    [Fact]
    public async Task VoiceInputService_OneSessionAtATime_CancelDiscards_StopKeepsTheLastWord()
    {
        var mic = new ScriptedMicrophone(Audio.Build(Rate, (0.3, 0), (0.6, 0.3))) { KeepOpen = [1, 2] };
        var settings = new FakeSettings(AppSettings.Default with { EnableAiFeatures = true, LiveMicCleanup = false });
        var service = new VoiceInputService(mic, new AmplitudeTranscriber(), new CountingCleanup(), settings, NullLogger<VoiceInputService>.Instance);

        IVoiceSession first = service.Start(new VoiceSessionOptions(VoiceSessionPurpose.Command)).Value!;
        AiResult<IVoiceSession> second = service.Start(new VoiceSessionOptions(VoiceSessionPurpose.Dictation));
        Assert.False(second.IsSuccess);
        Assert.Contains("already listening", second.Message);

        await mic.Drained.WaitAsync(TimeSpan.FromSeconds(10));
        VoiceSessionResult stopped = await first.StopAsync().WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(VoiceSessionState.Completed, stopped.State);
        Assert.Equal("first thought", stopped.Text); // push-to-talk released while speaking: the word is kept

        IVoiceSession third = service.Start(new VoiceSessionOptions(VoiceSessionPurpose.Dictation)).Value!;
        third.Cancel();
        VoiceSessionResult cancelled = await third.Completion.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(VoiceSessionState.Cancelled, cancelled.State);
        Assert.Empty(cancelled.Phrases);
    }

    [Fact]
    public async Task VoiceInputService_SaysWhenTheMicrophoneSendsOnlySilence()
    {
        var settings = new FakeSettings(AppSettings.Default with { EnableAiFeatures = true, LiveMicCleanup = false });

        // A muted or privacy-blocked microphone delivers exact zeros.
        var muted = new VoiceInputService(new ScriptedMicrophone(new float[Rate * 2]), new AmplitudeTranscriber(), new CountingCleanup(), settings, NullLogger<VoiceInputService>.Instance);
        VoiceSessionResult silent = await muted.Start(new VoiceSessionOptions(VoiceSessionPurpose.Command)).Value!.Completion.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Contains("only silence", silent.Message);

        // A quiet room is not a muted microphone.
        var quiet = new VoiceInputService(new ScriptedMicrophone(Audio.Build(Rate, (2.0, 0))), new AmplitudeTranscriber(), new CountingCleanup(), settings, NullLogger<VoiceInputService>.Instance);
        VoiceSessionResult nothing = await quiet.Start(new VoiceSessionOptions(VoiceSessionPurpose.Command)).Value!.Completion.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal("No speech was heard.", nothing.Message);
    }

    [Fact]
    public async Task VoiceInputService_StopAfterFirstPhrase_EndsACommandAtItsPause()
    {
        var mic = new ScriptedMicrophone(Audio.Build(Rate, (0.3, 0), (0.8, 0.30), (1.4, 0), (0.8, 0.45), (1.4, 0)));
        var settings = new FakeSettings(AppSettings.Default with { EnableAiFeatures = true });
        var service = new VoiceInputService(mic, new AmplitudeTranscriber(), new CountingCleanup(), settings, NullLogger<VoiceInputService>.Instance);

        IVoiceSession session = service.Start(new VoiceSessionOptions(VoiceSessionPurpose.Command, StopAfterFirstPhrase: true)).Value!;
        VoiceSessionResult result = await session.Completion.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal("first thought", result.Text);
    }

    [Theory]
    [InlineData(6.0, null)]
    [InlineData(null, 3.0)]
    public async Task VoiceInputService_StopsByItself_WhenNothingIsSaid_OrAtTheLimit(double? quiet, double? limit)
    {
        var mic = new ScriptedMicrophone { EndlessQuiet = true };
        var settings = new FakeSettings(AppSettings.Default with { EnableAiFeatures = true, LiveMicCleanup = false });
        var service = new VoiceInputService(mic, new AmplitudeTranscriber(), new CountingCleanup(), settings, NullLogger<VoiceInputService>.Instance);

        IVoiceSession session = service.Start(new VoiceSessionOptions(
            VoiceSessionPurpose.Command,
            NoSpeechTimeout: quiet is { } q ? TimeSpan.FromSeconds(q) : null,
            MaxDuration: limit is { } m ? TimeSpan.FromSeconds(m) : null)).Value!;
        VoiceSessionResult result = await session.Completion.WaitAsync(TimeSpan.FromSeconds(20));

        Assert.Equal(VoiceSessionState.Completed, result.State);
        Assert.Equal("No speech was heard.", result.Message);
    }

    [Fact]
    public async Task VoiceInputService_SaysWhy_WhenTheTranscriberFails()
    {
        var settings = new FakeSettings(AppSettings.Default with { EnableAiFeatures = true, LiveMicCleanup = false });
        var service = new VoiceInputService(
            new ScriptedMicrophone { EndlessQuiet = true }, new FailingTranscriber(), new CountingCleanup(), settings, NullLogger<VoiceInputService>.Instance);

        VoiceSessionResult result = await service.Start(new VoiceSessionOptions(VoiceSessionPurpose.Dictation)).Value!.Completion.WaitAsync(TimeSpan.FromSeconds(20));

        Assert.Equal(VoiceSessionState.Failed, result.State);
        Assert.Equal("Speech recognition failed: test.", result.Message);
    }

    [Fact]
    public async Task WithoutIdrak_VoiceInputSaysPlainlyWhyItCannotRun()
    {
        var services = new ServiceCollection();
        Maswadda.Infrastructure.Media.VoiceInputServiceCollectionExtensions.AddMaswaddaVoiceInput(services);
        await using ServiceProvider sp = services.BuildServiceProvider();
        ILiveTranscriptionPort port = sp.GetRequiredService<ILiveTranscriptionPort>();

        VoiceReadiness readiness = port.CheckReadiness();

        Assert.False(readiness.CanRun);
        Assert.Contains("Idrak's live transcription", readiness.Message);
        Assert.Throws<LiveTranscriptionException>(() => port.TranscribeAsync(AsyncEnumerable.Empty<byte[]>(), Rate, 1, VoiceLanguage.Auto));
    }

    // ---- L2.14 live dictation → cards, now on the shared service ------------------------------------------------

    [Fact]
    public async Task LiveDictationToCards_RunsThroughTheSharedVoiceService()
    {
        Directory.CreateDirectory(_tempRoot);
        var storage = new MaswaddaStorageOptions { DataDirectory = Path.Combine(_tempRoot, "Data") };
        var clipboard = new FakeClipboardPort();
        var services = new ServiceCollection();
        services.AddMaswaddaInfrastructure(storage);
        services.AddSingleton<IClipboardPort>(clipboard);
        await using ServiceProvider sp = services.BuildServiceProvider();
        await sp.InitializeMaswaddaStorageAsync();

        ISettingsService settings = sp.GetRequiredService<ISettingsService>();
        await settings.SaveAsync(AppSettings.Default with { EnableAiFeatures = true });
        var bus = new SyncBus();
        var clock = new FakeDateTimeProvider();
        var shell = new FakeShellLauncher();
        IOperationTracker ops = sp.GetRequiredService<IOperationTracker>();
        NotificationCenterViewModel notifications = new(bus, clipboard, clock, settings, NullLogger<NotificationCenterViewModel>.Instance);
        BoardWorkspaceService workspace = sp.GetRequiredService<BoardWorkspaceService>();
        using QuickPreviewViewModel preview = new(sp.GetRequiredService<QuickPreviewResolver>(), shell, settings, bus, notifications, NullLogger<QuickPreviewViewModel>.Instance);
        using BoardViewModel board = new(
            workspace,
            sp.GetRequiredService<ItemCaptureService>(),
            sp.GetRequiredService<SpatialSelectionService>(),
            sp.GetRequiredService<IVaultStorageService>(),
            shell,
            clock,
            settings,
            ops,
            bus,
            notifications,
            preview,
            NullLogger<BoardViewModel>.Instance);
        Board pad = await workspace.CreateBoardAsync("Voice pad");
        board.LoadSnapshot((await workspace.LoadBoardAsync(pad.Id))!);

        // The real service, with a microphone that "says" two phrases separated by a pause.
        var mic = new ScriptedMicrophone(Audio.Build(Rate, (0.4, 0), (1.0, 0.30), (1.6, 0), (0.8, 0.45), (1.6, 0)));
        var voice = new VoiceInputService(mic, new AmplitudeTranscriber(), sp.GetRequiredService<ILiveAudioCleanupPort>(), settings, NullLogger<VoiceInputService>.Instance);
        SettingsViewModel settingsVm = new(settings, sp.GetRequiredService<IAiCapabilities>(), shell, bus, notifications, NullLogger<SettingsViewModel>.Instance);
        using AiWorkbenchViewModel workbench = new(
            settings, sp.GetRequiredService<IAiCapabilities>(), ops, clipboard, bus, notifications, board, settingsVm,
            NullLogger<AiWorkbenchViewModel>.Instance, voiceInput: voice);

        await ((AsyncRelayCommand)workbench.ToggleLiveDictationCommand).ExecuteAsync(null).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(1, mic.Opened);
        Assert.Contains(board.Items, i => i.TextContent == "first thought" && i.Title == "Dictation #1");
        Assert.Contains(board.Items, i => i.TextContent == "second thought" && i.Title == "Dictation #2");
        Assert.Contains(board.Connections, c => c.Label == "Next");
        Assert.Equal("Completed 2 card(s)", workbench.LiveDictationStatusText);
        Assert.False(workbench.IsLiveDictating);
    }

    // ---- the UI controller: hotkey → dictation into the focused field, voice command with spoken yes ------------

    [Fact]
    public async Task VoiceInputViewModel_DictatesIntoTheFocusedField_AndConfirmsCommandsByVoice()
    {
        var settings = new FakeSettings(AppSettings.Default with { EnableAiFeatures = true });
        var mic = new ScriptedMicrophone(
            Audio.Build(Rate, (0.3, 0), (0.8, 0.30), (1.2, 0)),   // dictation: "first thought" (mic held open)
            Audio.Build(Rate, (0.3, 0), (0.8, 0.60), (1.2, 0)),   // command: "new text" (close, needs a yes)
            Audio.Build(Rate, (0.3, 0), (0.5, 0.75), (1.2, 0)))   // confirmation: "نعم"
        {
            KeepOpen = [1],
            WaitsForSpeak = true
        };
        var service = new VoiceInputService(mic, new AmplitudeTranscriber(), new CountingCleanup(), settings, NullLogger<VoiceInputService>.Instance);
        var actions = new FakeActions();
        var router = new VoiceCommandRouter(actions, NullLogger<VoiceCommandRouter>.Instance);
        var notifications = new FakeNotifications();
        using var vm = new VoiceInputViewModel(service, router, settings, new SyncBus(), notifications, NullLogger<VoiceInputViewModel>.Instance);
        service.SessionStarted += _ => mic.Speak(); // after the view model's own handler
        var field = new FakeTarget("Meeting:");

        // Push-to-talk into the focused field: the phrase goes in at the caret at its pause; releasing the key finishes.
        Assert.True(vm.OnHotkeyDown(field, isRepeat: false));
        Assert.True(vm.IsDictatingInto(field));
        Assert.True(vm.OnHotkeyDown(field, isRepeat: true)); // key repeat is swallowed, not a second session
        await WaitUntilAsync(() => field.Text == "Meeting: first thought");
        vm.OnHotkeyUp();
        await WaitUntilAsync(() => service.ActiveSession is null && !vm.IsDictatingInto(field));
        Assert.Equal("Meeting: first thought", field.Text);

        // No field focused: the hotkey listens for a command; a close match asks, and "نعم" runs it.
        Assert.True(vm.OnHotkeyDown(null, isRepeat: false));
        await WaitUntilAsync(() => actions.Ran.Count == 1, TimeSpan.FromSeconds(30));
        Assert.Equal(new[] { "note" }, actions.Ran);
        await WaitUntilAsync(() => vm.Kind == VoiceIndicatorKind.Done);
        Assert.Contains("New Text Note", vm.Title);
        Assert.Equal(3, mic.Opened);
    }

    [Fact]
    public void VoiceInputViewModel_ShowsTheCantRunReason()
    {
        var settings = new FakeSettings(AppSettings.Default with { EnableAiFeatures = false });
        var service = new VoiceInputService(
            new ScriptedMicrophone(),
            new AmplitudeTranscriber { Readiness = VoiceReadiness.Blocked("Voice input needs the local AI features, which are off.", "Turn on AI in Settings.") },
            new CountingCleanup(),
            settings,
            NullLogger<VoiceInputService>.Instance);
        var notifications = new FakeNotifications();
        using var vm = new VoiceInputViewModel(service, new VoiceCommandRouter(new FakeActions(), NullLogger<VoiceCommandRouter>.Instance), settings, new SyncBus(), notifications, NullLogger<VoiceInputViewModel>.Instance);

        vm.OnHotkeyDown(null, isRepeat: false);

        Assert.Equal(VoiceIndicatorKind.Error, vm.Kind);
        Assert.Contains("AI features", vm.Detail);
        Assert.Contains(notifications.Messages, m => m.Contains("Turn on AI"));
        Assert.NotNull(vm.CantRunReason());
    }

    // ---- opt-in: the real Whisper model on a real speech recording ----------------------------------------------

    /// <summary>
    /// Runs the whole pipeline (session, Idrak live cleanup, Idrak's live transcription with Whisper) on a
    /// spoken 16 kHz mono WAV. Opt-in: set MASWADDA_VOICE_TEST_WAV (the recording), MASWADDA_VOICE_TEST_MODELS (a folder
    /// with whisper-tiny or whisper-base) and MASWADDA_VOICE_TEST_EXPECT (a word that must be heard).
    /// </summary>
    [Fact]
    public async Task RealWhisper_TranscribesASpokenRecording_ThroughTheWholePipeline()
    {
        string? wav = Environment.GetEnvironmentVariable("MASWADDA_VOICE_TEST_WAV");
        string? models = Environment.GetEnvironmentVariable("MASWADDA_VOICE_TEST_MODELS");
        string? expect = Environment.GetEnvironmentVariable("MASWADDA_VOICE_TEST_EXPECT");
        if (string.IsNullOrWhiteSpace(wav) || !File.Exists(wav) || string.IsNullOrWhiteSpace(models) || !Directory.Exists(models))
        {
            return; // needs a recording and a local Whisper model
        }

        Directory.CreateDirectory(_tempRoot);
        var services = new ServiceCollection();
        services.AddMaswaddaInfrastructure(new MaswaddaStorageOptions { DataDirectory = Path.Combine(_tempRoot, "Data") });
        services.AddSingleton<IClipboardPort>(new FakeClipboardPort());
        Maswadda.Ai.Idrak.DependencyInjection.AddMaswaddaIdrakAi(services);
        await using ServiceProvider sp = services.BuildServiceProvider();
        await sp.InitializeMaswaddaStorageAsync();
        ISettingsService settings = sp.GetRequiredService<ISettingsService>();
        await settings.SaveAsync(AppSettings.Default with { EnableAiFeatures = true, IdrakModelsDirectory = models, LiveDictationSilenceSeconds = 0.8 });

        ILiveTranscriptionPort transcriber = sp.GetRequiredService<ILiveTranscriptionPort>();
        Assert.IsType<IdrakLiveTranscriber>(transcriber);
        Assert.True(transcriber.CheckReadiness().CanRun, transcriber.CheckReadiness().Describe());

        float[] speech = Audio.ReadWav16kMono(wav);
        float[] padded = [.. new float[Rate / 2], .. speech, .. new float[Rate * 2]];
        var service = new VoiceInputService(
            new ScriptedMicrophone(padded),
            transcriber,
            sp.GetRequiredService<ILiveAudioCleanupPort>(),
            settings,
            NullLogger<VoiceInputService>.Instance);
        IVoiceSession session = service.Start(new VoiceSessionOptions(VoiceSessionPurpose.Dictation, PartialTranscripts: false)).Value!;
        VoiceSessionResult result = await session.Completion.WaitAsync(TimeSpan.FromMinutes(3));

        Assert.Equal(VoiceSessionState.Completed, result.State);
        Assert.False(string.IsNullOrWhiteSpace(result.Text), result.Message);
        if (!string.IsNullOrWhiteSpace(expect))
        {
            Assert.Contains(expect, result.Text, StringComparison.OrdinalIgnoreCase);
        }

        File.WriteAllText(Path.Combine(Path.GetDirectoryName(wav)!, "voice-test-result.txt"), $"{result.Text}\n{string.Join("\n", result.Phrases.Select(p => $"{p.StartSeconds:0.00}-{p.EndSeconds:0.00} [{p.Language}] {p.Text}"))}");
    }

    // ---- helpers ------------------------------------------------------------------------------------------------

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan? timeout = null)
    {
        DateTime until = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(20));
        while (!condition())
        {
            if (DateTime.UtcNow > until)
            {
                throw new TimeoutException("The condition was not met in time.");
            }

            await Task.Delay(20);
        }
    }

    /// <summary>Synthetic speech: tone bursts (amplitude marks the phrase) over a faint noise floor.</summary>
    private static class Audio
    {
        public static float[] Build(int rate, params (double Seconds, double Amplitude)[] parts) => Build(rate, 0.002f, parts);

        /// <summary>Reads a 16 kHz mono 16-bit PCM WAV (any chunk layout).</summary>
        public static float[] ReadWav16kMono(string path)
        {
            byte[] bytes = File.ReadAllBytes(path);
            int at = 12;
            int channels = 1;
            while (at + 8 <= bytes.Length)
            {
                string id = System.Text.Encoding.ASCII.GetString(bytes, at, 4);
                int size = BitConverter.ToInt32(bytes, at + 4);
                if (id == "fmt ")
                {
                    channels = BitConverter.ToInt16(bytes, at + 10);
                    Assert.Equal(Rate, BitConverter.ToInt32(bytes, at + 12));
                }
                else if (id == "data")
                {
                    var audio = new Idrak.Audio.Abstractions.AudioData(bytes.AsSpan(at + 8, Math.Min(size, bytes.Length - at - 8)).ToArray(), channels, Rate);
                    float[] mono = new float[audio.Length];
                    audio.ToMono(mono);
                    return mono;
                }

                at += 8 + size + (size % 2);
            }

            throw new InvalidDataException("No data chunk.");
        }

        private static float[] Build(int rate, float noise, params (double Seconds, double Amplitude)[] parts)
        {
            var random = new Random(7);
            var samples = new List<float>();
            foreach ((double seconds, double amplitude) in parts)
            {
                int count = (int)(seconds * rate);
                for (int i = 0; i < count; i++)
                {
                    double tone = amplitude * Math.Sin(2 * Math.PI * 220 * i / rate);
                    samples.Add((float)(tone + ((random.NextDouble() * 2) - 1) * noise));
                }
            }

            return [.. samples];
        }
    }

    /// <summary>A microphone that plays scripted audio, one script per Open, as 50 ms PCM blocks.</summary>
    private sealed class ScriptedMicrophone(params float[][] scripts) : IMicrophoneCapturePort
    {
        private readonly Queue<float[]> _scripts = new(scripts);
        private readonly bool _available = true;
        private readonly TaskCompletionSource _drained = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ScriptedMicrophone(bool available)
            : this()
        {
            _available = available;
        }

        public IReadOnlyList<string> GetMicrophoneNames() => [];

        public int Opened { get; private set; }

        /// <summary>Opens (1-based) whose stream stays open after the script, like a live microphone, until stopped.</summary>
        public HashSet<int> KeepOpen { get; init; } = [];

        /// <summary>After the script, keep delivering a quiet room until the stream is closed.</summary>
        public bool EndlessQuiet { get; init; }

        /// <summary>The script starts only after this, so a test can listen to the session first.</summary>
        public Task Hold { get; init; } = Task.CompletedTask;

        /// <summary>Each script waits for its own <see cref="Speak"/>, as nobody speaks before the session shows that it listens.</summary>
        public bool WaitsForSpeak { get; init; }

        private Action? _speak;

        public void Speak() => _speak?.Invoke();

        public Task Drained => _drained.Task;

        public MicrophoneAvailability CheckAvailability() =>
            _available ? new MicrophoneAvailability(true, 1) : MicrophoneAvailability.Unavailable("No microphone was found.");

        public IMicrophoneStream Open(MicrophoneCaptureOptions options)
        {
            Opened++;
            float[] script = _scripts.Count > 0 ? _scripts.Dequeue() : [];
            var stream = new Stream();
            if (WaitsForSpeak)
            {
                int spoken = Opened;
                _speak = () => Play(stream, script, spoken);
            }
            else if (Hold.IsCompleted)
            {
                Play(stream, script, Opened);
            }
            else
            {
                int opened = Opened;
                _ = Hold.ContinueWith(_ => Play(stream, script, opened), TaskScheduler.Default);
            }

            return stream;
        }

        private void Play(Stream stream, float[] script, int opened)
        {
            int block = Rate / 20;
            for (int i = 0; i < script.Length; i += block)
            {
                stream.Channel.Writer.TryWrite(Pcm16.FromFloats(script.AsSpan(i, Math.Min(block, script.Length - i))));
            }

            if (EndlessQuiet)
            {
                _ = Task.Run(async () =>
                {
                    byte[] quiet = Pcm16.FromFloats(Audio.Build(Rate, (0.05, 0)));
                    while (stream.Channel.Writer.TryWrite(quiet))
                    {
                        await Task.Delay(1);
                    }
                });
            }
            else if (!KeepOpen.Contains(opened))
            {
                stream.Channel.Writer.TryComplete();
            }

            _ = WatchDrainAsync(stream);
        }

        private async Task WatchDrainAsync(Stream stream)
        {
            while (stream.Channel.Reader.Count > 0)
            {
                await Task.Delay(10);
            }

            await Task.Delay(50);
            _drained.TrySetResult();
        }

        private sealed class Stream : IMicrophoneStream
        {
            public Channel<byte[]> Channel { get; } = System.Threading.Channels.Channel.CreateUnbounded<byte[]>();

            public int SampleRate => Rate;

            public int Channels => 1;

            public ChannelReader<byte[]> Blocks => Channel.Reader;

            public void Dispose() => Channel.Writer.TryComplete();
        }
    }

    /// <summary>"Whisper" for tests: the loudest sample tells which phrase was spoken. Idrak's real LiveTranscriber runs over it.</summary>
    private sealed class AmplitudeTranscriber : ILiveTranscriptionPort
    {
        public VoiceReadiness Readiness { get; init; } = VoiceReadiness.Ready("Test transcriber.");

        public List<VoiceLanguage> Languages { get; } = [];

        public VoiceReadiness CheckReadiness() => Readiness;

        public IAsyncEnumerable<LiveTranscriptionUpdate> TranscribeAsync(IAsyncEnumerable<byte[]> pcm16Blocks, int sampleRate, int channels, VoiceLanguage language, CancellationToken ct = default)
        {
            Languages.Add(language);
            var recognizer = new ScriptedRecognizer((audio, _) => audio.Samples.Max(Math.Abs) switch
            {
                > 0.7f => ("نعم", "ar"),
                > 0.55f => ("new text", "en"),
                > 0.4f => ("second thought", "en"),
                > 0.2f => ("first thought", "en"),
                _ => ("Thank you.", "en") // a silence hallucination, which the cleanup drops
            });
            return IdrakLiveTranscriber.TranscribeAsync(recognizer, "test", AppSettings.Default with { LiveDictationSilenceSeconds = 0.8 }, pcm16Blocks, sampleRate, channels, language, ct);
        }
    }

    private sealed class FailingTranscriber : ILiveTranscriptionPort
    {
        public VoiceReadiness CheckReadiness() => VoiceReadiness.Ready("Test transcriber.");

        public IAsyncEnumerable<LiveTranscriptionUpdate> TranscribeAsync(IAsyncEnumerable<byte[]> pcm16Blocks, int sampleRate, int channels, VoiceLanguage language, CancellationToken ct = default) =>
            throw new LiveTranscriptionException("Speech recognition failed: test.");
    }

    private sealed class CountingCleanup : ILiveAudioCleanupPort
    {
        public int Blocks { get; private set; }

        public bool Flushed { get; private set; }

        public string DefaultChain => "test";

        public AiResult<IPcmBlockProcessor> Open(int sampleRate, int channels, string? chain = null) =>
            AiResult<IPcmBlockProcessor>.Ok(new Processor(this, sampleRate, channels));

        private sealed class Processor(CountingCleanup owner, int rate, int channels) : IPcmBlockProcessor
        {
            private byte[] _held = [];

            public int SampleRate => rate;

            public int Channels => channels;

            public string Chain => "test";

            // Holds back one block, like a stage with look-ahead.
            public byte[] Process(ReadOnlySpan<byte> pcm16)
            {
                owner.Blocks++;
                byte[] output = _held;
                _held = pcm16.ToArray();
                return output;
            }

            public byte[] Flush()
            {
                owner.Flushed = true;
                byte[] output = _held;
                _held = [];
                return output;
            }

            public void Dispose()
            {
            }
        }
    }

    private sealed class FakeActions : IVoiceActionSource
    {
        public List<string> Ran { get; } = [];

        public IReadOnlyList<VoiceActionCandidate> GetActions() =>
        [
            new("note", "New Text Note", ["new note", "ملاحظة جديدة"], () => Ran.Add("note")),
            new("fit", "Fit All Elements to Screen", ["fit to screen", "zoom to fit"], () => Ran.Add("fit")),
            new("export", "Export Scratchpad as PNG Image", ["export png", "export image"], () => Ran.Add("export")),
            new("fold", "Fold All Elements", ["fold all", "collapse all"], () => Ran.Add("fold")),
            new("hidden", "Never Available", ["never"], () => Ran.Add("hidden"), CanExecute: () => false)
        ];
    }

    private sealed class FakeQuickOpen : IVoiceQuickOpenPort
    {
        public List<string> Queries { get; } = [];

        public int Thread { get; private set; }

        public void OpenWithQuery(string query)
        {
            Queries.Add(query);
            Thread = Environment.CurrentManagedThreadId;
        }
    }

    private sealed class FailingPlanner : IVoiceCommandPlanner
    {
        public bool IsAvailable => true;

        public async Task<AiResult<VoiceCommandPlan>> PlanAsync(string request, CancellationToken ct = default)
        {
            await Task.Delay(20, ct).ConfigureAwait(false);
            return AiResult<VoiceCommandPlan>.Fail("No plan.");
        }
    }

    private sealed class FakePlanner : IVoiceCommandPlanner
    {
        public int Plans { get; private set; }

        public int Runs { get; private set; }

        public bool IsAvailable => true;

        public Task<AiResult<VoiceCommandPlan>> PlanAsync(string request, CancellationToken ct = default)
        {
            Plans++;
            return Task.FromResult(AiResult<VoiceCommandPlan>.Ok(new VoiceCommandPlan(
                "Put 3 red cards in a new frame",
                ["Create frame", "Move 3 cards"],
                _ =>
                {
                    Runs++;
                    return Task.FromResult<string?>(null);
                })));
        }
    }

    private sealed class FakeTarget(string text) : IDictationTarget
    {
        public string Text { get; private set; } = text;

        public int Caret { get; private set; } = text.Length;

        public string Name => "Test field";

        public object Identity => this;

        public bool IsAvailable => true;

        public void Insert(string phrase)
        {
            DictationEdit edit = DictationTextInsertion.Compute(Text, Caret, 0, phrase);
            Text = edit.ApplyTo(Text);
            Caret = edit.CaretAfter;
        }
    }

    private sealed class FakeSettings(AppSettings initial) : ISettingsService
    {
        public AppSettings Current { get; private set; } = initial;

        public event Action<AppSettings>? SettingsChanged;

        public Task<AppSettings> LoadAsync(CancellationToken ct = default) => Task.FromResult(Current);

        public Task SaveAsync(AppSettings settings, CancellationToken ct = default)
        {
            Current = settings;
            SettingsChanged?.Invoke(settings);
            return Task.CompletedTask;
        }

        public Task<AppSettings> ResetToDefaultsAsync(CancellationToken ct = default) => Task.FromResult(Current = AppSettings.Default);
    }

    private sealed class FakeNotifications : INotificationCenter
    {
        public List<string> Messages { get; } = [];

        public void Publish(string title, string message, ToastSeverity severity = ToastSeverity.Info, NotificationCategory category = NotificationCategory.System, string? details = null)
        {
            lock (Messages)
            {
                Messages.Add(message);
            }
        }

        public void ReportCrash(string context, Exception exception) => Publish(context, exception.ToString());
    }

    private sealed class SyncBus : IUiDeliveryBus
    {
        private readonly TestThread? _window = TestThread.OfThisTest;

        public void Post<TMessage>(TMessage message) where TMessage : class
        {
        }

        public Task DeliverAsync<TMessage>(TMessage message, CancellationToken ct = default) where TMessage : class => Task.CompletedTask;

        public Task RunOnUiAsync(Action uiAction, CancellationToken ct = default) => _window.DoAsync(uiAction, ct);

        public IDisposable Subscribe<TMessage>(Action<TMessage> handler) where TMessage : class => new Nothing();

        private sealed class Nothing : IDisposable
        {
            public void Dispose()
            {
            }
        }
    }
}
