using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Maswadda.App.Actions;
using Maswadda.App.Behaviors;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Tests.Elements;
using Maswadda.Tests.TestDoubles;
using Maswadda.Tests.WritingHelp;
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.TextRows;

/// <summary>The Assumptions and Steps cards on a pad: real keys on a desktop that is never shown, undo, menus, speed and pictures.</summary>
[Collection(PauseTests.Name)]
public sealed class TextRowsCardTests(ITestOutputHelper output) : IAsyncLifetime
{
    private readonly ScriptedDialogs _dialogs = new(accept: true);
    private PadWorkspaceHarness _h = null!;
    private Board _pad = null!;

    public async Task InitializeAsync()
    {
        _h = await PadWorkspaceHarness.CreateAsync(dialogs: _dialogs, appServices: h => new DictionaryServiceProvider(h.Services).Add<IDateTimeProvider>(h.Clock));
        _pad = await _h.CreatePadAsync("Pad");
        await _h.Main.InitializeAsync();
        await _h.Main.ShowPadAsync(_pad.Id);
    }

    public async Task DisposeAsync() => await _h.DisposeAsync();

    [Fact]
    public void Assumptions_AreTyped_SplitAndRemoved_WithTheKeyboard() => HiddenDesktop.Run(async () =>
    {
        var card = (AssumptionsElementViewModel)(await NewAsync(CanvasItemType.Assumptions))!;
        (Window window, ElementChrome chrome) = await ShowAsync(card, "Light");
        await HiddenDesktop.TypeAsync(window, "one");
        await HiddenDesktop.PressAsync(window, Key.Enter);
        await HiddenDesktop.TypeAsync(window, "two");
        Assert.Equal("2 open", card.Summary);
        await HiddenDesktop.PressAsync(window, Key.Enter);
        Assert.Equal(3, card.Rows.Count);
        await HiddenDesktop.PressAsync(window, Key.Back); // the empty row goes, the cursor is behind "two"
        await HiddenDesktop.TypeAsync(window, "!");
        await HiddenDesktop.PressAsync(window, Key.Up);
        await HiddenDesktop.TypeAsync(window, "?");
        Assert.Equal(["one?", "two!"], card.Rows.Select(r => r.Text));

        // A click on the sign: open, true, wrong.
        Button sign = In<Button>(chrome).First(b => Equals(b.Content, "?"));
        sign.Command.Execute(sign.CommandParameter);
        sign.Command.Execute(sign.CommandParameter);
        await HiddenDesktop.SettleAsync();
        Assert.Equal(("✕", "1 open · 1 wrong"), (sign.Content, card.Summary));
        Assert.Equal(TextDecorations.Strikethrough, In<TextBox>(chrome).First(b => b.Text == "one?").TextDecorations);

        // The second line is there when it is asked for, has the cursor, and goes again when it says nothing.
        card.AddNoteCommand.Execute(card.Rows[0]);
        await HiddenDesktop.SettleAsync();
        await HiddenDesktop.TypeAsync(window, "ask");
        await HiddenDesktop.PressAsync(window, Key.Enter);
        await HiddenDesktop.TypeAsync(window, "three");
        card.AddNoteCommand.Execute(card.Rows[1]);
        await HiddenDesktop.SettleAsync();
        await HiddenDesktop.PressAsync(window, Key.Back);
        Assert.Empty(card.Rows[1].Notes);
        await card.CommitEditsAsync();
        Assert.Equal("[wrong] one?\n   if wrong: ask\n[open] three\n[open] two!", AssumptionsElementCore.Load(await StoredAsync(card)).ToPlainText());
        window.Close();
    });

    [Theory]
    [InlineData(CanvasItemType.Assumptions)]
    [InlineData(CanvasItemType.Steps)]
    public void ManyPastedLines_AreRows_AndOneUndoStep(CanvasItemType type) => HiddenDesktop.Run(async () =>
    {
        CanvasItemViewModel card = await AddAsync(type, type == CanvasItemType.Steps ? """{"steps":[{"text":"first"}]}""" : """{"items":[{"text":"first"}]}""");
        (Window window, ElementChrome chrome) = await ShowAsync(card, "Light");
        TextBox box = In<TextBox>(chrome).First(b => b.Text == "first");
        box.Focus();
        box.CaretIndex = 5;
        Paste(box, " single");
        await HiddenDesktop.SettleAsync();
        Assert.DoesNotContain("\n", card.ToPlainText(), StringComparison.Ordinal);
        Paste(box, "\r\n- أول\r\n- ثان\r\nlast");
        await HiddenDesktop.SettleAsync();
        await HiddenDesktop.TypeAsync(window, "!");
        Assert.Equal(3, card.ToPlainText().Split('\n').Length); // the first line went into the text at the caret
        Assert.EndsWith("last!", card.ToPlainText(), StringComparison.Ordinal);
        window.Close();
        await _h.Board.CommitAllEditsAsync();
        while (card.ToPlainText().Contains('\n') && await _h.Board.UndoAsync())
        {
            card = _h.Board.Items.Single(i => i.Id == card.Id);
        }

        Assert.DoesNotContain("last", card.ToPlainText(), StringComparison.Ordinal);
        Assert.True(await _h.Board.RedoAsync());
        Assert.Contains("ثان", _h.Board.Items.Single(i => i.Id == card.Id).ToPlainText(), StringComparison.Ordinal);
    });

