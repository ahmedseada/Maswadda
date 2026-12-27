using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.Elements;
using Maswadda.App.Giphy;
using Maswadda.App.ScreenTools;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Application.Mcp;
using Maswadda.Application.Ports;
using Maswadda.Application.Sharing;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Tests.Elements;
using Maswadda.Tests.TestDoubles;
using Maswadda.Tests.WritingHelp;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.ScreenTools;

/// <summary>The Ruler and Screen to GIF cards on a pad, with a pretend user who marks and made-up pictures instead of the screen.</summary>
[Collection(PauseTests.Name)]
public sealed class ScreenCardTests(ITestOutputHelper output) : IAsyncLifetime
{
    private readonly string _folder = Directory.CreateTempSubdirectory("MaswaddaScreen_").FullName;
    private readonly PretendPicker _picker = new(new PixelLine(new(-700, 40), new(-61, 519)));
    private readonly MadeUpScreen _screen = new();
    private PadWorkspaceHarness _h = null!;
    private Board _pad = null!;
    private ScreenGifs _gifs = null!;

    private string Temp => Path.Combine(_folder, "Temp");

    public async Task InitializeAsync()
    {
        _gifs = new ScreenGifs(_screen, _picker, new ScreenGifLimits { Length = TimeSpan.FromSeconds(5) }, Temp);
        _h = await PadWorkspaceHarness.CreateAsync(dialogs: new ScriptedDialogs(accept: true),
            appServices: h => new DictionaryServiceProvider(h.Services).Add<IClipboardPort>(h.Clipboard).Add<IScreenPicker>(_picker).Add(_gifs));
        _pad = await _h.CreatePadAsync("Pad");
        await _h.Main.InitializeAsync();
        await _h.Main.ShowPadAsync(_pad.Id);
    }

    public async Task DisposeAsync()
    {
        _gifs.Dispose();
        await _h.DisposeAsync();
        await Eventually.TrueAsync(() =>
        {
            try
            {
                if (Directory.Exists(_folder))
                {
                    Directory.Delete(_folder, recursive: true);
                }

                return true;
            }
            catch (IOException)
            {
                return false;
            }
        });
    }

    [Fact]
    public void TheRuler_KeepsTheLastSize_CopiesIt_AndUndoTakesItBack() => HiddenDesktop.Run(async () =>
    {
        var card = (RulerElementViewModel)(await _h.Board.CreateRegisteredElementAsync(CanvasItemType.Ruler, new Point(100, 100), new NewCardTests.NoAnswers()))!;
        Assert.False(card.HasSize || card.HasContent);
        Assert.Empty(_picker.Asked);
        (Window window, ElementChrome chrome) = await SmallCard.ShowAsync(card);
        Assert.Equal(1, SmallCard.In<Button>(chrome).Single(b => b.Command == card.MeasureCommand).Opacity);
        await RunAsync(card.MeasureCommand);
        Assert.Equal([ScreenPickKind.Measure], _picker.Asked);
        Assert.Equal(("640 × 480 px", "Distance 800 px"), (card.Size, card.Distance));
        Assert.True(card.CanMeasure);
        Assert.Equal("640 × 480 px, distance 800 px", RulerElementCore.Load((await _h.Items.GetByIdAsync(card.Id))!.TextContent).ToPlainText());
        card.CopySizeCommand.Execute(null);
        Assert.Equal("640 × 480 px", _h.Clipboard.LastSetText);

        _picker.Answer = null; // Escape before anything was marked: the size before stays
        await RunAsync(card.MeasureCommand);
        Assert.Equal("640 × 480 px", card.Size);
        Assert.True(await _h.Board.UndoAsync());
        Assert.False(card.HasSize);
        window.Close();
    });

