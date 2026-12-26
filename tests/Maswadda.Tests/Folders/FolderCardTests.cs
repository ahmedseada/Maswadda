using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Maswadda.App.Actions;
using Maswadda.App.CanvasLayer;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Tests.Elements;
using Maswadda.Tests.TestDoubles;
using Xunit;
using Xunit.Abstractions;
using static Maswadda.Tests.Folders.FolderTestKit;

namespace Maswadda.Tests.Folders;

/// <summary>The Folder card on a pad: choosing its folder, its files as cards or in Windows, keys, and what must never leave it.</summary>
public sealed class FolderCardTests(ITestOutputHelper output) : IAsyncLifetime, IElementCreationServices
{
    private readonly TestFolder _folder = TestFolder.Project();
    private readonly HangingDisk _disk = new() { Hangs = false };
    private PadWorkspaceHarness _h = null!;
    private Board _pad = null!;
    private string? _picked;

    public async Task InitializeAsync()
    {
        _h = await PadWorkspaceHarness.CreateAsync(appServices: h => new DictionaryServiceProvider(h.Services)
            .Add<IShellLauncherPort>(h.Shell).Add<IClipboardPort>(h.Clipboard).Add<IFolderDisk>(_disk));
        _pad = await _h.CreatePadAsync("Pad");
        await _h.Main.InitializeAsync();
        await _h.Main.ShowPadAsync(_pad.Id);
        _h.Board.CreationServices = this;
    }

    public async Task DisposeAsync()
    {
        _disk.Dispose();
        await _h.DisposeAsync();
        _folder.Dispose();
    }

    public Task<string?> PromptAsync(string title, string message, string initialValue = "", string? placeholder = null, string confirmLabel = "Add") => Task.FromResult<string?>(null);

    public Task<ElementBoardChoice?> PickBoardAsync(string title) => Task.FromResult<ElementBoardChoice?>(null);

    public string? PickFolder(string title) => _picked;

    public string? PickFile(string title, string filter) => null;

    private async Task<FolderShortcutElementViewModel> NewAsync() => (FolderShortcutElementViewModel)
        (await ElementRegistry.Default.Get(CanvasItemType.FolderShortcut).CreateNewAsync(new ElementCreationContext(_h.Board, new Point(400, 300), this)))!;

    private async Task<(FolderShortcutElementViewModel Card, FolderTreeViewModel Tree)> ShowFolderAsync()
    {
        CanvasItemViewModel card = (await _h.Board.CreateElementAtAsync(CanvasItemType.FolderShortcut, 0, 0, title: "Shop", textContent: _folder.Path, filePath: _folder.Path, originalFileName: "Shop", enterEditMode: false))!;
        var folder = (FolderShortcutElementViewModel)card;
        FolderTreeViewModel tree = folder.Tree!;
        tree.Activate();
        await UntilAsync(() => !tree.IsLoading, "the folder");
        return (folder, tree);
    }

    private CodeElementViewModel Code(string title) => _h.Board.Items.OfType<CodeElementViewModel>().Single(c => c.Title == title);

    private int CodeCards => _h.Board.Items.OfType<CodeElementViewModel>().Count();

    // ---------------------------------------------------------------- the empty card

    [Fact]
    public void ANewCard_IsEmpty_AndTakesAFolderByChoosingDroppingOrPasting() => ElementScreen.OnUi(async () =>
    {
        FolderShortcutElementViewModel card = await NewAsync();
        Assert.True(card.AsksForTarget);
        Assert.Equal("Folder", card.Title);
        Assert.Equal(new Size(320, 300), new Size(card.Width, card.Height));
        Assert.Null(card.Tree);
        Assert.False(card.HasFileOnDisk);
        Assert.Equal("card.choose", card.GetPrimaryAction(_h.Board.CreateActionContext())?.Id);

        _picked = null; // cancelled
        await ((AsyncRelayCommand)card.ChangeTargetCommand).ExecuteAsync(null);
        Assert.True(card.AsksForTarget);
        Assert.Contains(card, _h.Board.Items);

        _picked = _folder.At("src");
        await ((AsyncRelayCommand)card.ChangeTargetCommand).ExecuteAsync(null);
        Assert.Equal("src", card.Title);
        Assert.Equal(_folder.At("src"), (await _h.Items.GetByIdAsync(card.Id))!.FilePath);
        Assert.Equal("Change Folder…", card.ChangeTargetLabel);

        FolderShortcutElementViewModel dropped = await NewAsync();
        await ((AsyncRelayCommand<string>)dropped.UseFileCommand!).ExecuteAsync(_folder.At("readme.md"));
        Assert.Equal("That is not a folder.", dropped.EmptyNotice);
        Assert.True(dropped.AsksForTarget);
        await ((AsyncRelayCommand<string>)dropped.UseFileCommand!).ExecuteAsync(_folder.At("docs"));
        Assert.Equal("docs", dropped.Title);

        FolderShortcutElementViewModel pasted = await NewAsync();
        _h.Clipboard.SetText("just words");
        Assert.False(await pasted.PasteAsync()); // the pad takes it
        _h.Clipboard.SetText($"\"{_folder.At("src")}\" ");
        Assert.True(await pasted.PasteAsync());
        Assert.Equal(_folder.At("src"), pasted.TargetPath);
        _h.Clipboard.SetText(_folder.At("docs"));
        Assert.False(await pasted.PasteAsync());
    });

