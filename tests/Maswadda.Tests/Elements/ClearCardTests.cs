using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Maswadda.App.Actions;
using Maswadda.App.Controls;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.ApiRequests;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Tests.TestDoubles;
using Maswadda.Tests.WritingHelp;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.Elements;

/// <summary>Clear in the header of every card: it asks, takes only the content, and one undo brings all of it back.</summary>
public sealed class ClearCardTests(ITestOutputHelper output) : IAsyncLifetime
{
    /// <summary>Only a file, a shortcut or a door: nothing of their own to clear.</summary>
    private static readonly CanvasItemType[] WithoutClear =
        [CanvasItemType.Gif, CanvasItemType.Sticker, CanvasItemType.VideoSticker, CanvasItemType.AppShortcut, CanvasItemType.FolderShortcut, CanvasItemType.BoardPortal, CanvasItemType.Account, CanvasItemType.Terminal, CanvasItemType.TestServer, CanvasItemType.Ssh, CanvasItemType.ScreenGif, CanvasItemType.Panel];

    private readonly string _folder = Directory.CreateTempSubdirectory("MaswaddaClear_").FullName;
    private readonly ScriptedDialogs _dialogs = new(accept: true);
    private PadWorkspaceHarness _h = null!;
    private Board _pad = null!;

    private BoardViewModel Pad => _h.Board;

    public async Task InitializeAsync()
    {
        _h = await PadWorkspaceHarness.CreateAsync(dialogs: _dialogs, appServices: h => new DictionaryServiceProvider(h.Services).Add<IDateTimeProvider>(h.Clock));
        _h.Clock.UtcNow = DateTimeOffset.UtcNow;
        _pad = await _h.CreatePadAsync("Pad");
        await _h.Main.InitializeAsync();
        await _h.Main.ShowPadAsync(_pad.Id);
    }

    public async Task DisposeAsync()
    {
        await _h.DisposeAsync();
        Directory.Delete(_folder, recursive: true);
    }

    /// <summary>
    /// Selected, hovered and focused take over from each other during one click. In the app a template set by them was made anew each time:
    /// the button that was pressed was gone before it was released, and Clear did nothing.
    /// </summary>
    [Fact]
    public void TheHeadersButtons_AreMadeOnce_AndTheTriggersOnlyShowThem()
    {
        const string part = "PART_ContentActions";
        System.Xml.Linq.XDocument chrome = System.Xml.Linq.XDocument.Load(RepoPaths.File("src/Maswadda.App/Elements/ElementChrome.xaml"));
        System.Xml.Linq.XElement host = Assert.Single(chrome.Descendants(), e => e.Attributes().Any(a => a.Name.LocalName == "Name" && a.Value == part));
        Assert.Equal(("{StaticResource ElementContentActionsTemplate}", "Collapsed"), (host.Attribute("ContentTemplate")?.Value, host.Attribute("Visibility")?.Value));
        string[] set = [.. chrome.Descendants().Where(e => e.Name.LocalName == "Setter" && e.Attribute("TargetName")?.Value == part).Select(e => e.Attribute("Property")!.Value)];
        Assert.Equal(["Visibility", "Visibility", "Visibility"], set);
    }

    [Fact]
    public void EveryType_IsAskedAbout_Cleared_BroughtBackExactly_AndClearAfterAReload() => ElementScreen.OnUi(async () =>
    {
        List<CanvasItemType> cleared = [];
        CanvasItem other = await SaveAsync(CanvasItemType.Text, "Other", "other");
        foreach (ElementDefinition definition in ElementRegistry.Default.All)
        {
            CanvasItemType type = definition.Type;
            CanvasItem made = await SaveAsync(type, "Trip", TextFor(definition));
            await _h.Connections.SaveAsync(CanvasConnection.Create(_pad.Id, made.Id, other.Id, _h.Clock.UtcNow));
            await ReloadAsync();
            CanvasItemViewModel card = Card(made.Id);
            byte[]? file = made.FilePath is { } path && File.Exists(path) ? await File.ReadAllBytesAsync(path) : null;
            string before = State(made);
            _dialogs.Asked.Clear();
            if (WithoutClear.Contains(type))
            {
                Assert.False(card.CanClear || card.HasContent, $"{type}");
                await ClearAsync(card);
                Assert.Empty(_dialogs.Asked);
                Assert.Equal(before, State(await StoredAsync(made.Id)));
                continue;
            }

            cleared.Add(type);
            Assert.True(card.HasContent, $"{type} has content");
            _dialogs.Accept = false;
            await ClearAsync(card);
            Assert.Equal(before, State(await StoredAsync(made.Id)));
            Assert.True(card.HasContent);

            _dialogs.Accept = true;
            await ClearAsync(card);
            (string title, string message) = _dialogs.Asked[^1];
            output.WriteLine($"{type}: {message}");
            Assert.Equal((2, "Clear “Trip”?"), (_dialogs.Asked.Count, title));
            Assert.Contains("title, size, colours and links stay", message, StringComparison.Ordinal);
            Assert.False(card.HasContent, $"{type} is empty");
            Assert.Contains("empty already", card.ClearToolTip, StringComparison.Ordinal);
            string after = State(await StoredAsync(made.Id));
            Assert.NotEqual(before, after);
            Assert.Equal(State(made, withText: false), State(await StoredAsync(made.Id), withText: false));
            Assert.Contains(await _h.Connections.GetByBoardIdAsync(_pad.Id), l => l.SourceItemId == made.Id || l.TargetItemId == made.Id);
            Assert.Equal(file, file is null ? null : await File.ReadAllBytesAsync(made.FilePath!));

            await ClearAsync(card); // empty: nothing to ask
            Assert.Equal(2, _dialogs.Asked.Count);

            Assert.True(await Pad.UndoAsync());
            Assert.Equal(before, State(await StoredAsync(made.Id)));
            Assert.True(Card(made.Id).HasContent);
            Assert.True(await Pad.RedoAsync());
            Assert.Equal(after, State(await StoredAsync(made.Id)));
            Assert.False(Card(made.Id).HasContent, $"{type} is empty after redo");
            await ReloadAsync();
            Assert.False(Card(made.Id).HasContent, $"{type} is empty after a reload");
        }

        Assert.Equal(ElementRegistry.Default.All.Select(d => d.Type).Except(WithoutClear).Order(), cleared.Order());
    });

