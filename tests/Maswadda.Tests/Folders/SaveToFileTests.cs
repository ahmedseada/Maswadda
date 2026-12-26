using System.Windows;
using Maswadda.App.Actions;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Tests.Elements;
using Maswadda.Tests.TestDoubles;
using Maswadda.Tests.WritingHelp;
using Xunit;
using Xunit.Abstractions;
using static Maswadda.Tests.Folders.FolderTestKit;

namespace Maswadda.Tests.Folders;

/// <summary>"Save to File" on a Code card that came from the folder view. It writes only in the test's temp folder.</summary>
public sealed class SaveToFileTests(ITestOutputHelper output) : IAsyncLifetime
{
    private readonly TestFolder _folder = TestFolder.Project();
    private readonly HangingDisk _disk = new() { Hangs = false };
    private readonly ScriptedDialogs _dialogs = new(accept: false);
    private PadWorkspaceHarness _h = null!;
    private Board _pad = null!;

    private string Greeting => _folder.At("src/App/Greeting.cs");

    public async Task InitializeAsync()
    {
        _h = await PadWorkspaceHarness.CreateAsync(tools: new ElementTools(dialogs: _dialogs), appServices: h => new DictionaryServiceProvider(h.Services)
            .Add<IShellLauncherPort>(h.Shell).Add<IClipboardPort>(h.Clipboard).Add<IFolderDisk>(_disk));
        _pad = await _h.CreatePadAsync("Pad");
        await _h.Main.InitializeAsync();
        await _h.Main.ShowPadAsync(_pad.Id);
    }

    public async Task DisposeAsync()
    {
        _disk.Dispose();
        await _h.DisposeAsync();
        _folder.Dispose();
    }

    private async Task<CodeElementViewModel> OpenAsync(string path)
    {
        string parent = Path.GetDirectoryName(path)!;
        var folder = (FolderShortcutElementViewModel)(await _h.Board.CreateElementAtAsync(CanvasItemType.FolderShortcut, 0, 0, title: "Folder", textContent: parent, filePath: parent, enterEditMode: false))!;
        FolderTreeViewModel tree = folder.Tree!;
        tree.Activate();
        await UntilAsync(() => !tree.IsLoading, "the folder");
        await tree.OpenAsync(tree.Row(Path.GetFileName(path)));
        tree.Deactivate();
        return _h.Board.Items.OfType<CodeElementViewModel>().Single(c => c.Title == Path.GetFileName(path));
    }

    private static async Task TypeAsync(CodeElementViewModel code, string text)
    {
        code.TextContent = text;
        await code.Host!.CommitElementEditAsync(code);
    }

    [Fact]
    public void TheButton_ShowsOnlyWhileTheTextDiffers_AndSavingWritesTheFile() => ElementScreen.OnUi(async () =>
    {
        CodeElementViewModel code = await OpenAsync(Greeting);
        await Task.Delay(500);
        Assert.False(code.IsDifferentFromFile);
        await TypeAsync(code, "class Greeting { int X; }");
        await UntilAsync(() => code.IsDifferentFromFile, "the button");
        Assert.Equal("class Greeting { }", File.ReadAllText(Greeting)); // nothing is written without the click

        await code.SaveToFileAsync();
        Assert.Equal("class Greeting { int X; }", File.ReadAllText(Greeting));
        await UntilAsync(() => !code.IsDifferentFromFile, "the button to go");
        Assert.Empty(_dialogs.Asked);

        // Again without a question, also after the pad is opened anew.
        await _h.Main.ShowPadAsync((await _h.CreatePadAsync("Other")).Id);
        await _h.Main.ShowPadAsync(_pad.Id);
        CodeElementViewModel again = _h.Board.Items.OfType<CodeElementViewModel>().Single();
        Assert.NotNull(again.SourceFile);
        await TypeAsync(again, "class Greeting { int Y; }");
        await again.SaveToFileAsync();
        Assert.Equal("class Greeting { int Y; }", File.ReadAllText(Greeting));
        Assert.Empty(_dialogs.Asked);
    });

