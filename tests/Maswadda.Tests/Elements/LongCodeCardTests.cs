using System.Diagnostics;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Elements;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Tests.TestDoubles;
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.Elements;

/// <summary>A Code card with 1 MB of text: how long keys would wait for the UI thread.</summary>
public sealed class LongCodeCardTests(ITestOutputHelper output) : IAsyncLifetime
{
    /// <summary>Generous, for a busy computer: laid out as a whole, such a text took 20 seconds. On its own it is mostly below 100 ms.</summary>
    private const int LongestPause = 2_000;

    private PadWorkspaceHarness _h = null!;
    private Board _pad = null!;

    public async Task InitializeAsync()
    {
        _h = await PadWorkspaceHarness.CreateAsync();
        _pad = await _h.CreatePadAsync("Pad");
        await _h.Main.InitializeAsync();
        await _h.Main.ShowPadAsync(_pad.Id);
    }

    public async Task DisposeAsync() => await _h.DisposeAsync();

    [Theory]
    [InlineData("python")]
    [InlineData("csharp")]
    [InlineData("json")]
    [InlineData("markdown")]
    [InlineData("markdown", "- one of many\n")]
    [InlineData("markdown", "word ")]
    [InlineData("json", "{\"name\":\"Maswadda\",\"count\":1},")]
    public void AMegabyte(string language, string? piece = null) => HiddenDesktop.Run(async () =>
    {
        string text = piece is null ? Text(language) : string.Concat(Enumerable.Repeat(piece, 1_000_000 / piece.Length));
        ResourceDictionary resources = ElementScreen.LoadResources("Light");
        var window = new Window { Resources = resources, Width = 700, Height = 520, Left = 20, Top = 10 };
        window.Show();
        window.Activate();
        await HiddenDesktop.SettleAsync();

        CodeElementViewModel card = null!;
        await Measure("model", async () =>
        {
            CanvasItem item = CanvasItem.Create(_pad.Id, CanvasItemType.Code, "Card", CanvasRect.Create(0, 0, 420, 346), StorageMode.Inline, _h.Clock.UtcNow, textContent: text, codeLanguage: language);
            AutoCodeLanguage.Set(item, language, _h.Clock.UtcNow);
            await Task.Run(() => _h.Items.SaveAsync(item));
            _h.Board.ApplyChangeToView(CanvasChangeSet.Between("Add", [], [item], [], []));
            card = (CodeElementViewModel)_h.Board.Items.Single(i => i.Id == item.Id);
        });
        var chrome = new ElementChrome { DataContext = card };
        await Measure("open", async () =>
        {
            window.Content = ElementScreen.Host(chrome);
            await Task.Delay(1500);
        });
        await Measure("edit", async () =>
        {
            card.IsEditing = true;
            await Task.Delay(500);
        });
        await Measure("type", async () =>
        {
            await HiddenDesktop.TypeAsync(window, "ab");
            await card.LanguageSearch;
        });
        await Measure("type again", () => HiddenDesktop.TypeAsync(window, "c"));
        await Measure("the rest", async () =>
        {
            TextBox box = In<TextBox>(chrome).Single(b => b.AcceptsReturn);
            for (int i = 0; i < 1000 && box.Text.Length < card.TextContent!.Length; i++)
            {
                await Task.Delay(10);
            }

            await Task.Delay(500);
        });
        await Measure("type at the end", () => HiddenDesktop.TypeAsync(window, "d"));
        await Measure("save", card.CommitEditsAsync);
        await Measure("select", async () =>
        {
            _h.Board.SelectItem(card, additive: false);
            await Task.Delay(500);
        });
        await Measure("actions", () =>
        {
            _ = card.GetActions(_h.Board.CreateActionContext());
            return Task.CompletedTask;
        });
        await Measure("check", async () =>
        {
            if (card.CanCheckSyntax)
            {
                await ((AsyncRelayCommand)_h.Board.VerifyPrimaryCodeSyntaxCommand).ExecuteAsync(null);
            }

            await Task.Delay(1000);
        });
        await Measure("scroll", async () =>
        {
            foreach (ScrollViewer scroll in In<ScrollViewer>(chrome).Where(s => s.IsVisible && s.ScrollableHeight > 100))
            {
                for (int i = 0; i < 40; i++)
                {
                    scroll.ScrollToEnd();
                    await Task.Delay(20);
                }
            }
        });
        window.Close();
    });

