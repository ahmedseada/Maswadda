using System.Diagnostics;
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
using Maswadda.Application.Ports;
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
            "DataViewer: Filter data", "Database: Find a table", "Mail: Search in subject and sender", "Deploy: Search", "Environment: Filter the output", "FolderShortcut: Find by name", "TeamsChat: Search your chats", "TodoFinder: Folder", "TodoFinder: Filter",
            // Compared or read exactly as written, so a name would never become its value.
            "TextDiff: Original label", "TextDiff: Original text", "TextDiff: Changed label", "TextDiff: Changed text", "DataViewer: Data source",
            // Numbers and colours.
            "Counter: Step", "Counter: Target", "Counter: Reset value",
            "Database: Most rows", "Database: Time limit in seconds", "ApiRequest: Time limit in seconds", "Project: Search the titles", "QrCode: Dark colour", "QrCode: Light colour", "ColorPalette: New colour",
            // Names of things, which decide how the value is kept or what it is for.
            "ApiRequest: Name", "ApiRequest: Header", "Environment: Name", "Environment: Variable name", "Deploy: Name",
            // The value of a secret must have nothing to do with variables; the chat is a conversation, not a text of the pad.
            "Secret: Label (e.g. Password, API key). The value itself is never shown here unless you reveal it.", "Chat: Message", "TeamsChat: Message", "Database: Ask the database", "ExplainError: Error",
            // Sent to GitHub exactly as written: the value of a variable, which may be a secret, must not go there.
            "Repository: TitleBox", "Repository: BranchBox", "Repository: TargetBox", "Repository: WordsBox",
            "Project: TitleBox", "Project: BranchBox", "Project: TargetBox", "Project: WordsBox"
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

    [Fact]
    public void AQuickWord_IsOfferedFromItsSecondLetter_AndTabPutsTheText_AsOneUndoStep() => HiddenDesktop.Run(async () =>
    {
        await AddQuick("greet", "hello from me\nand welcome");
        await Add("green", "not a quick word");
        (Window window, TextBox box, CanvasItemViewModel card) = await Edit(CanvasItemType.Text);
        await HiddenDesktop.TypeAsync(window, "Hi, G");
        Assert.False(VariableOffer.IsOpen);
        await HiddenDesktop.TypeAsync(window, "r");
        Assert.Equal(["greet hello from me and welcome [Tab]"], Texts(List()));
        Assert.Null(List().Selected);
        AssertBesideCaret(box, List());
        await HiddenDesktop.PressAsync(window, Key.Tab);
        string text = "Hi, hello from me" + Environment.NewLine + "and welcome";
        Assert.Equal((text, text.Length), (box.Text, box.CaretIndex));
        Assert.Equal(text, card.TextContent);
        Assert.False(VariableOffer.IsOpen);
        Assert.True(box.IsKeyboardFocused);

        box.Undo();
        await HiddenDesktop.SettleAsync();
        Assert.Equal("Hi, Gr", box.Text);
        Assert.False(VariableOffer.IsOpen);
        window.Close();
    });

    [Fact]
    public void AQuickWord_LeavesEnterSpaceAndPunctuationToTheText_AndEscapeLastsForTheWord() => HiddenDesktop.Run(async () =>
    {
        await AddQuick("greet", "hello");
        await AddQuick("greeting", "good morning");
        (Window window, TextBox box, _) = await Edit(CanvasItemType.Text);
        await HiddenDesktop.TypeAsync(window, "greet");
        Assert.Equal(["greet hello [Tab]", "greeting good morning"], Texts(List()));
        await HiddenDesktop.PressAsync(window, Key.Enter);
        Assert.Equal("greet" + Environment.NewLine, box.Text);
        Assert.False(VariableOffer.IsOpen);

        foreach (string next in new[] { " ", ",", ")" })
        {
            await HiddenDesktop.TypeAsync(window, " greet");
            Assert.True(VariableOffer.IsOpen);
            await HiddenDesktop.TypeAsync(window, next);
            Assert.False(VariableOffer.IsOpen);
            Assert.EndsWith(" greet" + next, box.Text, StringComparison.Ordinal);
        }

        await HiddenDesktop.TypeAsync(window, " gr");
        await HiddenDesktop.PressAsync(window, Key.Escape);
        Assert.True(box.IsKeyboardFocused);
        await HiddenDesktop.TypeAsync(window, "eet");
        Assert.False(VariableOffer.IsOpen);
        await HiddenDesktop.TypeAsync(window, " gr");
        Assert.True(VariableOffer.IsOpen);

        // The list is for the word at the caret only.
        box.CaretIndex = 1;
        string before = box.Text;
        await HiddenDesktop.PressAsync(window, Key.Tab);
        Assert.Equal(before, box.Text);
        Assert.False(VariableOffer.IsOpen);
        window.Close();
    });

    [Fact]
    public void DownGoesToTheQuickWords_OnlyWhereTheTextDoesNotNeedIt() => HiddenDesktop.Run(async () =>
    {
        await AddQuick("greet", "hello");
        await AddQuick("greeting", "good morning");
        (Window window, TextBox box, _) = await Edit(CanvasItemType.Text);

        // Half a word above another line: Down is the caret's.
        box.Text = Environment.NewLine + "below";
        await HiddenDesktop.TypeAsync(window, "gr");
        Assert.True(VariableOffer.IsOpen);
        await HiddenDesktop.PressAsync(window, Key.Down);
        Assert.False(VariableOffer.IsOpen);
        Assert.Equal(1, box.GetLineIndexFromCharacterIndex(box.CaretIndex));

        // The whole word: Down chooses, Up from the first line gives the keys back, Enter takes what was chosen.
        box.CaretIndex = 2;
        await HiddenDesktop.TypeAsync(window, "eet");
        await HiddenDesktop.PressAsync(window, Key.Down);
        Assert.Equal("greet", ((QuickWordRow)List().Selected!).Name);
        await HiddenDesktop.PressAsync(window, Key.Up);
        Assert.Null(List().Selected);
        await HiddenDesktop.PressAsync(window, Key.Down);
        await HiddenDesktop.PressAsync(window, Key.Down);
        await HiddenDesktop.PressAsync(window, Key.Enter);
        Assert.Equal("good morning" + Environment.NewLine + "below", box.Text);

        // On the last line Down would do nothing, so half a word is enough. Up is never taken first.
        box.CaretIndex = box.Text.Length;
        await HiddenDesktop.TypeAsync(window, " gr");
        await HiddenDesktop.PressAsync(window, Key.Down);
        await HiddenDesktop.PressAsync(window, Key.Tab);
        Assert.EndsWith("below hello", box.Text, StringComparison.Ordinal);
        await HiddenDesktop.TypeAsync(window, " greet");
        await HiddenDesktop.PressAsync(window, Key.Up);
        Assert.False(VariableOffer.IsOpen);
        Assert.Equal(0, box.GetLineIndexFromCharacterIndex(box.CaretIndex));
        window.Close();
    });

    [Theory]
    [InlineData(CanvasItemType.Code)]
    [InlineData(CanvasItemType.Latex)]
    [InlineData(CanvasItemType.Mermaid)]
    public void InCode_AQuickWordIsOfferedOnlyWhenComplete_AndTabIsNotTaken(CanvasItemType type) => HiddenDesktop.Run(async () =>
    {
        await AddQuick("greet", "hello");
        (Window window, TextBox box) = await New(type);
        await HiddenDesktop.TypeAsync(window, "gree");
        Assert.False(VariableOffer.IsOpen);
        await HiddenDesktop.TypeAsync(window, "t");
        Assert.Equal(["greet hello"], Texts(List()));
        await HiddenDesktop.PressAsync(window, Key.Tab);
        Assert.False(VariableOffer.IsOpen);
        Assert.StartsWith("greet", box.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("hello", box.Text, StringComparison.Ordinal);

        box.Focus();
        box.Clear();
        await HiddenDesktop.TypeAsync(window, "greet");
        await HiddenDesktop.PressAsync(window, Key.Down);
        await HiddenDesktop.PressAsync(window, Key.Tab);
        Assert.Equal("hello", box.Text);
        window.Close();
    });

    /// <summary>A new card has the cursor in its first box: a quick word can be the first thing typed.</summary>
    [Theory]
    [InlineData(CanvasItemType.Text)]
    [InlineData(CanvasItemType.TaskList)]
    [InlineData(CanvasItemType.BulletList)]
    [InlineData(CanvasItemType.TreeView)]
    [InlineData(CanvasItemType.Assumptions)]
    [InlineData(CanvasItemType.Steps)]
    [InlineData(CanvasItemType.Phases)]
    [InlineData(CanvasItemType.Table)]
    [InlineData(CanvasItemType.Contact)]
    [InlineData(CanvasItemType.Reminder)]
    [InlineData(CanvasItemType.QrCode)]
    public void InTheFirstBoxOfANewCard_AQuickWordIsOffered(CanvasItemType type) => HiddenDesktop.Run(async () =>
    {
        await AddQuick("greet", "hello");
        await AddQuick("greeting", "good morning");
        (Window window, TextBox box) = await New(type);
        await HiddenDesktop.TypeAsync(window, "gr");
        Assert.Equal(["greet hello [Tab]", "greeting good morning"], Texts(List()));
        double two = List().ActualHeight;
        await HiddenDesktop.TypeAsync(window, "eeti");
        Assert.Equal(["greeting good morning [Tab]"], Texts(List()));
        Assert.True(List().ActualHeight < two - 10);
        await HiddenDesktop.PressAsync(window, Key.Tab);
        Assert.Equal("good morning", box.Text);
        Assert.True(box.IsKeyboardFocused);
        window.Close();
    });

    [Fact]
    public void ArabicQuickWords_AndTheMouse_AndATitleOnOneLine() => HiddenDesktop.Run(async () =>
    {
        await AddQuick("ترحيب", "أهلا وسهلا\nمن فريقنا");
        CanvasItemViewModel card = await Card(CanvasItemType.Text, "A", "x");
        (Window window, ElementChrome chrome) = await Show(card, ElementScreen.LoadResources("Light"));
        card.IsRenamingTitle = true;
        await HiddenDesktop.SettleAsync();
        var title = (TextBox)chrome.Template.FindName("PART_TitleEditor", chrome);
        await HiddenDesktop.PressAsync(window, Key.End);
        await HiddenDesktop.TypeAsync(window, " تر");
        Assert.Equal(["ترحيب أهلا وسهلا من فريقنا [Tab]"], Texts(List()));
        In<ListBoxItem>(List()).First().RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = Mouse.PreviewMouseDownEvent });
        Assert.Equal("A أهلا وسهلا من فريقنا", title.Text);
        Assert.True(title.IsKeyboardFocused);
        window.Close();
    });

    /// <summary>The list is kept between uses: one line after two long ones must not leave their room empty.</summary>
    [Fact]
    public void TheList_FitsItsLines_WhenItOpensAgain() => HiddenDesktop.Run(async () =>
    {
        await AddQuick("greet", new string('x', 300));
        await AddQuick("greeting", "good morning");
        await AddQuick("bye", "see you");
        (Window window, TextBox box, _) = await Edit(CanvasItemType.Text);
        await HiddenDesktop.TypeAsync(window, "by");
        (double width, double height) = (List().ActualWidth, List().ActualHeight);
        await HiddenDesktop.TypeAsync(window, " gr");
        Assert.True(List().ActualWidth > width + 50 && List().ActualHeight > height + 10);
        await HiddenDesktop.TypeAsync(window, " by");
        Assert.Equal((width, height), (List().ActualWidth, List().ActualHeight));

        await HiddenDesktop.TypeAsync(window, " gr");
        await HiddenDesktop.PressAsync(window, Key.Escape);
        box.FlowDirection = FlowDirection.RightToLeft;
        await HiddenDesktop.TypeAsync(window, " by");
        Assert.Equal((width, height), (List().ActualWidth, List().ActualHeight));

        // The card goes while the list is open, and another one comes.
        await HiddenDesktop.TypeAsync(window, " gr");
        window.Close();
        (Window next, _) = await New(CanvasItemType.Text);
        await HiddenDesktop.TypeAsync(next, "by");
        Assert.Equal((width, height), (List().ActualWidth, List().ActualHeight));
        next.Close();
    });

    /// <summary>What a key costs in a note of 100 KB with 500 quick words, and that the database is never used on the UI thread.</summary>
    [Fact]
    public void ALongNote_AndManyVariables_DoNotHoldUpTheKeys() => HiddenDesktop.Run(async () =>
    {
        (Window window, TextBox box, _) = await Edit(CanvasItemType.Text);
        string line = string.Join(' ', Enumerable.Repeat("words of a long note", 5)) + Environment.NewLine;
        box.Text = string.Concat(Enumerable.Repeat(line, 100 * 1024 / line.Length));
        await HiddenDesktop.SettleAsync();
        double[] without = await Keys();

        int ui = Environment.CurrentManagedThreadId;
        var store = new PadVariables(new ThreadNoting(), _h.Services.GetRequiredService<ISecretProtector>(), _h.Clock);
        await store.LoadAsync();
        PadVariable one = await store.SaveAsync(new PadVariable { Name = "one" }, "1");
        await store.DeleteAsync(one.Id);
        Assert.Equal(3, ThreadNoting.Used.Count);
        Assert.DoesNotContain(ui, ThreadNoting.Used);

        for (int i = 0; i < 500; i++)
        {
            await AddQuick($"greet{i}", new string('x', 2_000), shared: i % 2 == 0);
        }

        double[] with = await Keys();
        output.WriteLine($"{box.Text.Length:N0} characters, ms per key (median / worst): no variables {without[0]:F2} / {without[1]:F2}, 500 quick words {with[0]:F2} / {with[1]:F2}");
        await HiddenDesktop.TypeAsync(window, " gr");
        Assert.True(VariableOffer.IsOpen);
        VariableOfferList list = List();
        double same = Offer();
        List<double> changed = [];
        foreach (char c in "eet123")
        {
            // The caret stays before the letter at first, which closes the list: opening it again is in the time.
            box.SelectedText = c.ToString();
            box.Select(box.CaretIndex + box.SelectionLength, 0);
            changed.Add(Offer());
            await HiddenDesktop.SettleAsync();
        }

        double offer = changed.Max();
        await HiddenDesktop.TypeAsync(window, " {{g");
        List<double> names = [];
        foreach (char c in "reet12")
        {
            box.SelectedText = c.ToString();
            box.Select(box.CaretIndex + box.SelectionLength, 0);
            names.Add(Offer());
            await HiddenDesktop.SettleAsync();
        }

        output.WriteLine($"a key after {{{{: {string.Join(" / ", names.Select(n => n.ToString("F2")))} ms");
        var other = Stopwatch.StartNew();
        for (int i = 0; i < 1_000; i++)
        {
            _ = _variables.QuickWords("words", _pad.Id);
        }

        output.WriteLine($"a key with the list open: {same:F2} ms for the same lines, others {string.Join(" / ", changed.Select(c => c.ToString("F2")))} ms; looking up a word without a match {other.Elapsed.TotalMicroseconds / 1_000:F1} us");
        using (var vm = new VariablesViewModel(_variables, _h.Board, ex => throw ex))
        {
            var watch = Stopwatch.StartNew();
            vm.Refresh();
            output.WriteLine($"the Variables window reads its list in {watch.Elapsed.TotalMilliseconds:F1} ms");
        }

        Assert.True(offer < 500, $"{offer} ms"); // very wide: only a real mistake fails it
        window.Close();

        double Offer()
        {
            var watch = Stopwatch.StartNew();
            VariableOffer.OnTextChanged(box, UndoAction.Merge);
            list.UpdateLayout();
            return watch.Elapsed.TotalMilliseconds;
        }

        async Task<double[]> Keys()
        {
            box.CaretIndex = box.Text.Length;
            List<double> times = [];
            foreach (char c in "some words typed at the end of it")
            {
                var key = Stopwatch.StartNew();
                box.SelectedText = c.ToString();
                box.Select(box.CaretIndex + box.SelectionLength, 0);
                times.Add(key.Elapsed.TotalMilliseconds);
                await HiddenDesktop.SettleAsync();
            }

            times.Sort();
            return [times[times.Count / 2], times[^1]];
        }
    });

    private sealed class ThreadNoting : IVariableRepository
    {
        public static readonly List<int> Used = [];

        public Task<IReadOnlyList<PadVariable>> LoadAllAsync(CancellationToken ct = default)
        {
            Used.Add(Environment.CurrentManagedThreadId);
            return Task.FromResult<IReadOnlyList<PadVariable>>([]);
        }

        public Task SaveAsync(PadVariable variable, Guid? replacedId, DateTimeOffset now, CancellationToken ct = default)
        {
            Used.Add(Environment.CurrentManagedThreadId);
            return Task.CompletedTask;
        }

        public Task DeleteAsync(Guid id, CancellationToken ct = default)
        {
            Used.Add(Environment.CurrentManagedThreadId);
            return Task.CompletedTask;
        }
    }

    [Theory]
    [InlineData("greet", 5, "greet")]
    [InlineData("(greet)", 6, "greet")]
    [InlineData("- greet", 7, "greet")]
    [InlineData("a-greet", 7, "a-greet")]
    [InlineData("regreet", 7, "regreet")]
    [InlineData("greet", 3, null)] // the caret is in the word
    [InlineData("greet ", 6, null)]
    [InlineData("{{ greet", 8, null)] // a name of a variable
    [InlineData("قل تَرح", 7, "تَرح")]
    public void AWord_StartsAtItsBoundary_AndEndsAtTheCaret(string text, int caret, string? word) => Assert.Equal(word, VariableOffer.Word(text, caret));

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
            // The caret ends 40 from the right and from the bottom. The zoom moves it only with the next layout.
            window.UpdateLayout();
            Point caret = window.PointFromScreen(box.PointToScreen(box.GetRectFromCharacterIndex(0).BottomRight));
            Point corner = window.PointFromScreen(new Point(0, 0)); // the window's frame is not in what PointFromScreen gives
            window.Left += width - 40 - (caret.X - corner.X);
            window.Top += height - 40 - (caret.Y - corner.Y);
        }

        await HiddenDesktop.SettleAsync();
        await HiddenDesktop.TypeAsync(window, "{{");
        VariableOfferList list = List();
        Point start = list.PointToScreen(new Point(0, 0));
        Point end = list.PointToScreen(new Point(list.ActualWidth, list.ActualHeight));
        output.WriteLine($"list {start} to {end}, screen {width} x {height}");
        Matrix device = PresentationSource.FromVisual(window)!.CompositionTarget!.TransformToDevice;
        Point typed = box.PointToScreen(box.GetRectFromCharacterIndex(0).BottomRight);
        if (atEdge)
        {
            // With the caret off this screen, the list would rightly be on another one, if the computer has one.
            Assert.InRange(typed.X, ((width - 40) * device.M11) - 3, ((width - 40) * device.M11) + 3);
            Assert.InRange(typed.Y, ((height - 40) * device.M22) - 3, ((height - 40) * device.M22) + 3);
        }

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

        // The header's buttons have their template only on a card in use. Made visible without it, their place would show the
        // whole body a second time, with boxes that go away at the first focus and that no user ever sees.
        card.IsSelected = true;
        for (int pass = 0; pass < 4; pass++)
        {
            ShowEverything(chrome);
            await HiddenDesktop.SettleAsync();
        }

        foreach (TextBox listed in Boxes())
        {
            TextBox box = listed;
            string name = $"{card.ItemType}: {NameOf(box)}";
            await HiddenDesktop.SettleAsync();
            if (!box.IsLoaded)
            {
                // An earlier box showed other rows, as the name of a phase shows its tasks. The same kind of box there is typed in once.
                if (found.ContainsKey(name))
                {
                    continue;
                }

                box = Boxes().Find(b => $"{card.ItemType}: {NameOf(b)}" == name) ?? box;
            }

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

        List<TextBox> Boxes() => [.. In<TextBox>(chrome).Where(b => !b.IsReadOnly && b.TemplatedParent is not ComboBox && b is not DatePickerTextBox)];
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

    private async Task<(Window, TextBox)> New(CanvasItemType type)
    {
        CanvasItemViewModel card = (await _h.Board.CreateElementAtAsync(type, 0, 0))!;
        (Window window, _) = await Show(card, ElementScreen.LoadResources("Light"));
        TextBox box = Assert.IsAssignableFrom<TextBox>(Keyboard.FocusedElement);
        Assert.Equal(string.Empty, box.Text);
        return (window, box);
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
        RowsOf(list).Cast<object>().Select(r => r switch
        {
            VariableRow v => $"{v.Name} {v.Value} {v.Scope}",
            QuickWordRow q => $"{q.Name} {q.Value}{(q.TakesTab ? " [Tab]" : string.Empty)}",
            _ => ((NewVariableRow)r).Text
        });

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

    private Task<PadVariable> AddQuick(string name, string value, bool shared = false) =>
        _variables.SaveAsync(new PadVariable { Name = name, BoardId = shared ? null : _pad.Id, IsQuickWord = true }, value);

    private async Task<CanvasItemViewModel> Card(CanvasItemType type, string title, string text)
    {
        CanvasItem item = CanvasItem.Create(_pad.Id, type, title, CanvasRect.Create(0, 0, 400, 300), StorageMode.Inline, _h.Clock.UtcNow, textContent: text);
        await _h.Items.SaveAsync(item);
        _h.Board.ApplyChangeToView(CanvasChangeSet.Between("Add", [], [item], [], []));
        return _h.Board.Items.Single(i => i.Id == item.Id);
    }
}