    [Fact]
    public void ARecording_ShowsOnTheCard_AndBecomesANormalGifCard() => HiddenDesktop.Run(async () =>
    {
        ScreenGifElementViewModel card = await AddAsync<ScreenGifElementViewModel>(CanvasItemType.ScreenGif);
        (Window window, ElementChrome chrome) = await SmallCard.ShowAsync(card);
        Task recording = RunAsync(card.RecordCommand);
        await Eventually.TrueAsync(() => card.IsRecording && _screen.Taken > 5);
        Assert.False(card.CanRecord);
        Assert.NotNull(_gifs.Sign);
        await Eventually.TrueAsync(() => card.Time == "0:01 / 0:05");
        Assert.Equal([new PixelRect(-700, 40, 640, 480)], _screen.Opened.Select(o => o.Area));
        card.StopCommand.Execute(null);
        await recording;
        Assert.Null(_gifs.Sign);
        Assert.True(card.HasGif);
        Assert.Null(card.Notice);
        Assert.StartsWith("640 × 480 · ", card.GifText, StringComparison.Ordinal);
        string temp = card.GifPath!;
        Assert.StartsWith(Temp, temp, StringComparison.Ordinal);
        await HiddenDesktop.SettleAsync();
        Assert.Equal(temp, SmallCard.In<AnimatedMediaView>(chrome).Single().FilePath);
        Assert.DoesNotContain("gif", (await _h.Items.GetByIdAsync(card.Id))!.TextContent!, StringComparison.OrdinalIgnoreCase); // nothing of it is stored
        byte[] recorded = await File.ReadAllBytesAsync(temp);

        await RunAsync(card.PutOnPadCommand);
        var gif = (GiphyMediaElementViewModel)_h.Board.Items.Single(i => i.ItemType == CanvasItemType.Gif);
        Assert.Equal(recorded, await File.ReadAllBytesAsync(gif.ResolvedFilePath!));
        Assert.False(gif.HasAttribution); // not "via GIPHY"
        Assert.Equal("GIF: Screen to GIF", gif.ToPlainText());
        Assert.Contains("recorded from the screen", gif.ToMarkdown(), StringComparison.Ordinal);
        Assert.True(gif.X >= card.X + card.Width);
        Assert.True(card.IsEmpty && !card.HasGif);
        await Eventually.TrueAsync(() => !File.Exists(temp));
        Assert.True(await _h.Board.UndoAsync());
        Assert.DoesNotContain(_h.Board.Items, i => i.ItemType == CanvasItemType.Gif);
        window.Close();
    });

    [Fact]
    public void ARecording_GoesOnWhileAnotherPadIsOpen_AndIsThereAfterwards() => HiddenDesktop.Run(async () =>
    {
        ScreenGifElementViewModel card = await AddAsync<ScreenGifElementViewModel>(CanvasItemType.ScreenGif);
        ScreenGifElementViewModel second = await AddAsync<ScreenGifElementViewModel>(CanvasItemType.ScreenGif);
        card = (ScreenGifElementViewModel)_h.Board.Items.Single(i => i.Id == card.Id);
        Task recording = RunAsync(card.RecordCommand);
        await Eventually.TrueAsync(() => card.IsRecording);
        await RunAsync(second.RecordCommand);
        Assert.Equal("Another card is recording.", second.Notice);
        Board other = await _h.CreatePadAsync("Other");
        await _h.Main.ShowPadAsync(other.Id);
        await _h.Main.ShowPadAsync(_pad.Id);
        var again = (ScreenGifElementViewModel)_h.Board.Items.Single(i => i.Id == card.Id);
        Assert.True(again.IsRecording);
        again.StopCommand.Execute(null);
        await recording;
        Assert.True(again.HasGif);
        string temp = again.GifPath!;

        // A recording that was not kept goes with the next one, with "Delete Recording" and with Maswadda.
        _picker.Answer = null;
        await RunAsync(again.RecordCommand);
        Assert.Equal(temp, again.GifPath); // given up: the one before stays
        ActionDescriptor drop = again.GetActions(_h.Board.CreateActionContext()).Single(a => a.Id == "screenGif.drop");
        Assert.True(drop.TryExecute());
        Assert.True(again.IsEmpty);
        await Eventually.TrueAsync(() => !File.Exists(temp));
    });

    [Fact]
    public void TheTimeLimit_AndASmallArea_AreSaid() => HiddenDesktop.Run(async () =>
    {
        ScreenGifElementViewModel card = await AddAsync<ScreenGifElementViewModel>(CanvasItemType.ScreenGif);
        _picker.Answer = new PixelLine(new(0, 0), new(9, 90));
        await RunAsync(card.RecordCommand);
        Assert.Contains("too small", card.Notice, StringComparison.Ordinal);
        Assert.Empty(_screen.Opened);
        _picker.Answer = new PixelLine(new(0, 0), new(1919, 1079));
        await RunAsync(card.RecordCommand);
        Assert.Equal("Made smaller: it was 1920 × 1080. It ended at the limit.", card.Notice);
        Assert.StartsWith("1280 × 720 · 5.0 s · ", card.GifText, StringComparison.Ordinal);
        Assert.True(File.Exists(card.GifPath));
        _gifs.Dispose();
        Assert.Empty(Directory.GetDirectories(Temp));
    });