    [Fact]
    public void AMissingFolder_IsNotOffered() => ElementScreen.OnUi(async () =>
    {
        (FolderShortcutElementViewModel card, FolderTreeViewModel tree) = await ShowFolderAsync();
        Assert.True(card.HasFileOnDisk);
        tree.Deactivate();
        Directory.Move(_folder.Path, _folder.Path + "_away");
        try
        {
            tree.Activate();
            await UntilAsync(() => !card.HasFileOnDisk, "the card knowing it");
            IReadOnlyList<ActionDescriptor> actions = card.GetActions(_h.Board.CreateActionContext());
            Assert.DoesNotContain(actions, a => a.Id is "card.openExternal" or "card.reveal");
            Assert.Contains(actions, a => a.Id == "card.edit");
            tree.Deactivate();
        }
        finally
        {
            Directory.Move(_folder.Path + "_away", _folder.Path);
        }
    });

    // ---------------------------------------------------------------- files

    [Fact]
    public void ATextFile_OpensInACodeCard_OnlyOnce_AsOneUndoStep() => ElementScreen.OnUi(async () =>
    {
        (FolderShortcutElementViewModel card, FolderTreeViewModel tree) = await ShowFolderAsync();
        await tree.OpenAsync(tree.Row("src"));
        await UntilAsync(() => tree.Rows.Count == 2, "src");
        await tree.OpenAsync(tree.Row("App"));
        await UntilAsync(() => tree.Rows.Any(r => r.Name == "Program.cs"), "App");
        FolderRow row = tree.Row("Program.cs");
        await tree.OpenAsync(row);

        CodeElementViewModel code = Code("Program.cs");
        Assert.Equal("class Program\r\n{\r\n}\r\n", code.TextContent);
        Assert.Equal("csharp", code.Model.CodeLanguage);
        Assert.False(code.IsAutoLanguage);
        Assert.True(code.X >= card.X + card.Width);
        Assert.True(code.IsSelected);
        Assert.Null(code.Model.FilePath); // so nothing offers to run it, and no other program is told of it
        Assert.Empty(await _h.ReloadConnectionsAsync(_pad.Id));

        await card.OpenFileAsync(row);
        Assert.Equal(1, CodeCards);
        await _h.History.UndoAsync();
        await UntilAsync(() => CodeCards == 0, "the undo");
        await card.OpenFileAsync(row);
        Assert.Equal(1, CodeCards);
        Assert.Empty(_h.Shell.OpenedPaths);
        tree.Deactivate();
    });

    [Fact]
    public void ACopyOfACodeCard_KeepsTheTextButNotTheFile() => ElementScreen.OnUi(async () =>
    {
        (FolderShortcutElementViewModel card, FolderTreeViewModel tree) = await ShowFolderAsync();
        await card.OpenFileAsync(tree.Row("readme.md"));
        CodeElementViewModel code = Code("readme.md");
        Assert.NotNull(CodeFileLink.Of(code.Model));
        Board other = await _h.CreatePadAsync("Other");
        foreach (Guid pad in new[] { _pad.Id, other.Id })
        {
            var rewriter = new CardGraphRewriter(_h.Items, _h.Connections, _h.Vault, _h.Clock, _h.History, DefaultCardPlainTextProvider.Instance);
            CardGraphResult copied = await rewriter.TransferAsync(new CardTransferRequest([code.Id], pad, Copy: true));
            CanvasItem copy = Assert.Single(copied.Change.ItemsAfter, i => i.Id != code.Id);
            Assert.Equal(code.TextContent, copy.TextContent);
            Assert.Null(CodeFileLink.Of(copy));
        }

        tree.Deactivate();
    });

