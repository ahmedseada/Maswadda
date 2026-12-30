using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Tests.TestDoubles;
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.Elements;

/// <summary>A new card of any type has nothing of ours in it, says what to type, and takes the first words at once.</summary>
public sealed class NewCardTests(ITestOutputHelper output) : IAsyncLifetime
{
    private readonly string _folder = Directory.CreateTempSubdirectory("MaswaddaNew_").FullName;
    private PadWorkspaceHarness _h = null!;
    private Board _pad = null!;

    public async Task InitializeAsync()
    {
        _h = await PadWorkspaceHarness.CreateAsync(
            appServices: h => new DictionaryServiceProvider(h.Services).Add<IDateTimeProvider>(h.Clock));
        _h.Clock.UtcNow = DateTimeOffset.UtcNow; // a new reminder is due an hour from the real time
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
    public async Task EveryType_StartsEmpty_AndIsTheSameAfterAReload()
    {
        List<CanvasItemType> made = [];
        foreach (ElementDefinition definition in ElementRegistry.Default.All)
        {
            if (await NewAsync(definition.Type) is not { } card)
            {
                continue; // needs a file, a pad or an address, and the user gave none
            }

            made.Add(definition.Type);
            await card.CommitEditsAsync();
            string plain = card.ToPlainText().Trim();
            output.WriteLine($"{definition.Type}: \"{plain.ReplaceLineEndings(" | ")}\"  {card.Model.TextContent}");
            Assert.False(card.HasContent, $"{definition.Type}: {plain}");
            _h.Board.LoadSnapshot((await _h.Workspace.LoadBoardAsync(_pad.Id))!);
            CanvasItemViewModel again = _h.Board.Items.Single(i => i.Id == card.Id);
            Assert.Equal(plain, again.ToPlainText().Trim());
            Assert.False(again.HasContent);
        }

        CanvasItemType[] asksFirst =
        [
            CanvasItemType.Link
        ];
        Assert.Equal(
            ElementRegistry.Default.All.Select(d => d.Type).Except(asksFirst).Order(),
            made.Order());
    }

    [Theory]
    [InlineData(CanvasItemType.Latex, LatexElementCore.DefaultSource)]
    [InlineData(CanvasItemType.Mermaid, "flowchart TD")]
    [InlineData(CanvasItemType.Table, "Column 1")]
    public async Task ACardOfBefore_WithoutAStoredText_KeepsWhatItShowed(CanvasItemType type, string shown)
    {
        using CanvasItemViewModel card = await ElementSamples.CreateAsync(ElementRegistry.Default.Get(type), _folder);
        card.Model.UpdateText(null, DateTimeOffset.UnixEpoch);
        card.RefreshFromModel();
        Assert.Contains(shown, card.ToPlainText());
    }

    [Fact]
    public async Task ACardMadeWithoutAText_IsEmptyToo_AndAGivenTextStays()
    {
        CanvasItemViewModel formula = (await _h.Board.CreateElementAtAsync(CanvasItemType.Latex, 0, 0, enterEditMode: false))!;
        Assert.Equal(string.Empty, formula.ToPlainText());
        CanvasItemViewModel given = (await _h.Board.CreateElementAtAsync(CanvasItemType.Latex, 0, 0, textContent: "x^2"))!;
        Assert.Equal("x^2", given.ToPlainText());
    }

    /// <summary>Real keys on a desktop that is never shown: the cursor is in the card, Enter goes on, and an empty row is not kept.</summary>
    [Theory]
    [InlineData(CanvasItemType.TaskList, "[ ] one\n[ ] two")]
    [InlineData(CanvasItemType.BulletList, "one\ntwo")]
    [InlineData(CanvasItemType.TreeView, "one\ntwo")]
    public void AList_IsTypedStraightAway(CanvasItemType type, string stored) => HiddenDesktop.Run(async () =>
    {
        var list = (StructuredListElementViewModel)(await NewAsync(type))!;
        Assert.True(Assert.Single(list.Rows).IsBlank);
        (Window window, ElementChrome chrome) = await ShowAsync(list, "Light");
        await HiddenDesktop.TypeAsync(window, "one");
        await HiddenDesktop.PressAsync(window, Key.Enter);
        await HiddenDesktop.TypeAsync(window, "two");
        await HiddenDesktop.PressAsync(window, Key.Enter);
        Assert.Equal(3, list.Rows.Count);
        Assert.Single(Hints(chrome));
        await list.CommitEditsAsync();
        Assert.Equal(stored, (await _h.Items.GetByIdAsync(list.Id))!.TextContent);
        Assert.Equal(2, list.ToPlainText().Split('\n').Length);
        if (list is TaskListElementViewModel tasks)
        {
            Assert.Equal("0/2 done", tasks.TaskListSummary);
        }

        // "+ Add" on a list that ends with an empty row gives that row the cursor.
        await ((AsyncRelayCommand)list.AddRowCommand).ExecuteAsync(null);
        Assert.Equal(3, list.Rows.Count);
        await HiddenDesktop.SettleAsync();
        await HiddenDesktop.TypeAsync(window, "three");
        Assert.Equal("three", list.Rows[^1].Text);
        window.Close();
    });

    [Fact]
    public void EveryOtherCard_TakesTheFirstWords_AndShowsNoMistake() => HiddenDesktop.Run(async () =>
    {
        // These have nothing to type, or ask for something first.
        CanvasItemType[] without =
        [
            CanvasItemType.ClipboardShelf, CanvasItemType.Counter, CanvasItemType.Timer, CanvasItemType.Ink, CanvasItemType.Calendar, CanvasItemType.Agenda,
            CanvasItemType.Mail, CanvasItemType.Database, CanvasItemType.Environment, CanvasItemType.Event, CanvasItemType.Hook, CanvasItemType.McpTool, CanvasItemType.FolderShortcut, CanvasItemType.AppShortcut, CanvasItemType.BoardPortal, CanvasItemType.Chat, CanvasItemType.TeamsChat, CanvasItemType.RequestChain, CanvasItemType.Secret, CanvasItemType.Account, CanvasItemType.Terminal, CanvasItemType.TestServer, CanvasItemType.Deploy, CanvasItemType.Ruler, CanvasItemType.ScreenGif, CanvasItemType.Panel,
            CanvasItemType.Image, CanvasItemType.Audio, CanvasItemType.Video, CanvasItemType.Pdf, CanvasItemType.File, CanvasItemType.Gif, CanvasItemType.Sticker, CanvasItemType.VideoSticker
        ];
        List<CanvasItemType> bad = [];
        foreach (ElementDefinition definition in ElementRegistry.Default.All)
        {
            if (await NewAsync(definition.Type) is not { } card)
            {
                continue;
            }

            (Window window, ElementChrome chrome) = await ShowAsync(card, "Light");
            Color wrong = ((SolidColorBrush)window.FindResource("DangerBrush")).Color;
            Assert.DoesNotContain(In<TextBlock>(chrome).Where(t => t.IsVisible && t.Text.Length > 0), t => (t.Foreground as SolidColorBrush)?.Color == wrong && Mouse.DirectlyOver is null && !IsInButton(t));
            bool typed = Keyboard.FocusedElement is TextBox;
            output.WriteLine($"{definition.Type}: {(Keyboard.FocusedElement as TextBox)?.Name}, hints: {string.Join(" / ", Hints(chrome))}");
            if (without.Contains(definition.Type) == typed) { bad.Add(definition.Type); }
            if (typed)
            {
                await HiddenDesktop.TypeAsync(window, "7");
                Assert.Equal("7", ((TextBox)Keyboard.FocusedElement).Text);
            }

            window.Close();
        }

        Assert.True(bad.Count == 0, string.Join(", ", bad));
    });

    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public void EveryNewCard_IsDrawn(string theme) => HiddenDesktop.Run(async () =>
    {
        ResourceDictionary resources = ElementScreen.LoadResources(theme);
        var cards = new WrapPanel { Width = 1500 };
        foreach (ElementDefinition definition in ElementRegistry.Default.All)
        {
            if (await NewAsync(definition.Type) is { } card)
            {
                ((ITypingStart)card).TakeTypingStart();
                cards.Children.Add(new Border { Child = ElementScreen.Host(new ElementChrome { DataContext = card }), Margin = new Thickness(12) });
            }
        }

        var stage = new Border { Child = cards, Resources = resources, Background = (Brush)resources["WindowBackgroundBrush"] };
        stage.Measure(new Size(1500, double.PositiveInfinity));
        await ElementScreen.ShowAsync(stage, new Size(1500, stage.DesiredSize.Height));
        CardPictures.Save(stage, $"new-cards-{theme}");
        Assert.True(stage.ActualHeight > 1000);
    });

    private async Task<CanvasItemViewModel?> NewAsync(CanvasItemType type) =>
        await _h.Board.CreateRegisteredElementAsync(type, new Point(400, 300), new NoAnswers());

    private static async Task<(Window, ElementChrome)> ShowAsync(CanvasItemViewModel card, string theme)
    {
        var chrome = new ElementChrome { DataContext = card };
        var window = new Window { Resources = ElementScreen.LoadResources(theme), Content = ElementScreen.Host(chrome), Width = 700, Height = 600 };
        window.Show();
        window.Activate();
        await HiddenDesktop.SettleAsync();
        return (window, chrome);
    }

    private static List<string> Hints(DependencyObject root) =>
        [.. In<TextBlock>(root).Where(t => t.Tag is TextBox && t.IsVisible).Select(t => t.Text)];

    private static bool IsInButton(DependencyObject d)
    {
        for (DependencyObject? p = d; p is not null; p = VisualTreeHelper.GetParent(p))
        {
            if (p is Button)
            {
                return true;
            }
        }

        return false;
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

    internal sealed class NoAnswers : IElementCreationServices
    {
        public Task<string?> PromptAsync(string title, string message, string initialValue = "", string? placeholder = null, string confirmLabel = "Add") => Task.FromResult<string?>(null);

        public Task<ElementBoardChoice?> PickBoardAsync(string title) => Task.FromResult<ElementBoardChoice?>(null);

        public string? PickFolder(string title) => null;

        public string? PickFile(string title, string filter) => null;
    }
}