    [Fact]
    public void WhatIsTypedWhileALongTextIsStillComing_IsKept_AndUndoTakesNoPieceAway() => HiddenDesktop.Run(async () =>
    {
        string text = Text("python");
        CanvasItem item = CanvasItem.Create(_pad.Id, CanvasItemType.Code, "Card", CanvasRect.Create(0, 0, 420, 346), StorageMode.Inline, _h.Clock.UtcNow, textContent: text, codeLanguage: "python");
        await _h.Items.SaveAsync(item);
        _h.Board.ApplyChangeToView(CanvasChangeSet.Between("Add", [], [item], [], []));
        var card = (CodeElementViewModel)_h.Board.Items.Single(i => i.Id == item.Id);
        var chrome = new ElementChrome { DataContext = card };
        var window = new Window { Resources = ElementScreen.LoadResources("Light"), Content = ElementScreen.Host(chrome), Width = 700, Height = 520, Left = 20, Top = 10 };
        window.Show();
        window.Activate();
        await Dispatcher.Yield(DispatcherPriority.Loaded);

        TextBox box = In<TextBox>(chrome).Single(b => b.AcceptsReturn);
        Assert.True(box.Text.Length < text.Length);
        Assert.Equal(text, card.TextContent);
        box.Select(4, 0);
        box.SelectedText = "typed_";
        string changed = text.Insert(4, "typed_");
        Assert.True(box.Text.Length < text.Length);
        Assert.Equal(changed, card.TextContent);
        await card.CommitEditsAsync();
        Assert.Equal(changed, (await _h.Items.GetByIdAsync(card.Id))!.TextContent);

        for (int i = 0; i < 1000 && box.Text.Length < changed.Length; i++)
        {
            await Task.Delay(10);
        }

        Assert.Equal(changed, box.Text);
        while (box.CanUndo)
        {
            box.Undo();
        }

        Assert.Equal(changed, card.TextContent);

        // The gutter follows the rows that show.
        TextBlock gutter = CodeGutter.GetGutter(box)!;
        string last = (changed.Count(c => c == '\n') + 1).ToString();
        for (int i = 0; i < 300 && !gutter.Text.EndsWith(last, StringComparison.Ordinal); i++)
        {
            box.ScrollToEnd(); // WPF goes on laying out behind the scenes
            await Task.Delay(10);
        }

        Assert.EndsWith(last, gutter.Text, StringComparison.Ordinal);
        Assert.True(gutter.Text.Length < 1000);

        // A text from elsewhere replaces it at once.
        card.TextContent = "x = 1";
        Assert.Equal("x = 1", box.Text);
        window.Close();
    });

    [Fact]
    public void TheNumbers_StayLevel_WithWrappedAndArabicLines_AndWhileScrolled() => HiddenDesktop.Run(async () =>
    {
        TextBlock gutter = new() { FontFamily = new FontFamily("Consolas"), FontSize = 13 };
        TextBox box = new() { AcceptsReturn = true, FontFamily = new FontFamily("Consolas"), FontSize = 13, TextWrapping = TextWrapping.Wrap, Width = 150, Height = 100, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden };
        CodeGutter.SetGutter(box, gutter);
        box.Text = "// مرحبا\nمرحبا\n" + string.Join(' ', Enumerable.Repeat("word", 8)) + "\n\nlast\n" + string.Join('\n', Enumerable.Range(6, 7));
        var window = new Window { Content = new StackPanel { Children = { gutter, box } }, Width = 300, Height = 400 };
        window.Show();
        await HiddenDesktop.SettleAsync();
        Assert.Equal([" 1", " 2", " 3", "  ", " 4"], gutter.Text.Split('\n').Take(5));

        box.ScrollToEnd();
        await HiddenDesktop.SettleAsync();
        Assert.EndsWith("\n11\n12", gutter.Text, StringComparison.Ordinal);
        window.Close();
    });