    [Fact]
    public async Task WhatIsTyped_IsSavedFirst_AndOnlyTheOwnCardIsCleared()
    {
        await SaveAsync(CanvasItemType.Text, "One", "first");
        await SaveAsync(CanvasItemType.Text, "Two", "second");
        await ReloadAsync();
        Pad.SelectAll();
        CanvasItemViewModel one = Pad.Items.Single(i => i.Title == "One");
        one.IsEditing = true;
        one.TextContent = "first, and more";
        await ClearAsync(one);
        Assert.False(one.HasContent);
        Assert.Equal("second", Pad.Items.Single(i => i.Title == "Two").TextContent);
        await Pad.UndoAsync();
        Assert.Equal("first, and more", (await StoredAsync(one.Id)).TextContent);
        await Pad.UndoAsync();
        Assert.Equal("first", (await StoredAsync(one.Id)).TextContent);
    }

    [Fact]
    public async Task TheQuestion_NamesWhatGoes_AndNeverASecret()
    {
        CanvasItem tasks = await SaveAsync(CanvasItemType.TaskList, "Trip", "[ ] a\n[x] b\n[ ] c");
        CanvasItem call = await SaveAsync(CanvasItemType.ApiRequest, "Call", null);
        await ReloadAsync();
        await ClearAsync(Card(tasks.Id));
        Assert.StartsWith("Its 3 tasks will be removed.", _dialogs.Asked[^1].Message, StringComparison.Ordinal);

        var request = (ApiRequestElementViewModel)Card(call.Id);
        request.Address = "http://localhost:5000/items";
        request.SignIn = ApiSignIn.Bearer;
        request.SignInSecret!.Input = "pr1vate";
        await request.CommitEditsAsync();
        var store = _h.Services.GetRequiredService<IApiSecretStore>();
        Assert.NotEmpty(store.Keys(call.Id));

        await ClearAsync(request);
        Assert.DoesNotContain(_dialogs.Asked, a => (a.Title + a.Message).Contains("pr1vate", StringComparison.Ordinal));
        Assert.Empty(store.Keys(call.Id));
        Assert.Equal(string.Empty, request.Address);

        await Pad.UndoAsync();
        Assert.True(((ApiRequestElementViewModel)Card(call.Id)).SignInSecret!.IsSaved);
        Assert.NotEmpty(store.Keys(call.Id));
        await Pad.RedoAsync();
        Assert.Empty(store.Keys(call.Id));
    }

