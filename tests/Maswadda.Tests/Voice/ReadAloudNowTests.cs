using System.Windows;
using System.Windows.Input;
using Maswadda.Ai.Idrak;
using Maswadda.App.Actions;
using Maswadda.App.Services;
using Maswadda.App.ViewModels;
using Maswadda.App.Voice;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Voice;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Infrastructure;
using Maswadda.Infrastructure.Configuration;
using Maswadda.Tests.TestDoubles;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Maswadda.Tests.Voice;

/// <summary>V10: read the selected text or card aloud, and stop with the same command.</summary>
[Trait("Category", "Voice")]
[Collection(SilentSpeakersCollection.Name)]
public sealed class ReadAloudNowTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(20);

    [Fact]
    public async Task SelectedText_IsReadInItsOwnLanguage_AndTheWholeCardWithoutASelection()
    {
        await using PadWorkspaceHarness pad = await PadAsync();
        CanvasItemViewModel card = await CardAsync(pad, "The meeting is on Monday.\nنراجع الخطة كل أسبوع.");
        var reader = new ScriptedReader { FinishAtOnce = true };
        using SpeechPlaybackService player = Player(pad, reader);
        CardTextSelection? selection = new(card, "نراجع الخطة كل أسبوع.");
        ReadAloudNowViewModel readAloud = ReadAloud(pad, player, new Messages(), selection: _ => selection);

        await readAloud.ToggleAsync();
        selection = null;
        await readAloud.ToggleAsync();

        Assert.Equal(("نراجع الخطة كل أسبوع.", "ar"), reader.Asked[0]);
        Assert.Contains("The meeting is on Monday.", reader.Asked[1].Text, StringComparison.Ordinal);
        Assert.Equal("en", reader.Asked[1].Language);
        Assert.Single(pad.Board.Items); // no audio card
    }

    [Fact]
    public async Task TheSameCommand_StopsTheReading()
    {
        await using PadWorkspaceHarness pad = await PadAsync();
        CanvasItemViewModel card = await CardAsync(pad, "A long text.");
        var reader = new ScriptedReader();
        using SpeechPlaybackService player = Player(pad, reader);
        var messages = new Messages();
        ReadAloudNowViewModel readAloud = ReadAloud(pad, player, messages);

        Task reading = readAloud.ToggleAsync();
        Assert.True(SpinWait.SpinUntil(() => player.IsReading, Limit)); // the voice is looked for in the background
        Assert.Equal("Stop Reading", ActionOf(readAloud, card)!.Label);
        await readAloud.ToggleAsync();
        await reading.WaitAsync(Limit);

        Assert.False(player.IsReading);
        Assert.Equal("Read Aloud", ActionOf(readAloud, card)!.Label);
        Assert.Single(reader.Asked);
        Assert.Empty(messages.Texts);
    }

    [Fact]
    public void PressedAgain_WhileTheVoiceIsLookedFor_NothingIsRead() => Elements.ElementScreen.OnUi(async () =>
    {
        await using PadWorkspaceHarness pad = await PadAsync();
        await CardAsync(pad, "A long text.");
        var reader = new ScriptedReader();
        using SpeechPlaybackService player = Player(pad, reader);
        ReadAloudNowViewModel readAloud = ReadAloud(pad, player, new Messages());

        Task reading = readAloud.ToggleAsync();
        await readAloud.ToggleAsync();
        await reading.WaitAsync(Limit);

        Assert.Empty(reader.Asked);
    });

    [Fact]
    public async Task WithoutAVoice_OrAfterAFailure_ItSaysWhy()
    {
        await using PadWorkspaceHarness pad = await PadAsync();
        await CardAsync(pad, "Hello there.");
        var reader = new ScriptedReader { Error = "no output device" };
        using SpeechPlaybackService player = Player(pad, reader);
        var messages = new Messages();

        await ReadAloud(pad, player, messages, new FakeReadiness(VoiceStudyCapability.ReadAloudEnglish)).ToggleAsync();
        Assert.Empty(reader.Asked);
        Assert.Contains("model not installed", Assert.Single(messages.Texts), StringComparison.Ordinal);

        await ReadAloud(pad, player, messages).ToggleAsync();
        Assert.Contains("no output device", messages.Texts[^1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task NothingSelected_EmptyCards_AndSecretCards_AreNotRead()
    {
        await using PadWorkspaceHarness pad = await PadAsync();
        var reader = new ScriptedReader { FinishAtOnce = true };
        using SpeechPlaybackService player = Player(pad, reader);
        var messages = new Messages();
        ReadAloudNowViewModel readAloud = ReadAloud(pad, player, messages);

        await readAloud.ToggleAsync();
        await CardAsync(pad, "   ");
        await readAloud.ToggleAsync();
        CanvasItemViewModel secret = (await pad.Board.CreateElementAtAsync(CanvasItemType.Secret, 400, 0, "Key", "hunter2", enterEditMode: false))!;
        pad.Board.SelectByIds([secret.Id]);
        await readAloud.ToggleAsync();

        Assert.Equal(3, messages.Texts.Count);
        Assert.Contains("Secret", messages.Texts[2], StringComparison.Ordinal);
        Assert.Empty(reader.Asked);
    }

    [Fact]
    public async Task ItIsInTheIdrakMenu_WithAShortcutThatAlwaysWorks()
    {
        await using PadWorkspaceHarness pad = await PadAsync();
        CanvasItemViewModel card = await CardAsync(pad, "Hello there.");
        using SpeechPlaybackService player = Player(pad, new ScriptedReader());

        ActionDescriptor action = ActionOf(ReadAloud(pad, player, new Messages()), card)!;

        Assert.Equal(ActionGroups.Ai, action.Group);
        Assert.Equal(ActionPlacement.Popover | ActionPlacement.CommandPalette, action.Placement);
        Assert.True(action.RequiresAi);
        Assert.Equal("Ctrl+Shift+U", action.Shortcut);
        Assert.Equal(ShortcutCatalog.ReadAloud, ShortcutCatalog.Resolve(Key.U, ModifierKeys.Control | ModifierKeys.Shift, isTyping: true, inCardEditor: true, hasSelection: true)?.Id);
    }

    [Fact]
    public async Task SelectionInACardEditor_IsRememberedForTheMenu_OnlyOnce_AndOnlyForThatCard()
    {
        await using PadWorkspaceHarness pad = await PadAsync();
        CanvasItemViewModel card = await CardAsync(pad, "First. Second.");
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                CardEditorSelection.Register();
                var box = new System.Windows.Controls.TextBox { Text = "First. Second.", SelectionStart = 7, SelectionLength = 7 };
                Maswadda.App.Elements.ElementChrome.SetOwner(box, card);
                void Leave() => box.RaiseEvent(new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, 0, box, null) { RoutedEvent = UIElement.LostKeyboardFocusEvent });

                Leave();
                Assert.Equal(new CardTextSelection(card, "Second."), CardEditorSelection.Take(card));
                Assert.Null(CardEditorSelection.Take(card));
                Leave();
                Assert.Null(CardEditorSelection.Take(null));
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.Null(failure);
    }

    /// <summary>Opt-in: the real MMS voices read a selection of each language, in pieces, into silent speakers.</summary>
    [Fact]
    [Trait("Category", "RealModels")]
    public async Task RealVoices_ReadTheSelection_WithoutAnAudioCard()
    {
        string? models = Environment.GetEnvironmentVariable("MASWADDA_REAL_MODELS_DIR");
        if (string.IsNullOrWhiteSpace(models))
        {
            return;
        }

        string root = Path.Combine(Path.GetTempPath(), $"MaswaddaReadNow_{Guid.NewGuid():N}");
        try
        {
            using var speakers = new SilentSpeakers();
            await using PadWorkspaceHarness pad = await PadAsync();
            CanvasItemViewModel card = await CardAsync(pad, "We ship the spring release on the twelfth of April.");
            var services = new ServiceCollection();
            services.AddMaswaddaInfrastructure(new MaswaddaStorageOptions { DataDirectory = root });
            services.AddSingleton<global::Idrak.Audio.Abstractions.IAudioPlayback>(speakers);
            services.AddMaswaddaIdrakAi();
            services.AddSingleton<IClipboardPort, FakeClipboardPort>();
            await using ServiceProvider sp = services.BuildServiceProvider();
            await sp.InitializeMaswaddaStorageAsync();
            await sp.GetRequiredService<ISettingsService>().SaveAsync(AppSettings.Default with { EnableAiFeatures = true, IdrakModelsDirectory = models });
            using SpeechPlaybackService player = Player(pad, sp.GetRequiredService<IReadAloudPort>());
            var messages = new Messages();
            CardTextSelection? selection = null;
            ReadAloudNowViewModel readAloud = ReadAloud(pad, player, messages, sp.GetRequiredService<IVoiceStudyReadinessPort>(), _ => selection);

            await readAloud.ToggleAsync();
            selection = new CardTextSelection(card, "نراجع الخطة كل أسبوع مع الفريق.");
            await readAloud.ToggleAsync();

            Assert.Empty(messages.Texts);
            Assert.Equal(2, speakers.Opened.Count);
            Assert.All(speakers.Opened, o => Assert.Contains(o.Blocks, b => b.Duration > TimeSpan.FromSeconds(1) && b.Samples.Max() > 0.05f));
            Assert.Single(pad.Board.Items);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try
            {
                Directory.Delete(root, recursive: true);
            }
            catch (IOException)
            {
                // Best effort.
            }
        }
    }

    private static async Task<PadWorkspaceHarness> PadAsync()
    {
        PadWorkspaceHarness pad = await PadWorkspaceHarness.CreateAsync();
        Board board = await pad.CreatePadAsync("Pad");
        pad.Board.LoadSnapshot((await pad.Workspace.LoadBoardAsync(board.Id))!);
        return pad;
    }

    private static async Task<CanvasItemViewModel> CardAsync(PadWorkspaceHarness pad, string text)
    {
        CanvasItemViewModel card = (await pad.Board.CreateElementAtAsync(CanvasItemType.Text, 0, 0, "Note", text, enterEditMode: false))!;
        pad.Board.SelectByIds([card.Id]);
        return card;
    }

    private static SpeechPlaybackService Player(PadWorkspaceHarness pad, IReadAloudPort reader) =>
        new(null, pad.Vault, NullLogger<SpeechPlaybackService>.Instance, reader);

    private static ReadAloudNowViewModel ReadAloud(PadWorkspaceHarness pad, SpeechPlaybackService player, Messages messages,
        IVoiceStudyReadinessPort? readiness = null, Func<CanvasItemViewModel?, CardTextSelection?>? selection = null) =>
        new(pad.Board, player, readiness ?? new FakeReadiness(), messages) { Selection = selection ?? (_ => null) };

    private static ActionDescriptor? ActionOf(ReadAloudNowViewModel readAloud, CanvasItemViewModel card)
    {
        var actions = new ActionList();
        readAloud.ContributeCardActions(card, actions, null!);
        return actions.Find(ShortcutCatalog.ReadAloud);
    }

    private sealed class Messages : INotificationCenter
    {
        public List<string> Texts { get; } = [];

        public void Publish(string title, string message, ToastSeverity severity = ToastSeverity.Info, NotificationCategory category = NotificationCategory.System, string? details = null) =>
            Texts.Add(message);

        public void ReportCrash(string context, Exception exception) => Texts.Add(exception.Message);
    }

    private sealed class ScriptedReader : IReadAloudPort
    {
        public List<(string Text, string? Language)> Asked { get; } = [];

        public bool FinishAtOnce { get; init; }

        public string? Error { get; init; }

        public async Task<AiResult<string>> SpeakAsync(string text, string? languageHint = null, CancellationToken ct = default)
        {
            Asked.Add((text, languageHint));
            if (Error is not null)
            {
                return AiResult<string>.Fail(Error);
            }

            if (!FinishAtOnce)
            {
                await Task.Delay(Timeout.Infinite, ct).ContinueWith(_ => { }, TaskScheduler.Default);
            }

            return AiResult<string>.Ok("voice");
        }
    }
}
