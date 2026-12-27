using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Maswadda.App.Behaviors;
using Maswadda.App.Elements;
using Maswadda.App.Services;
using Maswadda.App.ViewModels;
using Maswadda.Application.CardGraph;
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

/// <summary>The Clipboard Shelf: only what is pasted or dropped on it, never a secret, one click back, and its pictures on another pad.</summary>
[Collection(PauseTests.Name)]
public sealed class ClipboardShelfTests(ITestOutputHelper output) : IAsyncLifetime
{
    private readonly string _folder = Directory.CreateTempSubdirectory("MaswaddaShelf_").FullName;
    private PadWorkspaceHarness _h = null!;
    private Board _pad = null!;

    private FakeClipboardPort Clipboard => (FakeClipboardPort)_h.Services.GetRequiredService<IClipboardPort>();

    public async Task InitializeAsync()
    {
        _h = await PadWorkspaceHarness.CreateAsync(dialogs: new ScriptedDialogs(accept: true), withAppServices: true);
        _pad = await _h.CreatePadAsync("Pad");
        await _h.Main.InitializeAsync();
        await _h.Main.ShowPadAsync(_pad.Id);
    }

    public async Task DisposeAsync()
    {
        await _h.DisposeAsync();
        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public async Task ATextALinkAndAPicture_ArePasted_CopiedBack_Saved_AndUndone()
    {
        ClipboardShelfElementViewModel shelf = await AddAsync();
        Assert.True(shelf.IsEmpty);
        Assert.False(shelf.HasContent);
        await PasteAsync(shelf, new(ClipboardPayloadKind.Text, Text: "  two\r\nlines  "));
        await PasteAsync(shelf, new(ClipboardPayloadKind.Text, Text: "https://example.com/a "));
        await PasteAsync(shelf, new(ClipboardPayloadKind.ImagePng, ImagePngBytes: Png(40, 20), ImageWidth: 40, ImageHeight: 20));
        Assert.Equal(["Picture 40 × 20", "https://example.com/a", "two lines"], shelf.Rows.Select(r => r.ShownText));
        Assert.Equal((true, true, true), (shelf.Rows[0].IsPicture, shelf.Rows[1].IsLink, shelf.HasContent));

        ShelfRow text = shelf.Rows[2];
        text.CopyCommand.Execute(null);
        Assert.Equal("  two\r\nlines  ", Clipboard.LastSetText);
        Assert.True(text.IsCopied);
        shelf.Rows[0].CopyCommand.Execute(null);
        Assert.Equal(Png(40, 20), await File.ReadAllBytesAsync(Clipboard.LastSetImagePath!));
        Assert.Contains(_pad.Id.ToString("N"), Clipboard.LastSetImagePath!.Replace("-", string.Empty, StringComparison.Ordinal), StringComparison.OrdinalIgnoreCase);

        // The same text again comes up instead of standing there twice.
        await PasteAsync(shelf, new(ClipboardPayloadKind.Text, Text: "  two\r\nlines  "));
        Assert.Equal(["two lines", "Picture 40 × 20", "https://example.com/a"], shelf.Rows.Select(r => r.ShownText));
        Assert.Same(text, shelf.Rows[0]);

        await RunAsync(shelf.Rows[1].RemoveCommand);
        Assert.Equal(2, shelf.Rows.Count);
        Assert.True(await _h.Board.UndoAsync());
        Assert.Equal("Picture 40 × 20", shelf.Rows[1].ShownText);
        Assert.Equal(3, Stored((await _h.Items.GetByIdAsync(shelf.Id))!).Count);

        await RunAsync(shelf.ClearContentCommand);
        Assert.True(shelf.IsEmpty);
        Assert.True(await _h.Board.UndoAsync());
        Assert.Equal(3, shelf.Rows.Count);
        await Task.Delay(ShelfRow.CopiedFor + TimeSpan.FromMilliseconds(300));
        Assert.False(text.IsCopied);
    }

    [Fact]
    public async Task ASecret_IsNotKept_AndTheSecretCardIsNamed()
    {
        ClipboardShelfElementViewModel shelf = await AddAsync();
        await PasteAsync(shelf, new(ClipboardPayloadKind.Text, Text: "hunter2-planted", IsSensitive: true));
        Assert.Empty(shelf.Rows);
        Assert.Contains("Secret card", shelf.Notice, StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2", (await _h.Items.GetByIdAsync(shelf.Id))!.TextContent + shelf.Notice, StringComparison.Ordinal);
        Assert.Single(_h.Board.Items); // the pad did not take it instead

        var marked = new DataObject(DataFormats.UnicodeText, "hunter2-planted");
        marked.SetData(SensitiveData.ExcludeFromMonitors, new MemoryStream(new byte[4]));
        ShelfDrop drop = ShelfPanel.Read(marked)!;
        Assert.Equal((true, null), (drop.IsSensitive, drop.Text));
        await RunAsync(shelf.DropCommand, drop);
        Assert.Empty(shelf.Rows);

        await PasteAsync(shelf, new(ClipboardPayloadKind.Text, Text: "plain"));
        Assert.Null(shelf.Notice);
    }

    [Fact]
    public void TheMarksOfOtherPrograms_AreKnown()
    {
        Assert.False(SensitiveData.IsMarked(new DataObject(DataFormats.UnicodeText, "a")));
        Assert.True(SensitiveData.IsMarked(new DataObject("Clipboard Viewer Ignore", new MemoryStream([1]))));
        Assert.True(SensitiveData.IsMarked(new DataObject(SensitiveData.InHistory, new MemoryStream([0, 0, 0, 0]))));
        Assert.False(SensitiveData.IsMarked(new DataObject(SensitiveData.InHistory, new MemoryStream([1, 0, 0, 0]))));
    }

    [Fact]
    public async Task TheClipboard_IsReadOnlyWhenTheUserPastes()
    {
        Clipboard.NextPayload = new(ClipboardPayloadKind.Text, Text: "never asked for");
        ClipboardShelfElementViewModel shelf = await AddAsync();
        _h.Board.SelectItem(shelf, additive: false);
        await Task.Delay(200);
        Assert.Empty(shelf.Rows);

        // Copied cards are pasted on the pad as always, and a file that is no picture too.
        Clipboard.NextPayload = new(ClipboardPayloadKind.Files, FilePaths: [Path.Combine(_folder, "notes.zip")]);
        Assert.False(await shelf.PasteAsync());
        Assert.False(await new Func<Task<bool>>(async () =>
        {
            Clipboard.SetCards(new ClipboardCards(_pad.Id, [shelf.Id]), "text");
            return await shelf.PasteAsync();
        })());
        Assert.Empty(shelf.Rows);
    }

    [Fact]
    public async Task Drops_AreRead_AndFilesThatAreNoPictureGoToThePad()
    {
        string picture = Path.Combine(_folder, "map.png");
        await File.WriteAllBytesAsync(picture, Png(30, 30));
        string other = Path.Combine(_folder, "notes.zip");
        Assert.Null(ShelfPanel.Read(new DataObject(DataFormats.FileDrop, new[] { other })));
        Assert.Null(ShelfPanel.Read(new DataObject("Maswadda.DragReorder.Payload", new object())));
        var link = new DataObject("UniformResourceLocatorW", new MemoryStream(System.Text.Encoding.Unicode.GetBytes("https://example.com/\0")));
        Assert.Equal("https://example.com/", ShelfPanel.Read(link)!.Text);

        ClipboardShelfElementViewModel shelf = await AddAsync();
        await RunAsync(shelf.DropCommand, ShelfPanel.Read(new DataObject(DataFormats.FileDrop, new[] { picture, other })));
        Assert.Equal("map.png", Assert.Single(shelf.Rows).ShownText);
        Assert.Contains("Only the pictures", shelf.Notice, StringComparison.Ordinal);
        await RunAsync(shelf.DropCommand, new ShelfDrop([Path.Combine(_folder, "gone.png")]));
        Assert.Contains("gone.png", shelf.Notice, StringComparison.Ordinal);
        await RunAsync(shelf.DropCommand, new ShelfDrop([], new string('a', ClipboardShelfElementCore.MaxText + 1)));
        Assert.Contains("too long", shelf.Notice, StringComparison.Ordinal);
        Assert.Single(shelf.Rows);
    }

    [Fact]
    public async Task Rows_AreReorderedByDragAndKeys()
    {
        ClipboardShelfElementViewModel shelf = await AddAsync(Text("a"), Text("b"), Text("c"));
        await RunAsync(shelf.Rows[0].MoveDownCommand);
        Assert.Equal("bac", Names());
        await RunAsync(shelf.Rows[2].MoveUpCommand);
        Assert.Equal("bca", Names());
        await RunAsync(shelf.Rows[0].MoveUpCommand);
        Assert.Equal("bca", Names());
        await RunAsync(shelf.ReorderCommand, new DropRequest(shelf.Rows[0], shelf.Rows[2], DropPlacement.After));
        Assert.Equal("cab", Names());
        await RunAsync(shelf.ReorderCommand, new DropRequest(shelf.Rows[2], shelf.Rows[0], DropPlacement.Before));
        Assert.Equal("bca", Names());

        string Names() => string.Concat(shelf.Rows.Select(r => r.ShownText));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OnAnotherPad_ItsPicturesAreInThatPadsVault(bool copy)
    {
        ClipboardShelfElementViewModel shelf = await AddAsync(Text("kept"));
        await PasteAsync(shelf, new(ClipboardPayloadKind.ImagePng, ImagePngBytes: Png(8, 8), ImageWidth: 8, ImageHeight: 8));
        string before = shelf.Rows[0].File!;
        Board other = await _h.CreatePadAsync("Other");
        _h.Board.SelectByIds([shelf.Id]);
        await RunAsync(copy ? _h.Board.CopySelectedToPadCommand : _h.Board.MoveSelectedToPadCommand, other.Id);
        List<ShelfEntry> there = Stored(Assert.Single(await _h.Items.GetByBoardIdAsync(other.Id)));
        Assert.Equal(2, there.Count);
        Assert.NotEqual(before, there[0].File);
        await _h.Vault.DeleteBoardVaultAsync(_pad.Id);
        Assert.Equal(Png(8, 8), await File.ReadAllBytesAsync(_h.Vault.ResolveAbsolutePath(there[0].File!)));
    }

    [Fact]
    public async Task ItsContent_IsPrivate_ButFoundInTheAppsOwnSearch()
    {
        ClipboardShelfElementViewModel shelf = await AddAsync(Text("planted words"));
        Assert.Null(shelf.AiContextText);
        Assert.Contains("planted words", shelf.SearchText, StringComparison.Ordinal);
        Assert.DoesNotContain("planted", DefaultCardPlainTextProvider.Instance.GetPlainText(shelf.Model), StringComparison.Ordinal);
        Assert.True(PrivateCards.Has(CanvasItemType.ClipboardShelf));
    }

    [Fact]
    public void TwoHundredRowsWithPictures_DoNotStopTheWindow() => HiddenDesktop.Run(async () =>
    {
        var entries = new List<ShelfEntry>();
        for (int i = 0; i < 200; i++)
        {
            entries.Add(i % 2 == 0 ? Text($"entry {i}") : new ShelfEntry
            {
                Kind = ShelfEntryKind.Picture, Text = $"shot {i}.png", File = await _h.Vault.SaveBytesAsync(_pad.Id, ".png", Png(1600, 900))
            });
        }

        ClipboardShelfElementViewModel shelf = await AddAsync([.. entries]);
        (Window window, ElementChrome chrome) = await SmallCard.ShowAsync(await AddAsync(Text("another")));
        chrome.DataContext = null;
        await HiddenDesktop.SettleAsync();
        TimeSpan opening = await UiPause.LongestAsync(async () =>
        {
            chrome.DataContext = shelf;
            await Task.Delay(700);
        });
        ListBox list = SmallCard.In<ListBox>(chrome).Single();
        Assert.True(SmallCard.In<ListBoxItem>(list).Count() < 40, "only the rows that show are made");
        ScrollViewer scroll = SmallCard.In<ScrollViewer>(list).First();
        TimeSpan scrolling = await UiPause.LongestAsync(async () =>
        {
            for (int i = 0; i <= 50; i++)
            {
                scroll.ScrollToVerticalOffset(scroll.ScrollableHeight * i / 50);
                await Task.Delay(20);
            }

            await Task.Delay(500);
        });
        TimeSpan pasting = await UiPause.LongestAsync(() => PasteAsync(shelf, new(ClipboardPayloadKind.ImagePng, ImagePngBytes: Png(1600, 900), ImageWidth: 1600, ImageHeight: 900)));
        output.WriteLine($"200 rows, 100 pictures of 1600 x 900: opening {opening.TotalMilliseconds:F0} ms, scrolling {scrolling.TotalMilliseconds:F0} ms, pasting one more {pasting.TotalMilliseconds:F0} ms");
        Assert.NotNull(shelf.Rows[^1].Thumbnail);
        Assert.All(new[] { opening, scrolling, pasting }, p => Assert.True(p < UiPause.Allowed, $"{p.TotalMilliseconds} ms"));
        window.Close();
    });

    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public void Pictures(string theme) => HiddenDesktop.Run(async () =>
    {
        ClipboardShelfElementViewModel empty = await AddAsync();
        string file = await _h.Vault.SaveBytesAsync(_pad.Id, ".png", Png(320, 200));
        ClipboardShelfElementViewModel filled = await AddAsync("Clips",
            new ShelfEntry { Kind = ShelfEntryKind.Picture, Text = "Picture 320 × 200", File = file }, new ShelfEntry { Kind = ShelfEntryKind.Link, Text = "https://example.com/articles/rivers" },
            Text("Thanks, I will send the file tomorrow morning before the meeting"), Text("شكرا، سأرسل الملف غدا"), Text("npm run build"));
        ClipboardShelfElementViewModel arabic = await AddAsync("الحافظة", new ShelfEntry { Kind = ShelfEntryKind.Picture, Text = "خريطة.png", File = file }, Text("شكرا، سأرسل الملف غدا"), Text("العنوان: شارع النيل ١٢"), Text("npm run build"));
        await PasteAsync(filled, new(ClipboardPayloadKind.Text, Text: "x", IsSensitive: true));
        await Task.WhenAll(new[] { filled, arabic }.Select(s => { _ = s.Rows[0].Thumbnail; return s.Rows[0].Loading; }));
        Border stage = await SmallCard.DrawAsync("shelf", theme, empty, filled, arabic);
        filled.Rows[2].CopyCommand.Execute(null); // after drawing, which can take longer than the sign stays
        stage.UpdateLayout();
        CardPictures.Save(stage, $"shelf-{theme}", scale: 1.5);
        Assert.Contains(SmallCard.In<TextBlock>(stage), t => t.Text == "Copied" && t.Visibility == Visibility.Visible);
    });

    private static ShelfEntry Text(string text) => new() { Kind = ShelfEntryKind.Text, Text = text };

    private static byte[] Png(int width, int height)
    {
        var drawing = new DrawingVisual();
        using (DrawingContext context = drawing.RenderOpen())
        {
            context.DrawRectangle(new LinearGradientBrush(Colors.Teal, Colors.Orange, 45), null, new Rect(0, 0, width, height));
        }

        var picture = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        picture.Render(drawing);
        var png = new PngBitmapEncoder { Frames = { BitmapFrame.Create(picture) } };
        using var stream = new MemoryStream();
        png.Save(stream);
        return stream.ToArray();
    }

    private static List<ShelfEntry> Stored(CanvasItem item) => [.. ClipboardShelfElementCore.Load(item.TextContent).Entries];

    private static Task RunAsync(System.Windows.Input.ICommand command, object? parameter = null) => ((AsyncRelayCommand)command).ExecuteAsync(parameter);

    private async Task PasteAsync(ClipboardShelfElementViewModel shelf, ClipboardPayload clip)
    {
        Clipboard.NextPayload = clip;
        Assert.True(await shelf.PasteAsync());
    }

    private Task<ClipboardShelfElementViewModel> AddAsync(params ShelfEntry[] entries) => AddAsync("Shelf", entries);

    private async Task<ClipboardShelfElementViewModel> AddAsync(string title, params ShelfEntry[] entries)
    {
        CanvasItem item = CanvasItem.Create(_pad.Id, CanvasItemType.ClipboardShelf, title, CanvasRect.Create(0, 0, 280, 240), StorageMode.Inline, _h.Clock.UtcNow,
            new ClipboardShelfElementCore(new ClipboardShelfElementData { Entries = [.. entries] }).Save(),
            metadata: title[0] > 'z' ? "{\"direction\":\"rtl\"}" : null);
        await _h.Items.SaveAsync(item);
        _h.Board.ApplyChangeToView(CanvasChangeSet.Between("Add", [], [item], [], []));
        return (ClipboardShelfElementViewModel)_h.Board.Items.Single(i => i.Id == item.Id);
    }
}