    [Fact]
    public async Task ARunningTimer_IsStoppedByTheClear()
    {
        CanvasItem item = await SaveAsync(CanvasItemType.Timer, "Focus", null);
        await ReloadAsync();
        var timer = (TimerElementViewModel)Card(item.Id);
        await ((AsyncRelayCommand)timer.StartPauseCommand).ExecuteAsync(null);
        Assert.True(timer.IsRunning);
        await ClearAsync(timer);
        Assert.Contains("It runs now and is stopped.", _dialogs.Asked[^1].Message, StringComparison.Ordinal);
        Assert.False(timer.IsRunning);
    }

    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public void TheButton_IsInTheHeader_WhenTheCardIsSelected(string theme) => ElementScreen.OnUi(async () =>
    {
        ResourceDictionary resources = ElementScreen.LoadResources(theme);
        var stage = new WrapPanel { Width = 900 };
        (CanvasItemType Type, string Title, string? Text, Size Size, bool Minimal, string? Metadata)[] cards =
        [
            (CanvasItemType.TaskList, "Trip", "[ ] Book the train\n[x] Pack\n[ ] رحلة إلى المدينة", new Size(320, 200), false, null),
            (CanvasItemType.Text, "A small card with a long title", "Short", new Size(180, 90), false, null),
            (CanvasItemType.Text, "Quick Text", "A quick text", new Size(220, 88), true, null),
            (CanvasItemType.Counter, "Step", new CounterElementCore(new CounterElementData { Value = 3 }).Save(), new Size(200, 140), false, null),
            (CanvasItemType.Text, "Frameless", "Without a frame", new Size(260, 120), false, "{\"frame\":\"frameless\"}"),
            (CanvasItemType.Table, "Empty table", null, new Size(320, 180), false, null)
        ];
        foreach (var c in cards)
        {
            CanvasItem item = CanvasItem.Create(_pad.Id, c.Type, c.Title, CanvasRect.Create(0, 0, c.Size.Width, c.Size.Height), StorageMode.Inline, _h.Clock.UtcNow,
                textContent: c.Text ?? (c.Type == CanvasItemType.Table ? TableElementCore.CreateEmpty().Save() : null), isMinimal: c.Minimal, metadata: c.Metadata);
            await _h.Items.SaveAsync(item);
        }

        await ReloadAsync();
        foreach (CanvasItemViewModel card in Pad.Items)
        {
            var chrome = new ElementChrome { DataContext = card };
            stage.Children.Add(new Border { Child = ElementScreen.Host(chrome), Margin = new Thickness(14) });
        }

        var host = new Border { Child = stage, Resources = resources, Background = (Brush)resources["WindowBackgroundBrush"] };
        await ElementScreen.ShowAsync(host, new Size(900, 640));
        Assert.Empty(ClearButtons(host)); // only a card in use has them
        Pad.SelectAll();
        await ElementScreen.ShowAsync(host, new Size(900, 640));
        CardPictures.Save(host, $"header-{theme}", 2);
        List<Button> buttons = ClearButtons(host);
        Assert.Equal(cards.Length, buttons.Count);
        Assert.All(buttons, b => Assert.True(b.ActualWidth > 12));
        Assert.Equal([true, true, true, true, true, false], buttons.Select(b => b.IsEnabled));
        Assert.All(Pad.Items, c => Assert.Contains(c.GetActions(((IElementHost)Pad).CreateActionContext(), ActionPlacement.ContextMenu), a => a.Id == "card.clear"));
    });

    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public void TheDialog_HasCancelReady_AndEscapeOrEnterTakesNothing(string theme) => HiddenDesktop.Run(async () =>
    {
        var dialog = new DialogViewModel(new Mcp.RecordingBus());
        TaskCompletionSource<object?> answer = null!;
        ResourceDictionary resources = ElementScreen.LoadResources(theme);

        // Its XAML asks the app for the styles while it loads. There is no app here, so they are given before that.
        var overlay = (CustomDialogOverlay)RuntimeHelpers.GetUninitializedObject(typeof(CustomDialogOverlay));
        typeof(UserControl).GetConstructor([])!.Invoke(overlay, null);
        overlay.Resources = resources;
        overlay.InitializeComponent();
        overlay.DataContext = dialog;
        var window = new Window
        {
            Resources = resources, Content = new Border(), Width = 640, Height = 360, WindowStyle = WindowStyle.None, ShowInTaskbar = false
        };
        window.Show();
        window.Content = overlay;
        foreach (Key key in new[] { Key.Enter, Key.Escape })
        {
            Open();
            await HiddenDesktop.SettleAsync();
            Assert.Equal("Cancel", Assert.IsType<Button>(Keyboard.FocusedElement).Content);
            if (key == Key.Enter)
            {
                CardPictures.Save(overlay, $"dialog-{theme}", 2);
            }

            await HiddenDesktop.PressAsync(window, key);
            Assert.Equal((false, false), (dialog.IsOpen, await answer.Task is true));
        }

        window.Close();

        // ConfirmAsync answers at once without a running app, so the open dialog is made by hand.
        void Open()
        {
            answer = new TaskCompletionSource<object?>();
            typeof(DialogViewModel).GetField("_activeCompletion", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(dialog, answer);
            Set(nameof(dialog.Title), "Clear “Trip”?");
            Set(nameof(dialog.Message), "Its 3 tasks will be removed. The card, its title, size, colours and links stay. Ctrl+Z brings the content back.");
            Set(nameof(dialog.ConfirmLabel), "Clear");
            Set(nameof(dialog.CancelLabel), "Cancel");
            Set(nameof(dialog.ShowCancel), true);
            Set(nameof(dialog.Tone), DialogTone.Danger);
            Set(nameof(dialog.IsOpen), true);
        }

        void Set(string name, object value) => typeof(DialogViewModel).GetProperty(name)!.SetValue(dialog, value);
    });

    private static List<Button> ClearButtons(DependencyObject root)
    {
        var found = new List<Button>();
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is UIElement { Visibility: not Visibility.Visible })
            {
                continue;
            }

            if (child is Button { DataContext: CanvasItemViewModel card } button && ReferenceEquals(button.Command, card.ClearContentCommand))
            {
                found.Add(button);
            }

            found.AddRange(ClearButtons(child));
        }