    [Fact]
    public async Task WhatAMaswaddaLeftBehind_IsDeleted_ButNotWhatAnotherOneUses()
    {
        string left = Directory.CreateDirectory(Path.Combine(Temp, "left")).FullName;
        string used = Directory.CreateDirectory(Path.Combine(Temp, "used")).FullName;
        await File.WriteAllTextAsync(Path.Combine(left, "in-use"), "");
        await File.WriteAllTextAsync(Path.Combine(left, "a.gif"), "x");
        await using var held = new FileStream(Path.Combine(used, "in-use"), FileMode.Create, FileAccess.Write, FileShare.None);
        using var next = new ScreenGifs(_screen, _picker, new ScreenGifLimits(), Temp);
        await next.Cleaning;
        Assert.False(Directory.Exists(left));
        Assert.True(Directory.Exists(used));
    }

    /// <summary>Loading, copying, undo, a double-click, the command palette, voice, hooks and agents never start one.</summary>
    [Fact]
    public async Task NothingButTheButton_StartsARecording_OrTakesTheScreen()
    {
        ScreenGifElementViewModel card = await AddAsync<ScreenGifElementViewModel>(CanvasItemType.ScreenGif);
        RulerElementViewModel ruler = await AddAsync<RulerElementViewModel>(CanvasItemType.Ruler);
        card = (ScreenGifElementViewModel)_h.Board.Items.Single(i => i.Id == card.Id);
        _h.Board.SelectByIds([card.Id, ruler.Id]);
        await ((AsyncRelayCommand)_h.Board.DuplicateSelectedCommand).ExecuteAsync(null);
        Assert.True(await _h.Board.UndoAsync());
        card.ActivatePrimary();
        ruler.ActivatePrimary();
        foreach (CanvasItemViewModel each in (CanvasItemViewModel[])[card, ruler])
        {
            Assert.DoesNotContain(each.GetActions(_h.Board.CreateActionContext()).SelectMany(a => a.Children.Append(a)), a => a.Command == card.RecordCommand || a.Command == ruler.MeasureCommand);
        }

        Assert.DoesNotContain(typeof(Maswadda.App.App).Assembly.GetTypes().Concat(typeof(Maswadda.Application.Automation.ICardRunner).Assembly.GetTypes()),
            t => typeof(Maswadda.Application.Automation.ICardRunner).IsAssignableFrom(t) && t.Name.Contains("Screen", StringComparison.Ordinal));
        await _h.Main.ShowPadAsync((await _h.CreatePadAsync("Other")).Id);
        await _h.Main.ShowPadAsync(_pad.Id);
        Assert.Empty(_picker.Asked);
        Assert.Empty(_screen.Opened);
    }

    [Fact]
    public async Task OthersGetOnlyAPlaceholder_AndNoCardLeavesInAnExport()
    {
        foreach (CanvasItemType type in (CanvasItemType[])[CanvasItemType.Ruler, CanvasItemType.ScreenGif])
        {
            CanvasItem item = CanvasItem.Create(_pad.Id, type, "Mine", CanvasRect.Create(0, 0, 200, 100), StorageMode.Inline, _h.Clock.UtcNow, """{"width":640,"height":480}""");
            SharedCard shared = SharedCards.From(item, new HashSet<Guid>(), null);
            Assert.Equal((SharedCard.Hidden, null), (shared.Kind, shared.Text));
            Assert.Contains("the screen of this PC", Maswadda.Application.AppExport.ExportRules.WhyNot(type), StringComparison.Ordinal);
        }

        ScreenGifElementViewModel card = await AddAsync<ScreenGifElementViewModel>(CanvasItemType.ScreenGif);
        Assert.Null(card.AiContextText);
        card.IsFixed = true; // as every card on another person's pad
        Assert.False(card.CanRecord || card.RecordCommand.CanExecute(null));
        await RunAsync(card.RecordCommand);
        Assert.Empty(_picker.Asked);
    }