    [Fact]
    public void AProgramOrScript_IsNeverStarted() => ElementScreen.OnUi(async () =>
    {
        byte[] program = [0x4D, 0x5A, 0, 1, 2];
        string[] programs = ["setup.exe", "tool.com", "saver.scr", "App.lnk", "pack.msi", "old.pif"];
        string[] scripts = ["run.bat", "run.cmd", "go.ps1", "a.vbs", "a.js", "key.reg", "page.hta", "site.url"];
        foreach (string name in programs)
        {
            _folder.Write(name, program);
        }

        foreach (string name in scripts)
        {
            _folder.Write(name, "echo hello");
        }

        (FolderShortcutElementViewModel card, FolderTreeViewModel tree) = await ShowFolderAsync();
        foreach (string name in programs)
        {
            await tree.OpenAsync(tree.Row(name));
            Assert.Equal(_folder.At(name), _h.Shell.RevealedPaths[^1]);
            Assert.Contains("was not started", tree.Notice?.Text);
        }

        foreach (string name in scripts)
        {
            await tree.OpenAsync(tree.Row(name));
            CodeElementViewModel code = Code(name);
            Assert.Equal("echo hello", code.TextContent);
            Assert.DoesNotContain(code.GetActions(_h.Board.CreateActionContext()), a => a.Id == "card.openExternal");
        }

        foreach (string name in programs.Concat(scripts))
        {
            Assert.DoesNotContain(card.ActionsFor(tree.Row(name)), a => a.Id == "row.windows");
        }

        // A folder with a program's name, or beside one of that name, opens as a folder.
        Directory.CreateDirectory(_folder.At("setup"));
        await tree.RefreshAsync();
        await RunAsync(card, tree.Row("setup"), "row.windows");
        Assert.Equal(_folder.At("setup") + "\\", Assert.Single(_h.Shell.OpenedPaths));
        tree.Deactivate();
    });

