using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Maswadda.App.Terminal;
using Maswadda.Tests.Launcher;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.Terminal;

/// <summary>Mouse, keys and screen of a full-screen program that runs in the terminal on a real pseudo console.</summary>
[Trait("Category", "Integration")]
public sealed class TerminalProgramTests : IDisposable
{
    private const string Esc = "<ESC>";
    private readonly string _folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"MaswaddaTerminal_{Guid.NewGuid():N}")).FullName;

    private string Log => Path.Combine(_folder, "input.txt");

    public void Dispose()
    {
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
            // The program is still ending.
        }
    }

    [Fact]
    public void AProgramThatReadsText_GetsMouseAndKeys_AndIsForgottenWhenItCrashes() => HiddenDesktop.Run(async () =>
    {
        using TerminalStage stage = await TerminalStage.OpenAsync(new ConPtyTerminalFactory());
        TerminalScreenBuffer buffer = stage.Session.Buffer;
        await StartAsync(stage, "vt", "1049,1003,1006,1004,2004,>1u");
        Assert.True(buffer.IsAlternateScreen);
        Assert.Equal(TerminalMouseTracking.Motion, buffer.MouseTracking);

        await stage.MoveAsync(stage.Cell(4, 5));
        await stage.PressAsync(stage.Cell(4, 5));
        await stage.MoveAsync(stage.Cell(8, 5));
        await stage.ReleaseAsync(stage.Cell(8, 5));
        await stage.WheelAsync(stage.Cell(8, 5), 120);
        await stage.KeyAsync(Key.Up);
        await stage.KeyAsync(Key.Left, ModifierKeys.Control);
        await stage.KeyAsync(Key.Enter, ModifierKeys.Shift);
        await stage.KeyAsync(Key.Tab, ModifierKeys.Shift);
        await stage.KeyAsync(Key.Escape);
        await HiddenDesktop.TypeAsync(stage.Window, "\u0633\u0644\u0627\u0645");
        stage.Session.Paste("a\r\nb");
        string[] expected =
        [
            "[<35;5;6M", "[<0;5;6M", "[<32;9;6M", "[<0;9;6m", "[<64;9;6M", "[A", "[1;5D", "[13;2u", "[9;2u", "[27u",
            "\u0633\u0644\u0627\u0645", "[200~a<CR>b" + Esc + "[201~"
        ];
        await UntilAsync(() => AreInOrder(expected, ReadAsOne()), Read);

        // It ends without putting anything back.
        await HiddenDesktop.TypeAsync(stage.Window, "q");
        await UntilAsync(() => buffer.MouseTracking == TerminalMouseTracking.None, buffer.GetScreenText);
        Assert.False(buffer.IsAlternateScreen);
        Assert.False(buffer.BracketedPasteMode);
        Assert.True(buffer.KeyModes.HasFlag(TerminalKeyModes.ConsoleRecords)); // the pseudo console's own wish stays
        Assert.Equal(TerminalKeyModes.None, buffer.KeyModes & TerminalKeyModes.Disambiguate);

        // The shell works on, in step with the pseudo console.
        stage.Session.Write("echo still-here\r");
        await UntilAsync(() => buffer.GetScreenText().Split('\n').Contains("still-here"), buffer.GetScreenText);
    });

    [Fact]
    public void AProgramThatReadsWindowsEvents_GetsMouseAndKeys() => HiddenDesktop.Run(async () =>
    {
        using TerminalStage stage = await TerminalStage.OpenAsync(new ConPtyTerminalFactory());
        await StartAsync(stage, "win32", "1049");
        await UntilAsync(() => stage.Session.Buffer.MouseTracking == TerminalMouseTracking.Motion, stage.Session.Buffer.GetScreenText); // the pseudo console asks for it

        await stage.PressAsync(stage.Cell(4, 5));
        await stage.MoveAsync(stage.Cell(8, 5));
        await stage.ReleaseAsync(stage.Cell(8, 5));
        await stage.WheelAsync(stage.Cell(8, 5), -120);
        await stage.KeyAsync(Key.Escape);
        await stage.MoveAsync(stage.Cell(9, 5));
        await stage.KeyAsync(Key.Up);
        await stage.KeyAsync(Key.Enter, ModifierKeys.Shift);
        string[] expected =
        [
            "mouse x=4 y=5 buttons=1", "mouse x=8 y=5 buttons=1 wheel=0 state=0 flags=1", "mouse x=8 y=5 buttons=0", "wheel=-",
            "key vk=27 char=27 state=0", "mouse x=9 y=5", "key vk=38", "key vk=13 char=13 state=16"
        ];
        await UntilAsync(() => expected.All(Read().Contains), Read);

        // It is told about a new size, and the screen is drawn again.
        stage.Window.Width = 640;
        await UntilAsync(() => Read().Contains($"size {stage.Session.Buffer.Columns}x{stage.Session.Buffer.Rows}"), Read);
        await UntilAsync(() => stage.Session.Buffer.GetLineText(stage.Session.Buffer.ScrollbackCount + 1) == "READY", stage.Session.Buffer.GetScreenText);

        await HiddenDesktop.TypeAsync(stage.Window, "q");
        await UntilAsync(() => stage.Session.Buffer.MouseTracking == TerminalMouseTracking.None, stage.Session.Buffer.GetScreenText);
    });

    [Fact]
    public void ClearTerminal_ClearsTheCommandPrompt_AlsoWithHalfACommandTyped() => HiddenDesktop.Run(async () =>
    {
        using TerminalStage stage = await TerminalStage.OpenAsync(new ConPtyTerminalFactory());
        TerminalScreenBuffer buffer = stage.Session.Buffer;
        await UntilAsync(() => buffer.GetScreenText().Contains('>'), buffer.GetScreenText);
        stage.Session.Write("echo before\r");
        await UntilAsync(() => buffer.GetScreenText().Split('\n').Contains("before"), buffer.GetScreenText);
        stage.Session.Write("half");
        await UntilAsync(() => buffer.GetScreenText().EndsWith(">half", StringComparison.Ordinal), buffer.GetScreenText);

        stage.Session.Clear();
        stage.Session.Write("echo after\r");

        await UntilAsync(() => buffer.GetScreenText().Split('\n').Contains("after"), buffer.GetScreenText);
        Assert.DoesNotContain("before", buffer.GetScreenText());
        Assert.DoesNotContain("not recognized", buffer.GetScreenText());
    });

    /// <summary>Ctrl+J is "new line" for programs, so it only opens and closes the panel from outside the terminal.</summary>
    [Fact]
    public void PanelShortcuts_LeaveCtrlJToTheTerminal() => HiddenDesktop.Run(async () =>
    {
        using TerminalStage stage = await TerminalStage.OpenAsync();
        stage.Shells = new QuietPtyFactory();
        var service = new TerminalSessionService(new ShellProfileCatalog(new SystemShellEnvironment()), stage.Shells, _ => null);
        var row = new RowDefinition();
        var splitter = new GridSplitter();
        using var host = new TerminalPanelHost(stage.Window, service, stage.Panel, row, splitter);
        service.TogglePanel();
        stage.Window.PreviewKeyDown += (_, e) => host.HandleWindowPreviewKeyDown(e);
        stage.View.Focus();
        await Eventually.TrueAsync(() => stage.Shells.Last is not null);
        await HiddenDesktop.SettleAsync();
        stage.Sent();

        await stage.KeyAsync(Key.J, ModifierKeys.Control);
        Assert.Equal("\n", stage.Sent());
        Assert.True(service.IsPanelOpen);
        await stage.KeyAsync(Key.Escape);
        Assert.Equal("\u001b", stage.Sent());

        await stage.KeyAsync(Key.Oem3, ModifierKeys.Control);
        Assert.False(service.IsPanelOpen);
        stage.Window.Focus();
        await stage.KeyAsync(Key.J, ModifierKeys.Control);
        Assert.True(service.IsPanelOpen);
        service.Dispose();
    });

    private async Task StartAsync(TerminalStage stage, string kind, string modes)
    {
        TerminalScreenBuffer buffer = stage.Session.Buffer;
        await UntilAsync(() => buffer.GetScreenText().Contains('>'), buffer.GetScreenText);
        stage.Session.Write($"{LauncherTestFolder.TestProgram} terminal {kind} \"{Log}\" \"{modes}\"\r");
        await UntilAsync(() => buffer.GetScreenText().Split('\n').Contains("READY"), buffer.GetScreenText);
    }

    private string Read()
    {
        using var file = new FileStream(Log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return new StreamReader(file).ReadToEnd().Replace("\r\n", "\n");
    }

    /// <summary>All input in one line. The program writes a line for each read, and a busy computer gives it several keys in one read.</summary>
    private string ReadAsOne() => Read().Replace("\n", string.Empty);

    private static bool AreInOrder(string[] parts, string text)
    {
        int from = 0;
        foreach (string part in parts)
        {
            int at = text.IndexOf(part, from, StringComparison.Ordinal);
            if (at < 0)
            {
                return false;
            }

            from = at + part.Length;
        }

        return true;
    }

    private static async Task UntilAsync(Func<bool> done, Func<string> state)
    {
        for (int i = 0; i < 1000; i++)
        {
            if (done())
            {
                return;
            }

            await Task.Delay(20);
        }

        Assert.Fail("Waited 20 seconds. Now:\n" + state());
    }

    /// <summary>With MASWADDA_TERMINAL_SHOTS set to a folder, the panel is drawn there in each state.</summary>
    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public void ThePanel_WearsTheTheme(string theme) => HiddenDesktop.Run(async () =>
    {
        using TerminalStage stage = await TerminalStage.OpenAsync(theme: theme);
        const string esc = "\u001b";
        string lines = string.Concat(Enumerable.Range(1, 160).Select(i => $"{esc}[3{i % 7 + 1}m{i,4}{esc}[0m  src/app/file-{i}.cs  {new string('.', i % 40)} ok \u2705 \u0633\u0644\u0627\u0645\r\n"));
        await stage.FeedAsync(lines + "docs: https://example.com/terminal \u2764\uFE0F PS> ");
        Point link = stage.Cell(12, stage.Session.Buffer.CursorY);
        await stage.MoveAsync(link, ModifierKeys.Control);
        Draw("end");
        await stage.MoveAsync(link);

        stage.View.ScrollToLine(60);
        await HiddenDesktop.SettleAsync();
        await stage.PressAsync(stage.Cell(10, 4));
        await stage.MoveAsync(stage.Cell(22, 8));
        await stage.ReleaseAsync(stage.Cell(22, 8));
        Assert.StartsWith("app/file-", stage.View.SelectedText);
        Draw("scrolled-up-selection");

        int columns = stage.Session.Buffer.Columns;
        int rows = stage.Session.Buffer.Rows;
        string line = new('\u2500', columns - 2);
        string middle = string.Concat(Enumerable.Range(2, rows - 3).Select(r => $"{esc}[{r};1H\u2502{esc}[{r};{columns}H\u2502"));
        await stage.FeedAsync($"{esc}[?1049h{esc}[?1003;1006h{esc}[?25l{esc}[H\u256D{line}\u256E{middle}{esc}[{rows - 1};1H\u2570{line}\u256F" +
            $"{esc}[3;4H{esc}[1mFull screen{esc}[0m  \u4E2D\u6587 \U0001F600 \u2764\uFE0F|{esc}[5;4H{esc}[7m > first item   {esc}[0m{esc}[6;4H{esc}[4:3mwavy{esc}[4:0m plain{esc}[{rows};1H{esc}[2mwheel scrolls, Esc leaves{esc}[0m");
        Assert.Equal(Visibility.Collapsed, stage.ScrollBar.Visibility);
        Assert.Equal(Visibility.Collapsed, stage.ToEnd.Visibility);
        Draw("full-screen");

        void Draw(string state)
        {
            if (Environment.GetEnvironmentVariable("MASWADDA_TERMINAL_SHOTS") is { Length: > 0 } folder)
            {
                var picture = new RenderTargetBitmap((int)(stage.Panel.ActualWidth * 1.5), (int)(stage.Panel.ActualHeight * 1.5), 144, 144, PixelFormats.Pbgra32);
                picture.Render(stage.Panel);
                var png = new PngBitmapEncoder { Frames = { BitmapFrame.Create(picture) } };
                using FileStream file = File.Create(Path.Combine(folder, $"{state}-{theme}.png"));
                png.Save(file);
            }
        }
    });
}
