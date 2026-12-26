using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Maswadda.App.Controls;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.McpCards;
using Maswadda.Tests.Elements;
using Maswadda.Tests.TestDoubles;
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.McpCards;

/// <summary>The MCP Tool card as it is drawn, with keys, and with much to show.</summary>
[Collection(PauseTests.Name)]
public sealed class McpToolCardScreenTests(ITestOutputHelper output) : IAsyncLifetime
{
    private const string Report = "# Weekly report\n\nThe build is **green** again.\n\n- 12 issues closed\n- 3 still open\n\n| Team | Open |\n|---|---|\n| Desktop | 2 |\n| Server | 1 |\n\nMore in the [notes](https://example.com/notes).";

    private McpCardKit _kit = null!;

    public async Task InitializeAsync() => _kit = await McpCardKit.CreateAsync();

    public async Task DisposeAsync() => await _kit.DisposeAsync();

    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public void TheCard_IsDrawnInEveryState(string theme) => HiddenDesktop.Run(async () =>
    {
        _kit.Server1.Tools.Add(("report", "Makes the weekly report of a project", """
            {"type":"object","required":["project","days"],"properties":{"project":{"type":"string","description":"Name of the project"},"days":{"type":"integer","default":7},
            "format":{"enum":["short","full"]},"private":{"type":"boolean","description":"With private issues"},"filter":{"type":"object"}}}
            """, false));
        McpToolElementViewModel empty = await _kit.NewCardAsync();
        McpToolElementViewModel picking = await _kit.CardAsync("echo");
        await McpCardKit.Run(picking.ChooseCommand);
        McpToolElementViewModel asking = await _kit.CardAsync("report", ("project", "Maswadda"), ("days", "7"));
        await McpCardKit.Run(asking.RunCommand);
        McpToolElementViewModel destructive = await _kit.CardAsync("delete", ("path", "C:\\temp\\old.txt"));
        await McpCardKit.Run(destructive.RunCommand);
        McpToolElementViewModel markdown = await Ran("echo", ("text", Report));
        McpToolElementViewModel json = await Ran("big");
        McpToolElementViewModel arabic = await Ran("echo", ("text", "تم حفظ التقرير في مجلد المشروع.\nعدد الملفات: ثلاثة."));
        arabic.ToggleDirectionCommand.Execute(null);
        McpToolElementViewModel failed = await _kit.CardAsync("echo");
        await McpCardKit.Run(failed.RunCommand);

        McpToolElementViewModel form = await _kit.CardAsync("report", ("project", "Maswadda {{phase}}"), ("private", "true"), ("format", "short"));

        FrameworkElement drawn = await ElementModesTests.DrawAsync([empty, picking, asking, destructive, markdown, json, arabic, failed, form], theme, $"mcp-tool-{theme}", 1640, 1000);
        Assert.Contains(In<Button>(drawn), b => Equals(b.Content, "Choose a tool"));
        Assert.Contains(In<TextBox>(drawn), t => t.Text.Contains("\"project\": \"Maswadda\"", StringComparison.Ordinal));
        Assert.True(arabic.IsRtl);
    });

    [Fact]
    public void TheKeyboard_ChoosesATool_AndRunsIt() => HiddenDesktop.Run(async () =>
    {
        McpToolElementViewModel card = await _kit.NewCardAsync();
        (Window window, _) = await Show(card);
        await McpCardKit.Run(card.ChooseCommand);
        await McpCardKit.Run(card.PickCommand, card.Choices[0]);
        await HiddenDesktop.SettleAsync();
        await HiddenDesktop.TypeAsync(window, "e");
        await HiddenDesktop.PressAsync(window, Key.Down);
        await HiddenDesktop.PressAsync(window, Key.Up);
        await HiddenDesktop.TypeAsync(window, "cho");
        await HiddenDesktop.PressAsync(window, Key.Enter);
        Assert.Equal("echo", card.Title);
        await McpCardKit.Run(card.ChooseCommand);
        await HiddenDesktop.SettleAsync();
        await HiddenDesktop.PressAsync(window, Key.Escape);
        Assert.False(card.IsPicking);
        window.Close();
    });