    [Fact]
    public void AFileThatChangedMeanwhile_IsAskedAbout_AndKeptOrReplaced() => ElementScreen.OnUi(async () =>
    {
        CodeElementViewModel code = await OpenAsync(Greeting);
        await TypeAsync(code, "mine");
        File.WriteAllText(Greeting, "somebody else's");
        await code.SaveToFileAsync();
        Assert.Equal("File Changed", Assert.Single(_dialogs.Asked).Title);
        Assert.Equal("somebody else's", File.ReadAllText(Greeting));
        _dialogs.Accept = true;
        await code.SaveToFileAsync();
        Assert.Equal("mine", File.ReadAllText(Greeting));

        File.Delete(Greeting);
        _dialogs.Accept = false;
        await code.SaveToFileAsync();
        Assert.Equal("File Not There", _dialogs.Asked[^1].Title);
        Assert.False(File.Exists(Greeting));
        _dialogs.Accept = true;
        await code.SaveToFileAsync();
        Assert.Equal("mine", File.ReadAllText(Greeting));
    });

    [Fact]
    public void Undo_ChangesTheCardAndNotTheFile_AndTheNextSaveKnowsTheFile() => ElementScreen.OnUi(async () =>
    {
        CodeElementViewModel code = await OpenAsync(Greeting);
        await TypeAsync(code, "changed");
        await code.SaveToFileAsync();
        await _h.History.UndoAsync();
        await UntilAsync(() => code.TextContent == "class Greeting { }", "the undo");
        Assert.Equal("changed", File.ReadAllText(Greeting));
        await UntilAsync(() => code.IsDifferentFromFile, "the button");
        await code.SaveToFileAsync();
        Assert.Equal("class Greeting { }", File.ReadAllText(Greeting));
        Assert.Empty(_dialogs.Asked);
    });

    [Fact]
    public void ACopy_HasNoFileToSaveTo() => ElementScreen.OnUi(async () =>
    {
        CodeElementViewModel code = await OpenAsync(Greeting);
        Assert.Contains(code.GetActions(_h.Board.CreateActionContext()), a => a.Id == "code.saveToFile");
        CodeElementViewModel copy = (CodeElementViewModel)(await _h.Board.CreateElementAtAsync(CanvasItemType.Code, 900, 0, title: "copy", textContent: code.TextContent, enterEditMode: false))!;
        copy.Model.SetMetadata(code.Model.Metadata, DateTimeOffset.UtcNow);
        copy.RefreshFromModel();
        await TypeAsync(copy, "from the copy");
        await copy.SaveToFileAsync();
        await Task.Delay(500);
        Assert.False(copy.IsDifferentFromFile);
        Assert.DoesNotContain(copy.GetActions(_h.Board.CreateActionContext()), a => a.Id == "code.saveToFile");
        Assert.Equal("class Greeting { }", File.ReadAllText(Greeting));
    });

    [Fact]
    [RunsAlone]
    public void AHangingDisk_HoldsUpNothing() => ElementScreen.OnUi(async () =>
    {
        CodeElementViewModel code = await OpenAsync(Greeting);
        code.TextContent = "class Greeting { int X; }";
        _disk.Window = Thread.CurrentThread;
        _disk.Hangs = true;
        using var pause = new WindowPause();
        Task saving = code.SaveToFileAsync();
        await Task.Delay(1500);
        Assert.False(saving.IsCompleted);
        output.WriteLine($"Longest pause while a save hangs: {pause.Longest.TotalMilliseconds:N0} ms");
        Assert.True(pause.Longest < TimeSpan.FromMilliseconds(300), pause.Longest.ToString());
        _disk.Dispose(); // the disk wakes up
        await saving;
        Assert.Equal("class Greeting { int X; }", File.ReadAllText(Greeting));
    });

    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public void Picture(string theme) => HiddenDesktop.Run(async () =>
    {
        CodeElementViewModel code = await OpenAsync(_folder.At("src/App/Program.cs"));
        code.TextContent = "class Program\r\n{\r\n    static void Main() { }\r\n}\r\n";
        await UntilAsync(() => code.IsDifferentFromFile, "the button");
        ResourceDictionary resources = ElementScreen.LoadResources(theme);
        System.Windows.Controls.Border host = ElementScreen.Host(new ElementChrome { DataContext = code, Width = code.Width, Height = code.Height });
        host.Background = (System.Windows.Media.Brush)resources["WindowBackgroundBrush"];
        host.Padding = new Thickness(16);
        var window = new Window { Resources = resources, Content = host, SizeToContent = SizeToContent.WidthAndHeight, WindowStyle = WindowStyle.None };
        window.Show();
        await HiddenDesktop.SettleAsync();
        CardPictures.Save(host, $"folder-save-{theme}", 2);
        window.Close();
    });
}