    [Fact]
    public void OtherFiles_OpenInWindows_AndWhatCannotBeShownSaysSo() => ElementScreen.OnUi(async () =>
    {
        _folder.Write("photo.png", [1, 2, 3]);
        _folder.Write("report.docx", [0x50, 0x4B, 0, 0]);
        _folder.Write("huge.log", new string('x', 5 * 1024 * 1024));
        (FolderShortcutElementViewModel card, FolderTreeViewModel tree) = await ShowFolderAsync();
        await tree.OpenAsync(tree.Row("photo.png"));
        await tree.OpenAsync(tree.Row("report.docx"));
        Assert.Equal([_folder.At("photo.png"), _folder.At("report.docx")], _h.Shell.OpenedPaths);
        Assert.DoesNotContain(card.ActionsFor(tree.Row("photo.png")), a => a.Id == "row.code");

        await tree.OpenAsync(tree.Row("huge.log"));
        Assert.StartsWith("huge.log is too big for a card", tree.Notice?.Text);
        Assert.Equal("Open in Windows", tree.Notice?.Label);
        await ((AsyncRelayCommand)tree.Notice!.Command!).ExecuteAsync(null);
        Assert.Equal(_folder.At("huge.log"), _h.Shell.OpenedPaths[^1]);

        await RunAsync(card, tree.Row("report.docx"), "row.code");
        Assert.Equal("report.docx is not a text file.", tree.Notice?.Text);
        using (new FileStream(_folder.At("readme.md"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            await tree.OpenAsync(tree.Row("readme.md"));
            Assert.Contains("can't be read", tree.Notice?.Text);
        }

        Assert.Equal(0, CodeCards);
        tree.Deactivate();
    });

    [Fact]
    public void TheMenuOfARow_CopiesShowsAndAdds() => ElementScreen.OnUi(async () =>
    {
        (FolderShortcutElementViewModel card, FolderTreeViewModel tree) = await ShowFolderAsync();
        Assert.Equal(["Open", "Open in Code Card", "Open in Windows", "Show in Explorer", "Copy Path", "Add to This Pad"], card.ActionsFor(tree.Row("readme.md")).Select(a => a.Label));
        Assert.Equal(["Open", "Open in Windows", "Show in Explorer", "Open in Terminal", "Copy Path", "Add to This Pad"], card.ActionsFor(tree.Row("src")).Select(a => a.Label));

        card.ActionsFor(tree.Row("readme.md")).Single(a => a.Id == "row.copyPath").Command!.Execute(null);
        Assert.Equal(_folder.At("readme.md"), _h.Clipboard.LastSetText);
        await RunAsync(card, tree.Row("readme.md"), "row.reveal");
        Assert.Equal(_folder.At("readme.md"), _h.Shell.RevealedPaths[^1]);
        await RunAsync(card, tree.Row("src"), "row.add");
        FolderShortcutElementViewModel added = _h.Board.Items.OfType<FolderShortcutElementViewModel>().Single(f => f != card);
        Assert.Equal(_folder.At("src"), added.TargetPath);
        Assert.True(added.X >= card.X + card.Width);

        // "Open" shows the folder that is looked at.
        await tree.OpenAsync(tree.Row("src"));
        await ((AsyncRelayCommand)tree.OpenCommand).ExecuteAsync(null);
        Assert.Equal(_folder.At("src") + "\\", _h.Shell.OpenedPaths[^1]);

        IReadOnlyList<ActionDescriptor> menu = card.GetActions(_h.Board.CreateActionContext(), ActionPlacement.ContextMenu);
        Assert.Contains(menu, a => a.Id == "folder.refresh");
        Assert.False(menu.Single(a => a.Id == "folder.showHidden").IsChecked);
        tree.Deactivate();
    });

    // ---------------------------------------------------------------- what must not leave the card

    [Fact]
    public void TheListing_IsNowhereButOnTheScreen() => ElementScreen.OnUi(async () =>
    {
        (FolderShortcutElementViewModel card, FolderTreeViewModel tree) = await ShowFolderAsync();
        tree.Toggle(tree.Row("src"));
        await UntilAsync(() => tree.Rows.Any(r => r.Name == "Core"), "src");
        await card.Host!.SaveElementAsync(card);
        CanvasItem stored = (await _h.Items.GetByIdAsync(card.Id))!;
        string[] everything =
        [
            System.Text.Json.JsonSerializer.Serialize(stored), card.ToPlainText(), card.ToMarkdown(), DefaultCardPlainTextProvider.Instance.GetPlainText(stored) ?? string.Empty,
            System.Text.Json.JsonSerializer.Serialize(Maswadda.Application.Sharing.SharedCards.From(stored, new HashSet<Guid> { stored.Id }, null))
        ];
        foreach (string text in everything)
        {
            Assert.DoesNotContain("readme", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Core", text, StringComparison.Ordinal);
        }

        Assert.DoesNotContain(Path.GetFileName(_folder.Path), everything[^1], StringComparison.OrdinalIgnoreCase); // guests get no path either

        // A code card made from a file does not tell a guest where the file is.
        await card.OpenFileAsync(tree.Row("readme.md"));
        string shared = System.Text.Json.JsonSerializer.Serialize(Maswadda.Application.Sharing.SharedCards.From(Code("readme.md").Model, new HashSet<Guid>(), null));
        Assert.Contains("# Shop", shared);
        Assert.DoesNotContain(Path.GetFileName(_folder.Path), shared, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(CodeFileLink.MetadataName, shared, StringComparison.OrdinalIgnoreCase);
        tree.Deactivate();
    });

    // ---------------------------------------------------------------- the window

    [Fact]
    [RunsAlone]
    public void AHangingDisk_HoldsUpNothingOnTheCard() => HiddenDesktop.Run(async () =>
    {
        _disk.Window = Thread.CurrentThread;
        (FolderShortcutElementViewModel card, FolderTreeViewModel tree) = await ShowFolderAsync();
        FolderRow readme = tree.Row("readme.md");
        FolderShortcutElementViewModel empty = await NewAsync();
        (Window window, _) = await ShowAsync(card, "Light");
        _disk.Hangs = true;
        using (var pause = new WindowPause())
        {
            _ = card.OpenFileAsync(readme);
            _ = ((AsyncRelayCommand<string>)empty.UseFileCommand!).ExecuteAsync(_folder.At("src"));
            _h.Clipboard.SetText(_folder.At("src"));
            _ = empty.PasteAsync();
            _ = tree.RefreshAsync();
            await tree.OpenAsync(tree.Row("src"));
            Assert.True(card.HasFileOnDisk);
            _ = card.GetActions(_h.Board.CreateActionContext());
            await UntilAsync(() => tree.Problem is not null, "the card saying so", 30);
            output.WriteLine($"Longest pause while the disk hangs: {pause.Longest.TotalMilliseconds:N0} ms");
            // Alone it is under 20 ms; other tests of the same process add up to half a second. The disk would hold it for seconds.
            Assert.True(pause.Longest < TimeSpan.FromMilliseconds(1000), pause.Longest.ToString());
        }

        window.Close();
        tree.Deactivate();
    });

    [Fact]
    public void EmojiInANameOfAFile_IsInColour_AndSearchStillFindsIt() => HiddenDesktop.Run(async () =>
    {
        const string Name = "party \U0001F389.txt";
        File.WriteAllText(_folder.At(Name), "cake");
        (FolderShortcutElementViewModel card, FolderTreeViewModel tree) = await ShowFolderAsync();
        (Window window, ElementChrome chrome) = await ShowAsync(card, "Light");
        await UntilAsync(() => In<Maswadda.App.Emoji.EmojiPicture>(chrome).Any(), "the picture");
        Assert.Single(In<Maswadda.App.Emoji.EmojiPicture>(chrome));
        Assert.Equal(Name, tree.Row(Name).Name);

        tree.SearchCommand.Execute(null);
        tree.Query = "party";
        await UntilAsync(() => tree.Results.Any(r => r.Name == Name), "the file");
        window.Close();
        tree.Deactivate();
    });

    [Fact]
    [RunsAlone]
    public void AFolderOfFiftyThousandFiles_ScrollsAndNeverHoldsUpTheWindow() => HiddenDesktop.Run(async () =>
    {
        const int Files = 50_000;
        string big = Directory.CreateDirectory(_folder.At("big")).FullName;
        Parallel.For(0, Files, i => File.Create(Path.Combine(big, $"part-{i:D5}.txt")).Dispose());
        FolderShortcutElementViewModel card = await NewAsync();
        (Window window, ElementChrome chrome) = await ShowAsync(card, "Light");
        using (var pause = new WindowPause())
        {
            await ((AsyncRelayCommand<string>)card.UseFileCommand!).ExecuteAsync(big);
            FolderTreeViewModel tree = card.Tree!;
            await UntilAsync(() => tree.Rows.Count == FolderRow.FirstPage + 1, "the first page");
            Assert.Equal("… 49,800 more", tree.Rows[^1].Text);
            output.WriteLine($"Opening {Files:N0} files: {pause.Longest.TotalMilliseconds:N0} ms");
            for (int page = 0; page < 5; page++)
            {
                tree.MoreCommand.Execute(tree.Rows[^1]);
                await HiddenDesktop.SettleAsync();
            }

            Assert.Equal(5201, tree.Rows.Count);
            Assert.InRange(In<ListBoxItem>(chrome).Count(), 5, 60); // only what is in view is drawn
            output.WriteLine($"... and 5,000 more rows: {pause.Longest.TotalMilliseconds:N0} ms");
            await tree.RefreshAsync();
            tree.IsSearchOpen = true;
            tree.Query = "4999";
            await UntilAsync(() => tree.SearchState == "15 found", "the search");
            tree.IsSearchOpen = false;
            await HiddenDesktop.SettleAsync();
            output.WriteLine($"Longest pause of the window's thread with {Files:N0} files: {pause.Longest.TotalMilliseconds:N0} ms");
            Assert.True(pause.Longest < TimeSpan.FromMilliseconds(500), pause.Longest.ToString());
        }

        window.Close();
        await HiddenDesktop.SettleAsync();
    });

    [Fact]
    public void Keys_WorkAsInExplorer() => HiddenDesktop.Run(async () =>
    {
        (FolderShortcutElementViewModel card, FolderTreeViewModel tree) = await ShowFolderAsync();
        (Window window, ElementChrome chrome) = await ShowAsync(card, "Light");
        FolderRowList list = In<FolderRowList>(chrome).First(l => l.IsVisible);
        list.Focus();
        await HiddenDesktop.PressAsync(window, Key.Down);
        Assert.Equal("docs", tree.Selected?.Name);
        await HiddenDesktop.TypeAsync(window, "r");
        Assert.Equal("readme.md", tree.Selected?.Name);
        await HiddenDesktop.PressAsync(window, Key.Home);
        await HiddenDesktop.PressAsync(window, Key.Down);
        Assert.Equal("src", tree.Selected?.Name);

        await HiddenDesktop.PressAsync(window, Key.Right);
        await UntilAsync(() => tree.Rows.Any(r => r.Name == "Core"), "src in place");
        await HiddenDesktop.PressAsync(window, Key.Right);
        Assert.Equal("App", tree.Selected?.Name);
        await HiddenDesktop.PressAsync(window, Key.Left);
        await HiddenDesktop.PressAsync(window, Key.Left);
        Assert.Equal("src", tree.Selected?.Name);
        Assert.False(tree.Row("src").IsOpen);

        await HiddenDesktop.PressAsync(window, Key.Enter);
        await UntilAsync(() => tree.Current.Name == "src" && tree.Rows.Count == 2, "src");
        await HiddenDesktop.PressAsync(window, Key.Back);
        Assert.Same(tree.Root, tree.Current);
        Assert.Equal("src", tree.Selected?.Name);
        Assert.True(list.IsKeyboardFocusWithin);

        // The window asks the card first for these.
        Assert.True(FolderTreePanel.TakesKey(Key.Delete, ModifierKeys.None));
        Assert.True(FolderTreePanel.TakesKey(Key.F, ModifierKeys.Control));
        Assert.False(FolderTreePanel.TakesKey(Key.K, ModifierKeys.Control));
        await UntilAsync(() => Keyboard.FocusedElement is FolderSearchBox, "the search box");
        await HiddenDesktop.TypeAsync(window, "order");
        await UntilAsync(() => tree.Results.Count == 1, "the result");
        await HiddenDesktop.PressAsync(window, Key.Down);
        Assert.Equal("Order.cs", tree.SelectedResult?.Name);
        Assert.True(FolderTreePanel.TakesKey(Key.Escape, ModifierKeys.None));
        await UntilAsync(() => list.IsKeyboardFocusWithin, "the list again");
        Assert.False(tree.IsSearchOpen);
        Assert.False(FolderTreePanel.TakesKey(Key.Escape, ModifierKeys.None));
        window.Close();
        tree.Deactivate();
    });

    [Fact]
    public void AClickSelects_AndADoubleClickOpens() => HiddenDesktop.Run(async () =>
    {
        (FolderShortcutElementViewModel card, FolderTreeViewModel tree) = await ShowFolderAsync();
        (Window window, ElementChrome chrome) = await ShowAsync(card, "Light");
        ListBoxItem src = In<ListBoxItem>(chrome).Single(i => (i.DataContext as FolderRow)?.Name == "src");
        src.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonDownEvent, Source = src });
        Assert.Equal("src", tree.Selected?.Name);
        Assert.Same(tree.Root, tree.Current);

        // A double-click on the arrow is two clicks on the arrow.
        Button arrow = In<Button>(src).First(b => b.IsVisible);
        DoubleClick(arrow);
        Assert.Same(tree.Root, tree.Current);
        DoubleClick(src);
        Assert.Equal("src", tree.Current.Name);
        window.Close();
        tree.Deactivate();
    });

    [Fact]
    public void APictureOfThePad_ShowsNoNamesOfFiles() => HiddenDesktop.Run(async () =>
    {
        (FolderShortcutElementViewModel card, FolderTreeViewModel tree) = await ShowFolderAsync();
        (Window window, ElementChrome chrome) = await ShowAsync(card, "Light");
        FolderTreePanel panel = In<FolderTreePanel>(chrome).Single();
        CardSnapshotSource source = Assert.Single(CardSnapshotRegistry.Current, s => s.Host == panel);
        Assert.IsType<DrawingImage>(await source.CaptureAsync(CancellationToken.None));
        Assert.True(In<FolderRowList>(panel).Any());
        window.Close();
        await HiddenDesktop.SettleAsync();
        Assert.DoesNotContain(CardSnapshotRegistry.Current, s => s.Host == panel);
        tree.Deactivate();
    });

    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public void Pictures(string theme) => HiddenDesktop.Run(async () =>
    {
        FolderShortcutElementViewModel empty = await NewAsync();
        await PictureAsync(empty, theme, "empty");
        (FolderShortcutElementViewModel card, FolderTreeViewModel tree) = await ShowFolderAsync();
        tree.Toggle(tree.Row("src"));
        await UntilAsync(() => tree.Rows.Any(r => r.Name == "App"), "src");
        tree.Toggle(tree.Row("App"));
        await UntilAsync(() => tree.Rows.Any(r => r.Name == "Program.cs"), "App");
        tree.Selected = tree.Row("Program.cs");
        await PictureAsync(card, theme, "project");
        tree.IsSearchOpen = true;
        tree.Query = "re";
        await UntilAsync(() => tree.SearchState == "3 found", "the search");
        await PictureAsync(card, theme, "search");
        await tree.OpenAsync(tree.Results.Single(r => r.Name == "Core"));
        tree.Notice = new FolderNotice("huge.log is too big for a card (5,120 KB; the limit in Settings is 256 KB).", "Open in Windows", tree.OpenCommand);
        await UntilAsync(() => tree.Rows.Any(r => r.Name == "Order.cs"), "Core");
        await PictureAsync(card, theme, "subfolder");
        await tree.OpenAsync(tree.Row("Order.cs"));
        await PictureAsync(Code("Order.cs"), theme, "code-card");
        tree.Deactivate();

        CanvasItemViewModel small = (await _h.Board.CreateElementAtAsync(CanvasItemType.FolderShortcut, 0, 0, title: "Shop", textContent: _folder.Path, filePath: _folder.Path, enterEditMode: false, size: new Size(280, 124)))!;
        await PictureAsync(small, theme, "small");
        CanvasItemViewModel missing = (await _h.Board.CreateElementAtAsync(CanvasItemType.FolderShortcut, 0, 0, title: "Old project", textContent: _folder.At("gone"), filePath: _folder.At("gone"), enterEditMode: false))!;
        await PictureAsync(missing, theme, "missing");
        _disk.Hangs = true;
        CanvasItemViewModel slow = (await _h.Board.CreateElementAtAsync(CanvasItemType.FolderShortcut, 0, 0, title: "Network", textContent: _folder.At("docs"), filePath: _folder.At("docs"), enterEditMode: false))!;
        await PictureAsync(slow, theme, "loading");
    });

    private static async Task PictureAsync(CanvasItemViewModel card, string theme, string name)
    {
        (Window window, ElementChrome chrome) = await ShowAsync(card, theme);
        await Task.Delay(350);
        await HiddenDesktop.SettleAsync();
        foreach (System.Windows.Shapes.Path icon in In<System.Windows.Shapes.Path>(chrome).Where(p => p is { Name: "Icon", DataContext: FolderRow }))
        {
            icon.Data = (Geometry)window.FindResource(((FolderRow)icon.DataContext).IconKey); // the app's converter looks in the Application, which tests have none of
        }

        await HiddenDesktop.SettleAsync();
        CardPictures.Save((FrameworkElement)window.Content, $"folder-{name}-{theme}", 2);
        Assert.True(chrome.ActualWidth > 0);
        window.Close();
    }

    /// <summary>What Windows tells of a second quick click; only WPF itself can write the count.</summary>
    private static void DoubleClick(UIElement on)
    {
        var click = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = Mouse.MouseDownEvent };
        typeof(MouseButtonEventArgs).GetField("_count", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(click, 2);
        Assert.Equal(2, click.ClickCount);
        on.RaiseEvent(click);
    }

    private async Task RunAsync(FolderShortcutElementViewModel card, FolderRow row, string action) =>
        await ((AsyncRelayCommand)card.ActionsFor(row).Single(a => a.Id == action).Command!).ExecuteAsync(null);

    private static async Task<(Window, ElementChrome)> ShowAsync(CanvasItemViewModel card, string theme)
    {
        var chrome = new ElementChrome { DataContext = card, Width = card.Width, Height = card.Height };
        ResourceDictionary resources = ElementScreen.LoadResources(theme);
        Border host = ElementScreen.Host(chrome);
        host.Background = (Brush)resources["WindowBackgroundBrush"];
        host.Padding = new Thickness(16);
        var window = new Window { Resources = resources, Content = host, SizeToContent = SizeToContent.WidthAndHeight, WindowStyle = WindowStyle.None };
        window.Show();
        window.Activate();
        await HiddenDesktop.SettleAsync();
        return (window, chrome);
    }

    private static IEnumerable<T> In<T>(DependencyObject root)
        where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is T match)
            {
                yield return match;
            }

            foreach (T inner in In<T>(child))
            {
                yield return inner;
            }
        }
    }
}