    [Fact]
    public async Task ASwitchOfTheMode_IsOneUndoStep_AndClearKeepsTheMode()
    {
        var card = (StepsElementViewModel)await AddAsync(CanvasItemType.Steps, """{"steps":[{"text":"a","note":"n"},{"text":"b"}],"mode":"Process","current":1}""");
        ActionDescriptor stepper = card.ModeActions[1];
        Assert.Equal(("Process", "Stepper", true, false), (card.ModeActions[0].Label, stepper.Label, card.ModeActions[0].IsChecked!.Value, stepper.IsChecked!.Value));
        await ((AsyncRelayCommand)stepper.Command!).ExecuteAsync(stepper.CommandParameter);
        Assert.Equal((StepsMode.Stepper, "b", "Finish"), (card.Mode, card.Shown[0].Text, card.NextLabel));
        Assert.Contains("\"note\":\"n\"", await StoredAsync(card), StringComparison.Ordinal);
        Assert.Contains(card.GetActions(((IElementHost)_h.Board).CreateActionContext(), ActionPlacement.ContextMenu), a => a.Id == "card.mode");
        Assert.True(await _h.Board.UndoAsync());
        Assert.Equal(StepsMode.Process, card.Mode);
        await ((AsyncRelayCommand)stepper.Command!).ExecuteAsync(stepper.CommandParameter);
        await ((AsyncRelayCommand)card.ClearContentCommand).ExecuteAsync(null);
        Assert.Contains("Its 2 steps will be removed", Assert.Single(_dialogs.Asked).ToString(), StringComparison.Ordinal);
        Assert.Equal("""{"steps":[],"mode":"Stepper","current":0}""", await StoredAsync(card));
        Assert.False(card.HasContent);
    }

    [Fact]
    public void TheStepper_IsWalked_WrittenAndStartedAgain() => HiddenDesktop.Run(async () =>
    {
        var card = (StepsElementViewModel)(await StepsElementDefinition.Stepper.CreateNewAsync(new ElementCreationContext(_h.Board, new Point(400, 300), new NewCardTests.NoAnswers())))!;
        Assert.Equal((StepsMode.Stepper, "Stepper"), (card.Mode, card.Title));
        (Window window, ElementChrome chrome) = await ShowAsync(card, "Light");
        foreach (string step in new[] { "one", "two", "three" })
        {
            await HiddenDesktop.TypeAsync(window, step);
            if (step != "three")
            {
                await HiddenDesktop.PressAsync(window, Key.Enter);
            }
        }

        Assert.Equal(["one", "two", "three"], card.Rows.Select(r => r.Text));
        var rows = card.Rows.Cast<StepRowViewModel>().ToList();
        Assert.True(rows[0].IsCurrent); // writing the steps down does not move the place
        Assert.Same(rows[2], Assert.Single(card.Shown));

        await RunAsync(card.NextCommand);
        Assert.Equal((true, true, "2"), (rows[0].IsDone, rows[1].IsCurrent, rows[1].Mark));
        Assert.Same(rows[1], Assert.Single(card.Shown));
        Button circle = In<Button>(chrome).First(b => b.DataContext == rows[2] && b.Command == card.GoToCommand);
        circle.Command.Execute(circle.CommandParameter);
        await HiddenDesktop.SettleAsync();
        Assert.Equal("Finish", card.NextLabel);
        await RunAsync(card.NextCommand);
        await HiddenDesktop.SettleAsync();
        Assert.True(card.IsFinished);
        Assert.Empty(card.Shown);
        Assert.Contains(In<TextBlock>(chrome), t => t.IsVisible && t.Text == "✓ All steps are done");
        Assert.Equal("✓✓✓", string.Concat(rows.Select(r => r.Mark)));
        await RunAsync(card.RestartCommand);
        Assert.Equal((false, true), (card.IsFinished, rows[0].IsCurrent));
        Assert.Contains("\"current\":0", await StoredAsync(card), StringComparison.Ordinal);
        window.Close();
    });