    /// <summary>Measured alone; the bound of 100 ms is the owner's.</summary>
    [Fact]
    public void Recording_DoesNotStopTheWindow() => HiddenDesktop.Run(async () =>
    {
        ScreenGifElementViewModel card = await AddAsync<ScreenGifElementViewModel>(CanvasItemType.ScreenGif);
        _picker.Answer = new PixelLine(new(0, 0), new(1919, 1079));
        (Window window, _) = await SmallCard.ShowAsync(card);
        await Task.Delay(500);
        for (int round = 0; round < 2; round++)
        {
            Task recording = Task.CompletedTask;
            TimeSpan starting = await UiPause.LongestAsync(async () =>
            {
                recording = RunAsync(card.RecordCommand);
                await Eventually.TrueAsync(() => card.IsRecording);
                await Task.Delay(300);
            });
            TimeSpan during = await UiPause.LongestAsync(() => Task.Delay(1500));
            TimeSpan ending = await UiPause.LongestAsync(async () =>
            {
                card.StopCommand.Execute(null);
                await recording;
                await Task.Delay(800);
            });
            TimeSpan putting = await UiPause.LongestAsync(async () =>
            {
                await RunAsync(card.PutOnPadCommand);
                await Task.Delay(500);
            });
            output.WriteLine($"round {round + 1}: starting {starting.TotalMilliseconds:0} ms, recording {during.TotalMilliseconds:0} ms, ending and playing {ending.TotalMilliseconds:0} ms, putting on the pad {putting.TotalMilliseconds:0} ms");
            Assert.All(new[] { starting, during, ending, putting }, p => Assert.True(p < UiPause.Allowed, $"{p.TotalMilliseconds} ms"));
        }

        window.Close();
    });

    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public void Pictures(string theme) => HiddenDesktop.Run(async () =>
    {
        const string Filled = """{"width":640,"height":480}""";
        CanvasItem[] items = [.. new[] { ("Ruler", (string?)null), ("Button", Filled), ("مسطرة", Filled) }.Select(r => Item(CanvasItemType.Ruler, r.Item1, r.Item2, 240, 140))];
        CanvasItem[] gifs = [.. new[] { "Screen to GIF", "Screen to GIF", "تسجيل الشاشة" }.Select(t => Item(CanvasItemType.ScreenGif, t, null, 320, 220))];
        foreach (CanvasItem item in items.Concat(gifs))
        {
            await _h.Items.SaveAsync(item);
        }

        _h.Board.LoadSnapshot((await _h.Workspace.LoadBoardAsync(_pad.Id))!);
        T Card<T>(CanvasItem item) => (T)(object)_h.Board.Items.Single(i => i.Id == item.Id);
        await SmallCard.DrawAsync("ruler", theme, [.. items.Select(Card<CanvasItemViewModel>)]);

        _picker.Answer = new PixelLine(new(0, 0), new(1919, 1079));
        var arabic = Card<ScreenGifElementViewModel>(gifs[2]);
        Task first = RunAsync(arabic.RecordCommand);
        await Eventually.TrueAsync(() => _screen.Taken > 6);
        arabic.StopCommand.Execute(null);
        await first;
        var running = Card<ScreenGifElementViewModel>(gifs[1]);
        Task second = RunAsync(running.RecordCommand);
        await Eventually.TrueAsync(() => running.Time.StartsWith("0:01", StringComparison.Ordinal));

        // The animation starts only in a window.
        var row = new WrapPanel();
        foreach (CanvasItem item in gifs)
        {
            row.Children.Add(new Border { Child = ElementScreen.Host(new ElementChrome { DataContext = Card<CanvasItemViewModel>(item), Width = 320, Height = 220 }), Margin = new Thickness(14) });
        }

        ResourceDictionary resources = ElementScreen.LoadResources(theme);
        var stage = new Border { Child = row, Background = (System.Windows.Media.Brush)resources["CanvasBackgroundBrush"] };
        var window = new Window { Resources = resources, Content = stage, Width = 1080, Height = 300, Left = 10, Top = 10 };
        window.Show();
        await Task.Delay(400);
        await HiddenDesktop.SettleAsync();
        CardPictures.Save(stage, $"screen-gif-{theme}", 1.5);
        running.StopCommand.Execute(null);
        await second;
        window.Close();
        await HiddenDesktop.SettleAsync(); // the picture lets go of its file
        Assert.True(arabic.HasGif && running.HasGif);
    });

    private CanvasItem Item(CanvasItemType type, string title, string? text, double width, double height) =>
        CanvasItem.Create(_pad.Id, type, title, CanvasRect.Create(0, 0, width, height), StorageMode.Inline, _h.Clock.UtcNow, text ?? ElementRegistry.Default.Get(type).LoadCore(null)!.Save());

    private async Task<T> AddAsync<T>(CanvasItemType type)
        where T : CanvasItemViewModel
    {
        Size size = ElementRegistry.Default.Get(type).DefaultSize;
        CanvasItem item = Item(type, ElementRegistry.Default.Get(type).DisplayName, null, size.Width, size.Height);
        await _h.Items.SaveAsync(item);
        _h.Board.LoadSnapshot((await _h.Workspace.LoadBoardAsync(_pad.Id))!);
        return (T)_h.Board.Items.Single(i => i.Id == item.Id);
    }

    private static Task RunAsync(ICommand command) => ((AsyncRelayCommand)command).ExecuteAsync(null);
}