    /// <summary>The Reader of a Link card is a list of formatted texts: one that grew after it is there would make the list jump.</summary>
    [Fact]
    public void ThePartsOfTheReader_HaveTheirWholeHeightAtOnce() => HiddenDesktop.Run(async () =>
    {
        string code = "```\n" + string.Concat(Enumerable.Repeat("a line of code that is one part of the page\n", 400)) + "```";
        string text = string.Join("\n\n", Enumerable.Range(1, 60).Select(i => $"## Part {i}\n\n" + string.Concat(Enumerable.Repeat("Some **bold** words \U0001F600 and a [link](https://example.com). ", 12)) + (i == 8 ? "\n\n" + code : string.Empty)));
        IReadOnlyList<string> parts = ReaderParts.Of(text);
        Assert.Contains(parts, p => p.Length > 12_000);
        ResourceDictionary resources = ElementScreen.LoadResources("Light");
        var reader = new ContentPresenter
        {
            ContentTemplate = (DataTemplate)resources["LinkReaderTemplate"],
            Content = new { ReaderParts = parts, ReaderPicture = (Func<string, CancellationToken, Task<string?>>?)null, ReaderDirection = (FlowDirection?)FlowDirection.LeftToRight, IsSelected = false, EffectiveFontFamily = new FontFamily("Segoe UI"), BodyFontSize = 13d, IsReaderLoading = false, HasReaderHint = false }
        };
        var window = new Window { Resources = resources, Content = reader, Width = 420, Height = 400, Left = 20, Top = 10 };
        window.Show();
        await HiddenDesktop.SettleAsync();
        ScrollViewer scroll = In<ScrollViewer>(reader).First();
        var seen = new HashSet<string>();
        In<ReaderList>(reader).Single().RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, -120) { RoutedEvent = UIElement.PreviewMouseWheelEvent });
        await HiddenDesktop.SettleAsync();
        Assert.InRange(scroll.VerticalOffset, 1, 100); // a notch of the wheel moves some lines, not whole parts
        CardPictures.Save(reader, "reader-parts-Light");
        await Measure("reader", async () =>
        {
            do
            {
                scroll.ScrollToVerticalOffset(scroll.VerticalOffset + 300);
                window.UpdateLayout();
                Dictionary<MarkdownView, (string?, double)> first = In<MarkdownView>(reader).ToDictionary(v => v, v => (v.Markdown, v.ActualHeight));
                await HiddenDesktop.SettleAsync();
                await Task.Delay(5);
                foreach (MarkdownView view in In<MarkdownView>(reader).Where(v => first.TryGetValue(v, out (string? Text, double) was) && was.Text == v.Markdown))
                {
                    Assert.Equal(first[view].Item2, view.ActualHeight, 0.5);
                    seen.Add(view.Markdown!);
                }
            }
            while (scroll.VerticalOffset < scroll.ScrollableHeight - 1);
        });
        Assert.Equal(parts.Count, seen.Count);
        window.Close();
    });

    private async Task Measure(string what, Func<Task> work)
    {
        Dispatcher ui = Dispatcher.CurrentDispatcher;
        using var stop = new CancellationTokenSource();
        long longest = 0;
        Task watch = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                long asked = Stopwatch.GetTimestamp();
                await ui.InvokeAsync(() => { }, DispatcherPriority.Input);
                longest = Math.Max(longest, (long)Stopwatch.GetElapsedTime(asked).TotalMilliseconds);
                await Task.Delay(2);
            }
        });
        await work();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        await stop.CancelAsync();
        await watch;
        output.WriteLine($"{what}: {longest} ms");
        Assert.True(longest < LongestPause, $"{what}: the UI thread was busy for {longest} ms");
    }

    private static IEnumerable<T> In<T>(DependencyObject parent)
        where T : DependencyObject =>
        Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(parent)).Select(i => VisualTreeHelper.GetChild(parent, i)).SelectMany(c => c is T match ? In<T>(c).Prepend(match) : In<T>(c));

    private static string Text(string language)
    {
        string piece = language switch
        {
            "python" => "def add(a, b):\n    # one more\n    return a + b\n\n",
            "csharp" => "public sealed class A\n{\n    public int B { get; set; } = 1;\n}\n\n",
            "json" => "  { \"name\": \"Maswadda\", \"count\": 1 },\n",
            _ => "## Part\n\nSome **bold** text and a [link](https://example.com).\n\n- one\n- two\n\n| a | b |\n|---|---|\n| 1 | 2 |\n\n"
        };
        var text = new StringBuilder(language == "json" ? "[\n" : string.Empty);
        while (text.Length < 1_000_000)
        {
            text.Append(piece);
        }

        return language == "json" ? text.Append("  {}\n]").ToString() : text.ToString();
    }
}