    [Fact]
    public async Task ARowIsDragged_AndTheMenuNamesWhatItDoes()
    {
        var card = (AssumptionsElementViewModel)await AddAsync(CanvasItemType.Assumptions, """{"items":[{"text":"a"},{"text":"b"},{"text":"c"}]}""");
        List<TextRowViewModel> rows = [.. card.Rows];
        await ((AsyncRelayCommand)card.MoveRowCommand).ExecuteAsync(new DropRequest(rows[0], rows[2], DropPlacement.After));
        Assert.Equal([rows[1], rows[2], rows[0]], card.Rows); // the same rows, so a cursor stays where it is
        await ((AsyncRelayCommand)card.MoveRowCommand).ExecuteAsync(new DropRequest(rows[0], rows[2], DropPlacement.Before));
        Assert.Equal("bac", string.Concat(card.Rows.Select(r => r.Text)));
        Assert.False(card.MoveRowCommand.CanExecute(new DropRequest(rows[0], rows[0], DropPlacement.After)));

        IReadOnlyList<ActionDescriptor> menu = ListRowActions.For(card, rows[0]);
        Assert.Equal(["Open", "True", "Wrong", "Make a task", "If wrong…", "Remove this assumption"], menu.Select(a => a.Label));
        await RunAsync(menu[2].Command!, menu[2].CommandParameter);
        Assert.Equal("2 open · 1 wrong", card.Summary);
    }

    [Fact]
    public async Task ATask_GoesToTheLinkedList_AndOneUndoTakesItBack()
    {
        var card = (AssumptionsElementViewModel)await AddAsync(CanvasItemType.Assumptions, """{"items":[{"text":"The API stays"},{"text":"One server is enough"}]}""");
        await RunAsync(card.MakeTaskCommand, card.Rows[0]);
        CanvasItemViewModel list = Assert.Single(_h.Board.Items, i => i.ItemType == CanvasItemType.TaskList);
        Assert.Equal("[ ] The API stays", list.TextContent);
        await RunAsync(card.MakeTaskCommand, card.Rows[1]);
        list = Assert.Single(_h.Board.Items, i => i.ItemType == CanvasItemType.TaskList);
        Assert.Equal("[ ] The API stays\n[ ] One server is enough", list.TextContent);
        Assert.True(await _h.Board.UndoAsync());
        Assert.Equal("[ ] The API stays", _h.Board.Items.Single(i => i.Id == list.Id).TextContent);
        Assert.True(await _h.Board.UndoAsync());
        Assert.DoesNotContain(_h.Board.Items, i => i.ItemType == CanvasItemType.TaskList);
    }

    [Fact]
    public async Task ArabicWords_TurnTheCard_AndAChoiceStays()
    {
        CanvasItemViewModel read = await AddAsync(CanvasItemType.Steps, """{"steps":[{"text":"اجمع الطلبات"},{"text":"أرسل الطرد"}]}""");
        Assert.Equal(FlowDirection.RightToLeft, read.Direction);
        Assert.Equal(FlowDirection.LeftToRight, (await AddAsync(CanvasItemType.Steps, """{"steps":[{"text":"Collect"}]}""")).Direction);

        var typed = (AssumptionsElementViewModel)(await NewAsync(CanvasItemType.Assumptions))!;
        typed.Rows[0].Text = "السوق ثابت هذا العام";
        await typed.CommitEditsAsync();
        Assert.Equal(FlowDirection.RightToLeft, typed.Direction);
        typed.Direction = FlowDirection.LeftToRight;
        typed.Rows[0].Text += " كله";
        await typed.CommitEditsAsync();
        Assert.Equal(FlowDirection.LeftToRight, typed.Direction);
    }

