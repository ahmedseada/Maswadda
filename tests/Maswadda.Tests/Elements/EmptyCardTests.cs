using System.Windows;
using System.Windows.Controls;
using Maswadda.App.Actions;
using Maswadda.App.Elements;
using Maswadda.App.Giphy;
using Maswadda.App.Services;
using Maswadda.App.ViewModels;
using Maswadda.Application.Giphy;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Tests.Giphy;
using Maswadda.Tests.TestDoubles;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Maswadda.Tests.Elements;

/// <summary>Cards that are placed empty and then asked what they show: with their button, a drop or a paste.</summary>
public sealed class EmptyCardTests : IAsyncLifetime
{
    private readonly string _folder = Directory.CreateTempSubdirectory("maswadda-empty-").FullName;
    private PadWorkspaceHarness _h = null!;

    private BoardViewModel Pad => _h.Board;

    public async Task InitializeAsync()
    {
        _h = await PadWorkspaceHarness.CreateAsync(appServices: h => new DictionaryServiceProvider(h.Services).Add<IClipboardPort>(h.Clipboard));
        Board pad = await _h.CreatePadAsync("Pad");
        await _h.Main.InitializeAsync();
        await _h.Main.ShowPadAsync(pad.Id);
    }

    public async Task DisposeAsync()
    {
        await _h.DisposeAsync();
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
            // A picture may still be read; it is in the temp folder.
        }
    }

    [Theory]
    [InlineData(CanvasItemType.Image, "Choose image…", "picture.png")]
    [InlineData(CanvasItemType.Audio, "Choose audio…", "song.mp3")]
    [InlineData(CanvasItemType.Video, "Choose video…", "film.mp4")]
    [InlineData(CanvasItemType.Pdf, "Choose PDF…", "paper.pdf")]
    [InlineData(CanvasItemType.File, "Choose file…", "data.bin")]
    public void AFileElement_IsPlacedEmpty_ThenFilled_AndEachIsOneUndo(CanvasItemType type, string label, string name) => ElementScreen.OnUi(async () =>
    {
        int asked = 0;
        string? answer = null;
        _h.Main.AskForFile = (_, _) => { asked++; return answer; };
        CanvasItemViewModel card = await AddAsync(type);
        Assert.Equal((0, true, label), (asked, card.AsksForTarget, card.ChooseLabel));
        Assert.False(card.CanPreviewInApp);
        Assert.Contains(card.GetActions(Pad.CreateActionContext()), a => a.Label == label);
        Assert.Equal(label, card.GetPrimaryAction(Pad.CreateActionContext())!.Label);

        // Cancel leaves the empty card.
        await ((AsyncRelayCommand)card.ChooseCommand).ExecuteAsync(null);
        Assert.Equal((1, true), (asked, Assert.Single(Pad.Items).AsksForTarget));

        answer = Write(name);
        await ((AsyncRelayCommand)card.ChooseCommand).ExecuteAsync(null);
        CanvasItemViewModel filled = Assert.Single(Pad.Items);
        Assert.Equal((card.Id, type, Path.GetFileNameWithoutExtension(name), false, name), (filled.Id, filled.ItemType, filled.Title, filled.AsksForTarget, filled.Model.OriginalFileName));
        Assert.True(filled.HasFileOnDisk);
        Assert.Equal((card.X, card.Y, card.Width), (filled.X, filled.Y, filled.Width));

        await Pad.UndoAsync();
        Assert.True(Assert.Single(Pad.Items).AsksForTarget);
        await Pad.UndoAsync();
        Assert.Empty(Pad.Items);
        Assert.True(File.Exists(answer));
    });

    [Fact]
    public void ADropOrAPaste_FillsTheCard_AsWhatTheFileIs() => ElementScreen.OnUi(async () =>
    {
        CanvasItemViewModel image = await AddAsync(CanvasItemType.Image);
        await _h.Main.Board.CreateElementAtAsync(CanvasItemType.Text, 900, 900);
        image = Pad.Items.Single(i => i.Id == image.Id);
        await ((AsyncRelayCommand<string>)image.UseFileCommand!).ExecuteAsync(_folder);
        Assert.Equal("That is a folder, not a file.", image.EmptyNotice);
        await ((AsyncRelayCommand<string>)image.UseFileCommand!).ExecuteAsync(Write("paper.pdf"));
        CanvasItemViewModel paper = Pad.Items.Single(i => i.Id == image.Id);
        Assert.Equal((CanvasItemType.Pdf, "paper"), (paper.ItemType, paper.Title));
        Assert.Null(paper.UseFileCommand); // a drop on it is one for the pad again

        // A text is a paste for the pad, a picture and a file are for the card.
        CanvasItemViewModel file = await AddAsync(CanvasItemType.File);
        _h.Clipboard.NextPayload = new ClipboardPayload(ClipboardPayloadKind.Text, Text: "hello");
        Assert.False(await ((IPasteTarget)file).PasteAsync());
        _h.Clipboard.NextPayload = new ClipboardPayload(ClipboardPayloadKind.ImagePng, ImagePngBytes: Png());
        Assert.True(await ((IPasteTarget)file).PasteAsync());
        CanvasItemViewModel picture = Pad.Items.Single(i => i.Id == file.Id);
        Assert.Equal((CanvasItemType.Image, StorageMode.VaultManaged, true), (picture.ItemType, picture.Model.StorageMode, picture.HasFileOnDisk));
        Assert.False(await ((IPasteTarget)picture).PasteAsync());

        CanvasItemViewModel sound = await AddAsync(CanvasItemType.Audio);
        Assert.False(await ((IPasteTarget)sound).PasteAsync()); // a picture is no sound
        _h.Clipboard.NextPayload = new ClipboardPayload(ClipboardPayloadKind.Files, FilePaths: [Write("notes.txt")]);
        Assert.True(await ((IPasteTarget)sound).PasteAsync());
        Assert.Equal((CanvasItemType.File, "notes"), (Pad.Items.Single(i => i.Id == sound.Id).ItemType, Pad.Items.Single(i => i.Id == sound.Id).Title));
    });

    [Fact]
    public void AShortcut_TakesAProgramOrAFolder_AndEveryModeKeepsItsTarget() => ElementScreen.OnUi(async () =>
    {
        // One element, placed empty; a dropped folder makes it a Folder card, in one step.
        Assert.Equal(CanvasItemType.AppShortcut, Assert.Single(ElementRegistry.Default.SliderEntries, d => d.DisplayName == "Shortcut").Type);
        CanvasItemViewModel card = await AddAsync(CanvasItemType.AppShortcut);
        Assert.Equal((true, "App", "Choose app…"), (card.AsksForTarget, card.Title, card.ChooseLabel));
        await UseAsync(card, Path.Combine(_folder, "missing.exe"));
        Assert.Equal("It is not there.", card.EmptyNotice);
        await UseAsync(card, _folder);
        var folder = Assert.IsType<FolderShortcutElementViewModel>(Assert.Single(Pad.Items));
        Assert.Equal((card.Id, _folder, Path.GetFileName(_folder), true), (folder.Id, folder.TargetPath, folder.Title, folder.HasFileOnDisk));
        await Pad.UndoAsync();
        Assert.IsType<AppShortcutElementViewModel>(Assert.Single(Pad.Items));
        await Pad.RedoAsync();

        // The other modes ask again; what each had comes back with it, and a title that only named the target follows.
        CanvasItemViewModel app = await SwitchAsync(CanvasItemType.AppShortcut);
        Assert.Equal((true, "App", null), (app.AsksForTarget, app.Title, app.Model.FilePath));
        string tool = Write("tool.exe");
        _h.Clipboard.SetText($"\"{tool}\"");
        Assert.True(await ((IPasteTarget)app).PasteAsync());
        app = Assert.Single(Pad.Items);
        Assert.Equal((tool, "tool", StorageMode.ExternalLinked), (app.Model.FilePath, app.Title, app.Model.StorageMode));

        Board other = await _h.CreatePadAsync("Ideas");
        Pad.BoardTitleResolver = id => id == other.Id ? "Ideas" : null;
        var portal = (BoardPortalElementViewModel)await SwitchAsync(CanvasItemType.BoardPortal);
        Assert.Equal((true, "Choose pad…", null, false), (portal.AsksForTarget, portal.ChooseLabel, portal.Model.FilePath, portal.IsTargetMissing));
        Assert.Null(portal.UseFileCommand);
        portal.TextContent = other.Id.ToString("D");
        await ((IElementHost)Pad).CommitElementEditAsync(portal);
        Assert.False(portal.AsksForTarget);

        folder = (FolderShortcutElementViewModel)await SwitchAsync(CanvasItemType.FolderShortcut);
        Assert.Equal((_folder, Path.GetFileName(_folder)), (folder.TargetPath, folder.Model.OriginalFileName));
        Assert.NotNull(folder.Tree);
        Assert.Equal(tool, ((AppShortcutElementViewModel)await SwitchAsync(CanvasItemType.AppShortcut)).TargetPath);
        Assert.Equal(other.Id, ((BoardPortalElementViewModel)await SwitchAsync(CanvasItemType.BoardPortal)).TargetBoardId);

        // A program is one for a Folder card that is still empty, a text file is not.
        CanvasItemViewModel empty = await AddAsync(CanvasItemType.FolderShortcut);
        await UseAsync(empty, Write("notes.txt"));
        Assert.Equal("That is not a folder.", empty.EmptyNotice);
        await UseAsync(empty, tool);
        Assert.Equal((CanvasItemType.AppShortcut, "tool"), (Pad.Items.Single(i => i.Id == empty.Id).ItemType, Pad.Items.Single(i => i.Id == empty.Id).Title));

        static Task UseAsync(CanvasItemViewModel card, string path) => ((AsyncRelayCommand<string>)card.UseFileCommand!).ExecuteAsync(path);

        async Task<CanvasItemViewModel> SwitchAsync(CanvasItemType mode)
        {
            Guid id = Pad.Items[0].Id;
            await ((IElementHost)Pad).SwitchElementModeAsync(Pad.Items[0], mode);
            return Pad.Items.Single(i => i.Id == id);
        }
    });

    [Fact]
    public void APickOfGiphy_FillsTheEmptyCard_InOneStep_AndKeepsItsPlace() => ElementScreen.OnUi(async () =>
    {
        CanvasItemViewModel empty = await AddAsync(CanvasItemType.Gif);
        Assert.Equal((true, "Choose GIF…"), (empty.AsksForTarget, empty.ChooseLabel));
        Assert.Null(empty.UseFileCommand);
        Point middle = new(empty.X + (empty.Width / 2), empty.Y + (empty.Height / 2));

        var settings = new GiphyFakeSettings();
        var client = new FakeGiphyClient();
        using var picker = new GiphyPickerViewModel(client, new FakeGiphyKeyStore(), new GiphySuggestionService(null, settings), settings);
        var inserter = new GiphyInsertService(client, _h.Services.GetRequiredService<IVaultStorageService>(), _h.Items, _h.Clock);
        _ = new GiphyPickerLauncher(Pad, picker, inserter, new RecordingNotificationCenter(), _h.Services.GetRequiredService<IOperationTracker>());
        await picker.OpenAsync(new GiphyPickerContext([], FillItemId: empty.Id));
        for (int i = 0; i < 200 && picker.Results.Count == 0; i++) { await Task.Delay(25); }
        picker.InsertCommand.Execute(picker.Results[0]);
        for (int i = 0; i < 200 && Pad.Items[0].AsksForTarget; i++) { await Task.Delay(25); }

        CanvasItemViewModel filled = Assert.Single(Pad.Items);
        Assert.Equal((empty.Id, "Item a", false), (filled.Id, filled.Title, filled.AsksForTarget));
        Assert.Equal(middle, new Point(filled.X + (filled.Width / 2), filled.Y + (filled.Height / 2)));
        await Pad.UndoAsync();
        Assert.True(Assert.Single(Pad.Items).AsksForTarget);
    });

    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public void EmptyCards_AskInTheCard(string theme) => ElementScreen.OnUi(async () =>
    {
        List<CanvasItemViewModel> cards = [];
        foreach (CanvasItemType type in Asking)
        {
            cards.Add(await AddAsync(type));
        }

        cards = [.. cards.Select(c => Pad.Items.Single(i => i.Id == c.Id))];
        CardPictures.Save(await ElementModesTests.DrawAsync(cards[^3..], theme, $"shortcut-empty-{theme}", 1080, 260), $"shortcut-empty-{theme}", 2);
        Assert.All(cards, c => Assert.True(c.AsksForTarget, c.ItemType.ToString()));
        FrameworkElement drawn = await ElementModesTests.DrawAsync(cards, theme, $"empty-{theme}");
        Assert.Equal(cards.Select(c => c.ChooseLabel), CodeLanguageCardTests.In<Button>(drawn).Where(b => b.ActualWidth > 0 && b.Content is string text && text.StartsWith("Choose", StringComparison.Ordinal)).Select(b => (string)b.Content));
    });

    private static readonly CanvasItemType[] Asking =
    [
        CanvasItemType.Image, CanvasItemType.Audio, CanvasItemType.Video, CanvasItemType.Pdf, CanvasItemType.File, CanvasItemType.Gif, CanvasItemType.Sticker, CanvasItemType.AppShortcut, CanvasItemType.FolderShortcut, CanvasItemType.BoardPortal
    ];

    private async Task<CanvasItemViewModel> AddAsync(CanvasItemType type) =>
        (await ElementRegistry.Default.Get(type).CreateNewAsync(new ElementCreationContext(Pad, new Point(300, 300), _h.Main)))!;

    private string Write(string name)
    {
        string path = Path.Combine(_folder, name);
        File.WriteAllBytes(path, name.EndsWith(".png", StringComparison.Ordinal) ? Png() : [1, 2, 3]);
        return path;
    }

    private static byte[] Png() => Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");
}