        return found;
    }

    [Fact]
    public void AnAutoCard_StaysOnAuto_AndUndoBringsItsLanguageBack() => ElementScreen.OnUi(async () =>
    {
        const string Python = "import os\n\ndef add(a, b):\n    return a + b";
        CanvasItem made = await SaveAsync(CanvasItemType.Code, "Trip", string.Empty);
        await ReloadAsync();
        var card = (CodeElementViewModel)Card(made.Id);
        await card.ChooseLanguageAsync("Auto");
        card.TextContent = Python;
        await card.CommitEditsAsync();
        Assert.Equal("Auto: Python", card.LanguageText);

        await ClearAsync(card);
        await card.LanguageSearch;
        CanvasItem stored = await StoredAsync(made.Id);
        Assert.Equal((null, "plaintext", true), (stored.TextContent, stored.CodeLanguage, AutoCodeLanguage.IsOn(stored)));
        Assert.Equal(("Auto", false), (card.LanguageText, card.HasContent));

        Assert.True(await Pad.UndoAsync());
        await card.LanguageSearch;
        Assert.Equal((Python, "Auto: Python"), (card.TextContent, card.LanguageText));

        // A language that was chosen stays chosen.
        await card.ChooseLanguageAsync("Markdown");
        await ClearAsync(card);
        await card.LanguageSearch;
        Assert.Equal("Markdown", card.LanguageText);
    });

    private static Task ClearAsync(CanvasItemViewModel card) => ((AsyncRelayCommand)card.ClearContentCommand).ExecuteAsync(null);

    private CanvasItemViewModel Card(Guid id) => Pad.Items.Single(i => i.Id == id);

    private async Task<CanvasItem> StoredAsync(Guid id) => (await _h.Items.GetByIdAsync(id))!;

    private async Task ReloadAsync() => Pad.LoadSnapshot((await _h.Workspace.LoadBoardAsync(_pad.Id))!);

    /// <summary>Everything that is stored of a card, without the time of its last change.</summary>
    private static string State(CanvasItem item, bool withText = true) =>
        JsonSerializer.Serialize(typeof(CanvasItem).GetProperties().Where(p => p.Name is not ("UpdatedAt" or "ModifiedAt") && (withText || p.Name != "TextContent"))
            .ToDictionary(p => p.Name, p => p.Name == "Metadata" ? CardMetadata.Parse(item.Metadata).ToJson() : p.GetValue(item)));

    private static string? TextFor(ElementDefinition definition) => ElementSamples.TextFor(definition.Type) ?? definition.Type switch
    {
        CanvasItemType.Counter => """{"mode":"Progress","value":40,"step":5,"target":80,"unit":"km"}""",
        CanvasItemType.Timer => """{"mode":"Countdown","countdownSeconds":90}""",
        CanvasItemType.Secret => """{"label":"Key","protectedValue":"QUJD","scheme":"none"}""",
        CanvasItemType.Mail => """{"folderId":"1","storeId":"2","folderName":"Inbox"}""",
        CanvasItemType.Environment => $$"""{"environmentId":"{{Guid.NewGuid()}}"}""",
        _ => definition.LoadCore(null)?.Save()
    };

    private async Task<CanvasItem> SaveAsync(CanvasItemType type, string title, string? text)
    {
        using CanvasItemViewModel sample = await ElementSamples.CreateAsync(ElementRegistry.Default.Get(type), _folder);
        CanvasItem item = CanvasItem.Create(_pad.Id, type, title, CanvasRect.Create(20, 30, 320, 240), sample.Model.StorageMode, _h.Clock.UtcNow, text,
            filePath: sample.Model.FilePath, originalFileName: sample.Model.OriginalFileName, fileSizeBytes: sample.Model.FileSizeBytes,
            codeLanguage: type == CanvasItemType.Code ? "json" : null, backgroundColor: "#112233", metadata: "{\"direction\":\"ltr\"}");
        await _h.Items.SaveAsync(item);
        return await StoredAsync(item.Id);
    }
}