    /// <summary>200 rows: opening, switching, typing, a new row and undo. Run alone for the numbers.</summary>
    [Theory]
    [InlineData(CanvasItemType.Assumptions, StepsMode.Process, 420, 300)]
    [InlineData(CanvasItemType.Steps, StepsMode.Process, 420, 300)]
    [InlineData(CanvasItemType.Steps, StepsMode.Process, 1100, 700)]
    [InlineData(CanvasItemType.Steps, StepsMode.Stepper, 420, 300)]
    public void ACardOf200Rows_NeverHoldsTheWindow(CanvasItemType type, StepsMode mode, double width, double height) => HiddenDesktop.Run(async () =>
    {
        // The first card of the test process loads code and fonts that the app has loaded long before.
        CanvasItemViewModel warm = await AddAsync(type, Many(type, mode, 3));
        (Window window, _) = await ShowAsync(warm, "Light");
        var first = Stopwatch.StartNew();
        CanvasItemViewModel empty = (await NewAsync(type))!;
        var chrome = new ElementChrome { DataContext = empty };
        TimeSpan opening = await UiPause.LongestAsync(async () =>
        {
            window.Content = ElementScreen.Host(chrome);
            await HiddenDesktop.SettleAsync();
        });
        output.WriteLine($"{type} {mode}, empty: {opening.TotalMilliseconds:0} ms");

        CanvasItemViewModel card = await AddAsync(type, Many(type, mode, 200), width: width, height: height);
        chrome = new ElementChrome { DataContext = card };
        TimeSpan open = await UiPause.LongestAsync(async () =>
        {
            window.Content = ElementScreen.Host(chrome);
            await HiddenDesktop.SettleAsync();
        });
        output.WriteLine($"{width} x {height}, 200, open: {open.TotalMilliseconds:0} ms");

        TextBox box = In<TextBox>(chrome).First(b => ElementBehaviors.GetRowEditing(b) && b.DataContext is TextRowViewModel);
        box.Focus();
        TimeSpan typing = await UiPause.LongestAsync(async () => await HiddenDesktop.TypeAsync(window, "typed words"));
        output.WriteLine($"200, typing: {typing.TotalMilliseconds:0} ms");
        TimeSpan enter = await UiPause.LongestAsync(async () =>
        {
            await HiddenDesktop.PressAsync(window, Key.Enter);
            await HiddenDesktop.TypeAsync(window, "x");
        });
        output.WriteLine($"200, a new row: {enter.TotalMilliseconds:0} ms");
        dynamic rows = card;
        Assert.Equal(201, (int)rows.Rows.Count);
        TimeSpan add = await UiPause.LongestAsync(async () =>
        {
            ((ICommand)rows.AddRowCommand).Execute(null);
            await HiddenDesktop.SettleAsync();
            await HiddenDesktop.TypeAsync(window, "end");
        });
        output.WriteLine($"200, add at the end: {add.TotalMilliseconds:0} ms");
        Assert.Contains("end", card.ToPlainText().Split('\n')[^1], StringComparison.Ordinal);
        TimeSpan change = TimeSpan.Zero;
        if (card is StepsElementViewModel steps)
        {
            change = await UiPause.LongestAsync(async () =>
            {
                steps.SetModeCommand.Execute(mode == StepsMode.Process ? StepsMode.Stepper : StepsMode.Process);
                await HiddenDesktop.SettleAsync();
                output.WriteLine("  (there)");
                steps.SetModeCommand.Execute(mode);
                await HiddenDesktop.SettleAsync();
            });
            output.WriteLine($"200, switch there and back: {change.TotalMilliseconds:0} ms");
        }

        await card.CommitEditsAsync();
        TimeSpan undo = await UiPause.LongestAsync(async () =>
        {
            await _h.Board.UndoAsync();
            await HiddenDesktop.SettleAsync();
        });
        output.WriteLine($"200, undo: {undo.TotalMilliseconds:0} ms");
        window.Close();
        Assert.All(new[] { opening, open, typing, enter, add, change, undo }, t => Assert.True(t < UiPause.Allowed, $"{t.TotalMilliseconds:0} ms"));
    });

    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public void Pictures(string theme) => ElementScreen.OnUi(async () =>
    {
        ResourceDictionary resources = ElementScreen.LoadResources(theme);
        const string English = """[{"text":"Collect the orders of the day"},{"text":"Check the stock","note":"Ask the shop when something is low, before noon"},{"text":"Pack"},{"text":"Print the label"},{"text":"Send the parcel","note":"The courier comes at four"}]""";
        const string Arabic = """[{"text":"اجمع طلبات اليوم"},{"text":"راجع المخزون","note":"اسأل المتجر إذا نقص شيء"},{"text":"جهز الطرد"},{"text":"أرسل الطرد"}]""";
        const string Believed = """{"items":[{"text":"Users have a mail address","state":"True"},{"text":"The old API stays until May","note":"We move the import first","state":"Open"},{"text":"One server is enough for the first year, also on the busiest day","state":"Wrong","note":"We rent a second one"},{"text":"The price is fine","state":"Open"}]}""";
        const string BelievedArabic = """{"items":[{"text":"لدى كل مستخدم بريد إلكتروني","state":"True"},{"text":"السوق ثابت هذا العام","state":"Wrong","note":"نغير الخطة"},{"text":"الخادم الواحد يكفي","state":"Open"}]}""";
        (string Name, CanvasItemType Type, string? Text, double Width, double Height)[] cards =
        [
            ("assumptions-empty", CanvasItemType.Assumptions, null, 320, 150),
            ("assumptions-wide", CanvasItemType.Assumptions, Believed, 460, 270),
            ("assumptions-narrow", CanvasItemType.Assumptions, Believed, 210, 330),
            ("assumptions-arabic", CanvasItemType.Assumptions, BelievedArabic, 320, 230),
            ("process-empty", CanvasItemType.Steps, Steps("[]", "Process", 0), 420, 190),
            ("process-wide", CanvasItemType.Steps, Steps(English, "Process", 0), 620, 340),
            ("process-narrow", CanvasItemType.Steps, Steps(English, "Process", 0), 220, 520),
            ("process-arabic", CanvasItemType.Steps, Steps(Arabic, "Process", 0), 420, 330),
            ("stepper-empty", CanvasItemType.Steps, Steps("[]", "Stepper", 0), 420, 200),
            ("stepper-wide", CanvasItemType.Steps, Steps(English, "Stepper", 1), 560, 230),
            ("stepper-narrow", CanvasItemType.Steps, Steps(English, "Stepper", 1), 220, 270),
            ("stepper-arabic", CanvasItemType.Steps, Steps(Arabic, "Stepper", 1), 420, 230),
            ("stepper-done", CanvasItemType.Steps, Steps(English, "Stepper", 5), 420, 200),
        ];
        var stage = new WrapPanel { Width = 1320 };
        foreach ((string name, CanvasItemType type, string? text, double width, double height) in cards)
        {
            CanvasItemViewModel card = await AddAsync(type, text ?? new AssumptionsElementCore().Save(), name, width, height);
            stage.Children.Add(new Border { Margin = new Thickness(10), Child = ElementScreen.Host(new ElementChrome { DataContext = card }) });
        }

        var all = new Border { Child = stage, Resources = resources, Background = (Brush)resources["WindowBackgroundBrush"] };
        all.Measure(new Size(1320, double.PositiveInfinity));
        await ElementScreen.ShowAsync(all, new Size(1320, all.DesiredSize.Height));
        CardPictures.Save(all, $"cards-{theme}", 1.5);
        Assert.Equal(cards.Length, In<ElementChrome>(all).Count());
    });