    /// <summary>No pause of the window over 100 ms: 300 tools, an answer of 5 MB and a server that never answers.</summary>
    [Fact]
    public void MuchToShow_AndASilentServer_DoNotHoldUpTheWindow() => HiddenDesktop.Run(async () =>
    {
        for (int i = 0; i < 300; i++)
        {
            _kit.Server1.Tools.Add(($"tool_{i}", $"Does thing number {i} for the project", ToolServer.TextSchema, false));
        }

        // The first card of a window loads its styles; that is measured by other tests.
        McpToolElementViewModel warm = await _kit.CardAsync("echo", ("text", Report));
        await McpCardKit.Run(warm.RunCommand);
        await McpCardKit.Run(warm.AllowCommand);
        (Window window, _) = await Show(warm);
        await McpCardKit.Run(warm.ChooseCommand);
        await Task.Delay(300);
        window.Close();

        McpToolElementViewModel card = await _kit.NewCardAsync();
        (window, ElementChrome chrome) = await Show(card);
        await Measure("open the list of 300 tools", async () =>
        {
            await McpCardKit.Run(card.ChooseCommand);
            await Task.Delay(300);
        });
        Assert.InRange(In<ListBoxItem>(chrome).Count(), 1, 40);
        Assert.Equal(305, card.Choices.Count);
        await Measure("search in it", async () =>
        {
            await HiddenDesktop.TypeAsync(window, "number 29");
            await Task.Delay(100);
        });
        Assert.Equal(13, card.Choices.Count);
        await Measure("move in it", async () =>
        {
            for (int i = 0; i < 10; i++)
            {
                await HiddenDesktop.PressAsync(window, Key.Down);
            }
        });
        card.Search = "megabytes";
        await Measure("choose", async () =>
        {
            await McpCardKit.Run(card.PickMarkedCommand);
            await Task.Delay(200);
        });
        await McpCardKit.Run(card.RunCommand);
        await Measure("run, and show 5 MB", async () =>
        {
            await McpCardKit.Run(card.AllowCommand);
            await Task.Delay(1500);
        });
        Assert.InRange(In<TextBox>(chrome).Count(t => t.IsReadOnly), 1, 40);
        ScrollViewer scroll = In<ScrollViewer>(chrome).Single(v => v.CanContentScroll && v.ScrollableHeight > 10_000);
        await Measure("scroll through it", async () =>
        {
            for (int i = 0; i < 10; i++)
            {
                scroll.ScrollToVerticalOffset(scroll.ScrollableHeight * i / 9);
                await Task.Delay(50);
            }
        });
        Assert.Contains(In<TextBox>(chrome), t => t.IsReadOnly && t.Text.Contains("Item number 99999", StringComparison.Ordinal));
        window.Close();

        McpToolElementViewModel silent = await _kit.CardAsync("hang");
        (window, chrome) = await Show(silent);
        await McpCardKit.Run(silent.RunCommand);
        await Measure("wait for a silent server, and cancel", async () =>
        {
            Task run = McpCardKit.Run(silent.AllowCommand);
            await Task.Delay(1000);
            Assert.True(silent.IsRunning);
            Assert.Contains(In<Skeleton>(chrome), s => s.IsLoading);
            silent.CancelCommand.Execute(null);
            await run;
        });
        Assert.StartsWith("Cancelled.", silent.Notice, StringComparison.Ordinal);
        window.Close();
        Assert.Empty(_slow);
    });

    private readonly List<string> _slow = [];

    private async Task Measure(string what, Func<Task> work)
    {
        TimeSpan longest = await UiPause.LongestAsync(work);
        output.WriteLine($"{what}: {longest.TotalMilliseconds:0} ms");
        if (longest > UiPause.Allowed)
        {
            _slow.Add($"{what}: {longest.TotalMilliseconds:0} ms");
        }
    }

    private async Task<McpToolElementViewModel> Ran(string tool, params (string, string)[] values)
    {
        McpToolElementViewModel card = await _kit.CardAsync(tool, values);
        await McpCardKit.Run(card.RunCommand);
        await McpCardKit.Run(card.AllowCommand);
        return card;
    }

    private static async Task<(Window, ElementChrome)> Show(McpToolElementViewModel card)
    {
        var chrome = new ElementChrome { DataContext = card };
        var window = new Window { Resources = ElementScreen.LoadResources("Light"), Width = 520, Height = 520, Left = 10, Top = 10, Content = ElementScreen.Host(chrome) };
        window.Show();
        window.Activate();
        await HiddenDesktop.SettleAsync();
        return (window, chrome);
    }

    private static IEnumerable<T> In<T>(DependencyObject parent) where T : DependencyObject => CodeLanguageCardTests.In<T>(parent);
}
