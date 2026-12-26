using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Maswadda.App.Elements;
using Maswadda.App.Variables;
using Maswadda.App.ViewModels;
using Maswadda.Application.ApiRequests;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Elements;
using Maswadda.Application.Variables;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Tests.Elements;
using Maswadda.Tests.Launcher;
using Maswadda.Tests.TestDoubles;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.Variables;

/// <summary>"{{" typed with real key messages into the real boxes of the cards, on a desktop that is never shown.</summary>
public sealed class VariableOfferTests(ITestOutputHelper output) : IAsyncLifetime
{
    private static readonly Lazy<bool> KeysAreRead = new(() =>
    {
        VariableOffer.Register(); // for all threads of the process, so only once
        return true;
    });

    private readonly string _folder = Directory.CreateTempSubdirectory("MaswaddaOffer_").FullName;
    private PadWorkspaceHarness _h = null!;
    private PadVariables _variables = null!;
    private Board _pad = null!;

    public async Task InitializeAsync()
    {
        _ = KeysAreRead.Value;
        _h = await PadWorkspaceHarness.CreateAsync(withAppServices: true);
        _variables = _h.Services.GetRequiredService<PadVariables>();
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
    /// Every text box of every card: opens at the second "{", follows each letter, closes at "}". A new box must offer the
    /// names or be added here with a reason.
    /// </summary>
    [Fact]
    public void EveryTextBoxOfEveryCard_OffersTheNamesWhileTyping_OrIsKnownNotTo()
    {
        string[] withoutNames =
        [
            // Looking for something in the card.
            "DataViewer: Filter data", "Database: Find a table", "Mail: Search in subject and sender", "Environment: Filter the output",
            // Compared or read exactly as written, so a name would never become its value.
            "TextDiff: Original label", "TextDiff: Original text", "TextDiff: Changed label", "TextDiff: Changed text", "DataViewer: Data source",
            // Numbers and colours.
            "Counter: Step", "Counter: Target", "Counter: Reset value", "DecisionMatrix: Maximum score", "DecisionMatrix: Criterion weight", "DecisionMatrix: Score",
            "Database: Most rows", "Database: Time limit in seconds", "ApiRequest: Time limit in seconds", "QrCode: Dark colour", "QrCode: Light colour", "ColorPalette: New colour",
            // Names of things, which decide how the value is kept or what it is for.
            "ApiRequest: Name", "ApiRequest: Header", "Environment: Name", "Environment: Variable name", "Code: Language (csharp, json, yaml, python, js, markdown, jinja…)",
            // The value of a secret must have nothing to do with variables; the chat is a conversation, not a text of the pad.
            "Secret: Label (e.g. Password, API key). The value itself is never shown here unless you reveal it.", "Chat: Message"
        ];
        Dictionary<string, bool> found = [];
        HiddenDesktop.Run(async () =>
        {
            await _variables.SaveAsync(new PadVariable { Name = "zulu" }, "1");
            await _variables.SaveAsync(new PadVariable { Name = "zebra" }, "2");
            ResourceDictionary resources = ElementScreen.LoadResources("Light");
            foreach (ElementDefinition definition in ElementRegistry.Default.All.Where(d => d.Type != CanvasItemType.Environment))
            {
                string? text = definition.Type == CanvasItemType.ApiRequest
                    ? new ApiRequestElementCore(new ApiRequestData { Address = "x", Query = [new ApiRow { Name = "q", Value = "1" }] }).Save()
                    : definition.Type == CanvasItemType.Link ? "" : null;
                using CanvasItemViewModel card = await ElementSamples.CreateAsync(definition, _folder, variables: _variables, text: text);
                await TypeInAll(card, resources, found);
            }

            await using EnvironmentTestKit kit = await EnvironmentTestKit.CreateAsync();
            await kit.Harness.Provider.GetRequiredService<PadVariables>().SaveAsync(new PadVariable { Name = "zulu" }, "1");
            await kit.Harness.Provider.GetRequiredService<PadVariables>().SaveAsync(new PadVariable { Name = "zebra" }, "2");
            await kit.Card.AddAsync([kit.AddFolder("Api")]);
            EnvironmentServiceRow row = kit.Card.Rows.Single();
            row.ToggleSetupCommand.Execute(null);
            row.MoreCommand.Execute(null);
            row.AddVariableCommand.Execute(null);
            await TypeInAll(kit.Card, resources, found);
        });

        foreach ((string box, bool offers) in found)
        {
            output.WriteLine($"{(offers ? "yes" : "no ")} {box}");
        }

        Assert.Equal(withoutNames.Order(), found.Where(b => !b.Value).Select(b => b.Key).Order());
    }

    [Fact]
    public void WithoutVariables_TheListSaysSo_AndEnterStillAddsALine() => HiddenDesktop.Run(async () =>
    {
        (Window window, TextBox box, CanvasItemViewModel card) = await Edit(CanvasItemType.Text);
        await HiddenDesktop.TypeAsync(window, "{");
        Assert.False(VariableOffer.IsOpen);
        await HiddenDesktop.TypeAsync(window, "{");
        VariableOfferList list = List();
        Assert.Equal(Visibility.Visible, NoneYet(list));
        Assert.Equal(["New variable…"], Texts(list));
        Assert.Null(list.Selected);

        await HiddenDesktop.TypeAsync(window, "ho");
        Assert.Equal(["New variable “ho”…"], Texts(list));
        await HiddenDesktop.PressAsync(window, Key.Enter);
        Assert.False(VariableOffer.IsOpen);
        Assert.Equal("{{ho" + Environment.NewLine, box.Text);
        Assert.Equal(box.Text, card.TextContent);
        window.Close();
    });

    [Fact]
    public void WithVariables_TheKeysChoose_TheValueIsBesideTheName_AndASecretIsMasked() => HiddenDesktop.Run(async () =>
    {
        await Add("host", "db.example");
        await Add("hostKey", "s3cret", secret: true, shared: true);
        (Window window, TextBox box, _) = await Edit(CanvasItemType.Text);
        await HiddenDesktop.TypeAsync(window, "at {{ho");
        VariableOfferList list = List();
        Assert.Equal(["host db.example This pad", "hostKey •••••••• Whole app", "New variable…"], Texts(list));
        Assert.Equal(Visibility.Collapsed, NoneYet(list));
        await HiddenDesktop.PressAsync(window, Key.Down);
        await HiddenDesktop.PressAsync(window, Key.Enter);
        Assert.Equal("at {{hostKey}}", box.Text);
        Assert.False(VariableOffer.IsOpen);

        await HiddenDesktop.TypeAsync(window, " {{h");
        await HiddenDesktop.PressAsync(window, Key.Tab);
        Assert.Equal("at {{hostKey}} {{host}}", box.Text);
        await HiddenDesktop.TypeAsync(window, " {{");
        await HiddenDesktop.PressAsync(window, Key.Escape);
        Assert.False(VariableOffer.IsOpen);
        Assert.True(box.IsKeyboardFocused);
        await HiddenDesktop.TypeAsync(window, "zz");
        Assert.Equal(["New variable “zz”…"], Texts(List()));

        // The mouse takes a row too, and the keyboard stays in the text.
        await HiddenDesktop.TypeAsync(window, "}} {{");
        FrameworkElement row = In<ListBoxItem>(List()).First();
        row.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = Mouse.PreviewMouseDownEvent });
        Assert.EndsWith(" {{host}}", box.Text, StringComparison.Ordinal);
        Assert.True(box.IsKeyboardFocused);
        window.Close();
    });

    /// <summary>Jinja, Vue and Angular write "{{" themselves: Enter and Tab stay the editor's until a name is chosen.</summary>
    [Fact]
    public void InCode_NothingIsChosenBeforeTheUserDoes() => HiddenDesktop.Run(async () =>
    {
        await Add("host", "db.example");
        (Window window, TextBox box, _) = await Edit(CanvasItemType.Code);
        await HiddenDesktop.TypeAsync(window, "{{");
        Assert.Null(List().Selected);
        await HiddenDesktop.PressAsync(window, Key.Enter);
        Assert.Equal("{{" + Environment.NewLine, box.Text);
        await HiddenDesktop.TypeAsync(window, "{{h");
        await HiddenDesktop.PressAsync(window, Key.Down);
        await HiddenDesktop.PressAsync(window, Key.Enter);
        Assert.EndsWith("{{host}}", box.Text, StringComparison.Ordinal);
        window.Close();
    });

    [Fact]
    public void Arabic_NamesAreFoundAndPut_InABoxFromRightToLeft() => HiddenDesktop.Run(async () =>
    {
        await Add("العميل", "شركة النور");
        (Window window, TextBox box, _) = await Edit(CanvasItemType.Text);
        box.FlowDirection = FlowDirection.RightToLeft;
        await HiddenDesktop.TypeAsync(window, "مرحبا {{الع");
        VariableOfferList list = List();
        Assert.Equal(FlowDirection.RightToLeft, list.FlowDirection);
        Assert.Equal(["العميل شركة النور This pad", "New variable…"], Texts(list));
        AssertBesideCaret(box, list);
        await HiddenDesktop.PressAsync(window, Key.Enter);
        Assert.Equal("مرحبا {{العميل}}", box.Text);
        window.Close();
    });

    /// <summary>The pad's zoom, and a window whose card is at the right and bottom edge of the screen.</summary>
    [Theory]
    [InlineData(0.4, false)]
    [InlineData(1, true)]
    [InlineData(2.5, false)]
    [InlineData(2.5, true)]
    public void TheList_IsSeenAtTheCaret_AtEveryZoom_AndAtTheEdge(double zoom, bool atEdge) => HiddenDesktop.Run(async () =>
    {
        await Add("host", "db.example");
        (Window window, TextBox box, _) = await Edit(CanvasItemType.Text);
        ((FrameworkElement)window.Content).RenderTransform = new ScaleTransform(zoom, zoom);
        double width = SystemParameters.PrimaryScreenWidth;
        double height = SystemParameters.PrimaryScreenHeight;
        if (atEdge)
        {
            // The caret ends 40 from the right and from the bottom.
            Point caret = window.PointFromScreen(box.PointToScreen(box.GetRectFromCharacterIndex(0).BottomRight));
            window.Left = width - caret.X - 40;
            window.Top = height - caret.Y - 40;
        }

        await HiddenDesktop.SettleAsync();
        await HiddenDesktop.TypeAsync(window, "{{");
        VariableOfferList list = List();
        Point start = list.PointToScreen(new Point(0, 0));
        Point end = list.PointToScreen(new Point(list.ActualWidth, list.ActualHeight));
        output.WriteLine($"list {start} to {end}, screen {width} x {height}");
        Matrix device = PresentationSource.FromVisual(window)!.CompositionTarget!.TransformToDevice;
        Assert.True(start.X >= -1 && start.Y >= -1 && end.X <= (width * device.M11) + 1 && end.Y <= (height * device.M22) + 1);
        Assert.True(list.ActualHeight > 40);
        if (!atEdge)
        {
            AssertBesideCaret(box, list);
        }

        window.Close();
    });

    /// <summary>Saving puts the name where it was typed; closing the window changes nothing.</summary>
    [Fact]
    public void ANewOne_IsMadeInTheVariablesWindow_AndTheTextGoesOn() => HiddenDesktop.Run(async () =>
    {
        (Window window, TextBox box, CanvasItemViewModel card) = await Edit(CanvasItemType.Text);
        VariablesViewModel? model = null;
        Window? editor = null;
        _h.Board.NewVariable = (value, name) =>
        {
            // The real window needs the running app's resources: here a plain one takes the keyboard for its view model.
            model = new VariablesViewModel(_variables, _h.Board, ex => throw ex);
            var input = new TextBox();
            editor = new Window { Owner = window, Content = input, Width = 200, Height = 100, ShowInTaskbar = false };
            VariablesViewModel mine = model;
            editor.Closed += (_, _) => mine.Dispose();
            Task<string?> made = model.NewFromSelectionAsync(value, name);
            editor.Show();
            input.Focus();
            return made;
        };

        await HiddenDesktop.TypeAsync(window, "a  b");
        box.CaretIndex = 2;
        await HiddenDesktop.TypeAsync(window, "{{port");
        await HiddenDesktop.PressAsync(window, Key.Down);
        await HiddenDesktop.PressAsync(window, Key.Enter);
        Assert.Equal("port", model!.Name);
        Assert.False(box.IsKeyboardFocused);
        editor!.Close();
        window.Activate();
        await HiddenDesktop.SettleAsync();
        Assert.Equal(("a {{port b", 8), (box.Text, box.CaretIndex));
        Assert.True(box.IsKeyboardFocused);

        await HiddenDesktop.TypeAsync(window, "s");
        await HiddenDesktop.PressAsync(window, Key.Down);
        await HiddenDesktop.PressAsync(window, Key.Tab);
        Assert.Equal("ports", model.Name);
        model.Value = "8080";
        await ((AsyncRelayCommand)model.SaveCommand).ExecuteAsync();
        await HiddenDesktop.SettleAsync();
        editor.Close();
        window.Activate();
        await HiddenDesktop.SettleAsync();
        Assert.Equal(("a {{ports}} b", 11), (box.Text, box.CaretIndex));
        Assert.Equal("a 8080 b", card.Filled(card.TextContent));
        Assert.True(box.IsKeyboardFocused);
        await HiddenDesktop.TypeAsync(window, "!");
        Assert.Equal("a {{ports}}! b", box.Text);
        window.Close();
    });

    [Fact]
    public void ATitle_StaysOpenForANewVariable_AndEscapeClosesOnlyTheList() => HiddenDesktop.Run(async () =>
    {
        var answer = new TaskCompletionSource<string?>();
        Window? other = null;
        CanvasItemViewModel card = await Card(CanvasItemType.Text, "Server", "x");
        (Window window, ElementChrome chrome) = await Show(card, ElementScreen.LoadResources("Light"));
        _h.Board.NewVariable = (_, _) =>
        {
            other = new Window { Owner = window, Content = new TextBox(), Width = 100, Height = 80 };
            other.Show();
            ((TextBox)other.Content).Focus();
            return answer.Task;
        };
        card.IsRenamingTitle = true;
        await HiddenDesktop.SettleAsync();
        var title = (TextBox)chrome.Template.FindName("PART_TitleEditor", chrome);
        Assert.True(title.IsKeyboardFocused);
        await HiddenDesktop.PressAsync(window, Key.End);
        await HiddenDesktop.TypeAsync(window, " {{env");
        await HiddenDesktop.PressAsync(window, Key.Escape);
        Assert.False(VariableOffer.IsOpen);
        Assert.True(card.IsRenamingTitle);

        await HiddenDesktop.TypeAsync(window, "x");
        await HiddenDesktop.PressAsync(window, Key.Down);
        await HiddenDesktop.PressAsync(window, Key.Enter);
        Assert.False(title.IsKeyboardFocused);
        Assert.True(card.IsRenamingTitle);
        answer.SetResult("envx");
        await HiddenDesktop.SettleAsync();
        other!.Close();
        window.Activate();
        await HiddenDesktop.SettleAsync();
        Assert.Equal("Server {{envx}}", title.Text);
        await HiddenDesktop.PressAsync(window, Key.Enter);
        Assert.False(card.IsRenamingTitle);
        Assert.Equal("Server {{envx}}", card.Title);
        window.Close();
    });

    /// <summary>With MASWADDA_VARIABLES_SHOTS set to a folder, the list is drawn there in each state.</summary>
    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    [InlineData("Dracula")]
    public void TheList_WearsTheTheme(string theme) => HiddenDesktop.Run(async () =>
    {
        ResourceDictionary resources = ElementScreen.LoadResources(theme);
        await Draw("none", hasNone: true, string.Empty);
        await Add("api_host", "https://staging.example.com/a/long/address/that/does/not/fit/here");
        await Add("العميل", "شركة النور");
        await Add("token", "s3cret", secret: true, shared: true);
        await Draw("matches", hasNone: false, string.Empty);
        await Draw("nomatch", hasNone: false, "port");
        await Draw("rtl", hasNone: false, string.Empty, FlowDirection.RightToLeft);

        async Task Draw(string state, bool hasNone, string typed, FlowDirection direction = FlowDirection.LeftToRight)
        {
            var list = new VariableOfferList { Resources = resources, FlowDirection = direction, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
            list.Show(VariableOffer.RowsFor(_variables, _pad.Id, typed, canMake: true), hasNone);
            var stage = new Border { Child = list, Padding = new Thickness(12), Background = (Brush)resources["WindowBackgroundBrush"] };
            await ElementScreen.ShowAsync(stage, new Size(390, 180));
            Assert.InRange(list.ActualWidth, 180, 362);
            Assert.Equal(((SolidColorBrush)resources["TextPrimaryBrush"]).Color, ((SolidColorBrush)list.Foreground).Color);
            if (Environment.GetEnvironmentVariable("MASWADDA_VARIABLES_SHOTS") is { Length: > 0 } folder)
            {
                var picture = new RenderTargetBitmap(780, 360, 192, 192, PixelFormats.Pbgra32);
                picture.Render(stage);
                var png = new PngBitmapEncoder { Frames = { BitmapFrame.Create(picture) } };
                await using FileStream file = File.Create(Path.Combine(folder, $"list-{state}-{theme}.png"));
                png.Save(file);
            }
        }
    });

    private async Task TypeInAll(CanvasItemViewModel card, ResourceDictionary resources, Dictionary<string, bool> found)
    {
        (Window window, ElementChrome chrome) = await Show(card, resources);
        for (int pass = 0; pass < 4; pass++)
        {
            ShowEverything(chrome);
            await HiddenDesktop.SettleAsync();
        }

        foreach (TextBox box in In<TextBox>(chrome).Where(b => !b.IsReadOnly && b.TemplatedParent is not ComboBox && b is not DatePickerTextBox).ToList())
        {
            string name = $"{card.ItemType}: {NameOf(box)}";
            if (!box.Focus() || !box.IsKeyboardFocused)
            {
                Assert.Fail($"{name} was not reached.");
            }

            // The box that was left is saved, and some cards then read their boxes again.
            await Task.Delay(60);
            Assert.Same(card, ElementChrome.GetOwner(box));
            box.SelectAll();
            var seen = new List<int>(); // the names in the list after each letter
            foreach (char c in "{{zu}}")
            {
                await HiddenDesktop.TypeAsync(window, c.ToString());
                seen.Add(VariableOffer.IsOpen ? RowsOf(List()).OfType<VariableRow>().Count() : 0);
            }

            if (seen.Any(n => n > 0))
            {
                Assert.True(seen.SequenceEqual([0, 2, 2, 1, 0, 0]), $"{name}: {string.Join(' ', seen)}, text {box.Text}");
            }

            found[name] = seen[1] > 0;
        }

        window.Close();
    }

    private static string NameOf(TextBox box)
    {
        string name = AutomationProperties.GetName(box) is { Length: > 0 } given ? given : box.ToolTip as string ?? box.Name;
        return name.Length > 0 ? name : "body";
    }

    /// <summary>Opens every part that a card hides. Browsers and players stay as they are.</summary>
    private static void ShowEverything(DependencyObject parent)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            if (VisualTreeHelper.GetChild(parent, i) is not UIElement child || child is CardWebView or MediaElement or Image)
            {
                continue;
            }

            if (child.Visibility != Visibility.Visible && child is Panel or Decorator or TextBox or ContentPresenter or ItemsControl or ContentControl)
            {
                child.Visibility = Visibility.Visible;
            }

            ShowEverything(child);
        }
    }

    private static void AssertBesideCaret(TextBox box, VariableOfferList list)
    {
        Point caret = box.PointToScreen(box.GetRectFromCharacterIndex(box.CaretIndex).BottomLeft);
        double[] sides = [list.PointToScreen(new Point(0, 0)).X, list.PointToScreen(new Point(list.ActualWidth, 0)).X];
        Assert.InRange(caret.X, sides.Min() - 6, sides.Max() + 6);
        Assert.InRange(list.PointToScreen(new Point(0, 0)).Y, caret.Y - 3, caret.Y + 12);
    }

    private async Task<(Window, TextBox, CanvasItemViewModel)> Edit(CanvasItemType type)
    {
        CanvasItemViewModel card = await Card(type, "Note", string.Empty);
        _h.Board.NewVariable ??= (_, _) => Task.FromResult<string?>(null);
        (Window window, ElementChrome chrome) = await Show(card, ElementScreen.LoadResources("Light"));
        card.IsEditing = true;
        await HiddenDesktop.SettleAsync();
        TextBox box = In<TextBox>(chrome).Single(b => b.IsVisible && b.AcceptsReturn);
        box.Focus();
        Assert.True(box.IsKeyboardFocused);
        return (window, box, card);
    }

    private static async Task<(Window, ElementChrome)> Show(CanvasItemViewModel card, ResourceDictionary resources)
    {
        var chrome = new ElementChrome { DataContext = card };
        var window = new Window { Resources = resources, Content = ElementScreen.Host(chrome), Width = 900, Height = 700, Left = 20, Top = 10 };
        window.Show();
        window.Activate();
        await HiddenDesktop.SettleAsync();
        return (window, chrome);
    }

    private static VariableOfferList List()
    {
        Assert.True(VariableOffer.IsOpen);
        return PresentationSource.CurrentSources.OfType<PresentationSource>().Where(s => s.Dispatcher.CheckAccess() && s.RootVisual is not null)
            .SelectMany(s => In<VariableOfferList>(s.RootVisual)).Single(l => l.IsVisible);
    }

    private static ItemCollection RowsOf(VariableOfferList list) => ((ListBox)list.FindName("Rows")).Items;

    private static Visibility NoneYet(VariableOfferList list) => ((TextBlock)list.FindName("NoneYet")).Visibility;

    private static IEnumerable<string> Texts(VariableOfferList list) =>
        RowsOf(list).Cast<object>().Select(r => r is VariableRow v ? $"{v.Name} {v.Value} {v.Scope}" : ((NewVariableRow)r).Text);

    private static IEnumerable<T> In<T>(DependencyObject parent)
        where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, i);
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

    private Task<PadVariable> Add(string name, string value, bool shared = false, bool secret = false) =>
        _variables.SaveAsync(new PadVariable { Name = name, BoardId = shared ? null : _pad.Id, IsSecret = secret }, value);

    private async Task<CanvasItemViewModel> Card(CanvasItemType type, string title, string text)
    {
        CanvasItem item = CanvasItem.Create(_pad.Id, type, title, CanvasRect.Create(0, 0, 400, 300), StorageMode.Inline, _h.Clock.UtcNow, textContent: text);
        await _h.Items.SaveAsync(item);
        _h.Board.ApplyChangeToView(CanvasChangeSet.Between("Add", [], [item], [], []));
        return _h.Board.Items.Single(i => i.Id == item.Id);
    }
}