    private static string Steps(string steps, string mode, int current) => $$"""{"steps":{{steps}},"mode":"{{mode}}","current":{{current}}}""";

    private static string Many(CanvasItemType type, StepsMode mode, int count)
    {
        string rows = JsonSerializer.Serialize(Enumerable.Range(1, count).Select(i => new { text = $"Something to do or to believe, number {i}", note = i % 3 == 0 ? "with a second line" : null }));
        return type == CanvasItemType.Assumptions ? $$"""{"items":{{rows}}}""" : Steps(rows, mode.ToString(), count / 2);
    }

    private static Task RunAsync(ICommand command, object? parameter = null) => ((AsyncRelayCommand)command).ExecuteAsync(parameter);

    private static void Paste(TextBox box, string text)
    {
        var args = new DataObjectPastingEventArgs(new DataObject(DataFormats.UnicodeText, text), isDragDrop: false, DataFormats.UnicodeText);
        box.RaiseEvent(args);
        if (!args.CommandCancelled)
        {
            box.SelectedText = text;
        }
    }

    private async Task<CanvasItemViewModel?> NewAsync(CanvasItemType type) =>
        await _h.Board.CreateRegisteredElementAsync(type, new Point(400, 300), new NewCardTests.NoAnswers());

    private async Task<CanvasItemViewModel> AddAsync(CanvasItemType type, string text, string title = "Card", double width = 420, double height = 300) =>
        (await _h.Board.CreateElementAtAsync(type, 0, 0, title: title, textContent: text, size: new Size(width, height), enterEditMode: false))!;

    private async Task<string?> StoredAsync(CanvasItemViewModel card) => (await _h.Items.GetByIdAsync(card.Id))!.TextContent;

    private static async Task<(Window, ElementChrome)> ShowAsync(CanvasItemViewModel card, string theme)
    {
        var chrome = new ElementChrome { DataContext = card };
        var window = new Window { Resources = ElementScreen.LoadResources(theme), Content = ElementScreen.Host(chrome), Width = 700, Height = 600 };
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
