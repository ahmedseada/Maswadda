using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Maswadda.Ai.Idrak.Extras;
using Maswadda.App.Actions;
using Maswadda.App.Controls;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.Ports;
using Maswadda.Application.Search;
using Maswadda.Domain.Enums;
using Maswadda.Tests.Elements;
using Maswadda.Tests.TestDoubles;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Maswadda.Tests.Presentation;

/// <summary>What the user sees of Quick Open frame by frame: a search changes the screen once, and nothing around the list moves.</summary>
[Trait("Category", "Presentation")]
[Collection(PauseTests.Name)]
public sealed class QuickOpenFlickerTests
{
    private const string OwnProcess = "MASWADDA_QUICK_OPEN_FLICKER";

    /// <summary>A folder for the measured numbers and pictures; without it none are written.</summary>
    private static readonly string? Output = Environment.GetEnvironmentVariable("MASWADDA_QUICK_OPEN_FLICKER_OUT");

    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public async Task OpeningTypingAndClosing_ChangeTheScreenOncePerSearch(string theme)
    {
        // In a process of its own, as QuickOpenWindowTests: the overlay needs an Application.
        if (Environment.GetEnvironmentVariable(OwnProcess) is { } own)
        {
            if (own == theme)
            {
                HiddenDesktop.Run(() => UseAsync(theme));
            }

            return;
        }

        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (string argument in new[] { "test", typeof(QuickOpenFlickerTests).Assembly.Location, "--filter", "FullyQualifiedName~" + nameof(QuickOpenFlickerTests) })
        {
            start.ArgumentList.Add(argument);
        }

        start.Environment[OwnProcess] = theme;
        using Process process = Process.Start(start)!;
        Task<string> errors = process.StandardError.ReadToEndAsync();
        string output = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0, output + await errors);
    }

    private static async Task UseAsync(string theme)
    {
        _ = new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown, Resources = ElementScreen.LoadResources(theme) };
        var quickOpen = new QuickOpenViewModel(new NoNotifications(), matcher: new IdrakTextSearchService(NullLogger<IdrakTextSearchService>.Instance), cardSearch: new SlowCardSearch());
        var overlay = new QuickOpenOverlay { DataContext = quickOpen };
        var window = new Window { Content = overlay, Width = 900, Height = 700, ShowInTaskbar = false, FlowDirection = theme == "Dark" ? FlowDirection.RightToLeft : FlowDirection.LeftToRight };
        window.Show();
        window.Activate();
        await HiddenDesktop.SettleAsync();

        var screen = new Screen(overlay);
        var steps = new List<Step>();
        foreach (string round in new[] { "first", "again" })
        {
            var others = new TaskCompletionSource<IReadOnlyList<SearchableCard>>();
            await StepAsync($"{round}: open", () => quickOpen.Open(Catalog(others.Task)));
            await StepAsync($"{round}: late cards", () => others.SetResult(OtherCards), mayAddLater: true);
            await TypeAsync(round, "m", "e", "e");
            await StepAsync($"{round}: delete e", () => quickOpen.Query = "me", mayAddLater: true);
            await StepAsync($"{round}: delete e", () => quickOpen.Query = "m", mayAddLater: true);
            await StepAsync($"{round}: clear", () => quickOpen.Query = "");
            await StepAsync($"{round}: nothing found", () => quickOpen.Query = "zzqqxx");
            await StepAsync($"{round}: Arabic", () => quickOpen.Query = "تقرير", mayAddLater: true);
            await StepAsync($"{round}: +", () => quickOpen.Query = "+");
            await StepAsync($"{round}: last row", () => quickOpen.MoveSelection(-1));
            await StepAsync($"{round}: +ta", () => quickOpen.Query = "+ta");
            await StepAsync($"{round}: >", () => quickOpen.Query = ">");
            await StepAsync($"{round}: >s", () => quickOpen.Query = ">s");
            await CloseAsync(round);

            // The other pads' cards arrive while the user types.
            others = new();
            await StepAsync($"{round}: open", () => quickOpen.Open(Catalog(others.Task)));
            await TypeAsync(round, "m", "e");
            await StepAsync($"{round}: late cards in a search", () => others.SetResult(OtherCards), mayAddLater: true);
            await CloseAsync(round);
        }

        if (Output is not null)
        {
            await File.WriteAllTextAsync(Path.Combine(Output, $"numbers-{theme}.txt"), Step.Header + string.Concat(steps.Select(s => s.ToString())));
        }

        window.Close();
        Assert.All(steps, step =>
        {
            if (step.Name.EndsWith(": close", StringComparison.Ordinal) && step.Frames.Count == 0)
            {
                return; // gone before the next frame
            }

            Assert.True(step.Frames.Count > 0, step.Name);
            Assert.True(
                step.Heights.Count == 1 && step.Heights[0] == steps[0].Heights[0] && step.BoxWidths == 1 && step.WithoutHighlight == 0 && step.Blank == 0
                && step.ListChanges <= (step.MayAddLater ? 2 : 1),
                Step.Header + step);
            Assert.True(step.Pause < UiPause.Allowed, $"{step.Name}: {step.Pause.TotalMilliseconds:F0} ms");
        });

        async Task CloseAsync(string round)
        {
            await StepAsync($"{round}: close", quickOpen.Close);
            Assert.False(overlay.IsVisible);
        }

        async Task TypeAsync(string round, params string[] letters)
        {
            foreach (string letter in letters)
            {
                await StepAsync($"{round}: type {letter}", () => _ = HiddenDesktop.TypeAsync(window, letter), mayAddLater: true);
            }
        }

        async Task StepAsync(string name, Action act, bool mayAddLater = false)
        {
            Step step = new(name, mayAddLater);
            screen.Watch(step);
            step.Pause = await UiPause.LongestAsync(async () =>
            {
                act();
                await Task.Delay(450); // past the pause while typing, the slow cards and the time after which "Searching…" shows
                await quickOpen.PendingSearch;
                await Task.Delay(60);
            });
            screen.Watch(null);
            steps.Add(step);
            if (Output is not null)
            {
                Save(window, Path.Combine(Output, $"{theme}-{steps.Count:D2}-{string.Concat(name.Select(c => char.IsLetterOrDigit(c) ? c : '_'))}.png"));
            }
        }
    }

    private static void Save(Window window, string path)
    {
        var picture = new RenderTargetBitmap(900, 700, 96, 96, PixelFormats.Pbgra32);
        picture.Render((Visual)window.Content);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(picture));
        using FileStream file = File.Create(path);
        encoder.Save(file);
    }

    /// <summary>One frame, as laid out just before it is drawn.</summary>
    private sealed record Frame(double Height, double BoxWidth, string Rows, string? Highlighted, bool IsEmptyText, string Status);

    private sealed class Step(string name, bool mayAddLater)
    {
        public const string Header = "step                              frames  heights                     box widths   list changes  no highlight  blank  pause ms  status\n";

        public string Name => name;

        public bool MayAddLater => mayAddLater;

        public List<Frame> Frames { get; } = [];

        public TimeSpan Pause { get; set; }

        public IReadOnlyList<double> Heights => Frames.Select(f => Math.Round(f.Height)).Distinct().ToList();

        public int BoxWidths => Frames.Select(f => Math.Round(f.BoxWidth)).Distinct().Count();

        /// <summary>How often the drawn rows changed from one frame to the next.</summary>
        public int ListChanges => Frames.Zip(Frames.Skip(1)).Count(p => p.First.Rows != p.Second.Rows);

        public int WithoutHighlight => Frames.Count(f => f.Rows.Length > 0 && f.Highlighted is null);

        public int Blank => Frames.Count(f => f.Rows.Length == 0 && !f.IsEmptyText);

        public override string ToString() => string.Create(CultureInfo.InvariantCulture,
            $"{name,-34}{Frames.Count,6}  {Heights.Count,2}: {string.Join(' ', Heights),-23} {BoxWidths,10} {ListChanges,13} {WithoutHighlight,13} {Blank,6} {Pause.TotalMilliseconds,9:F0}  {string.Join('|', Frames.Select(f => f.Status).Distinct())}\n");
    }

    /// <summary>Notes what the overlay shows in every frame, while it shows.</summary>
    private sealed class Screen
    {
        private readonly QuickOpenOverlay _overlay;
        private Step? _step;

        public Screen(QuickOpenOverlay overlay)
        {
            _overlay = overlay;
            CompositionTarget.Rendering += (_, _) => Note();
        }

        public void Watch(Step? step) => _step = step;

        private void Note()
        {
            _overlay.UpdateLayout();
            if (_step is null || !_overlay.IsVisible)
            {
                return;
            }

            ListBox list = In<ListBox>(_overlay).First(l => l.Name == "ResultsListBox");
            var capsule = (FrameworkElement)VisualTreeHelper.GetChild((Grid)_overlay.Content, 0);
            List<(ListBoxItem Item, Rect Place)> rows = In<ListBoxItem>(list)
                .Where(r => r.IsVisible)
                .Select(r => (r, r.TransformToAncestor(list).TransformBounds(new Rect(r.RenderSize))))
                .Where(r => r.Item2.Bottom > 0 && r.Item2.Top < list.ActualHeight && r.Item2.Height > 0)
                .OrderBy(r => r.Item2.Top)
                .ToList();
            _step.Frames.Add(new Frame(
                capsule.ActualHeight,
                ((TextBox)_overlay.FindName("PaletteInputBox")).ActualWidth,
                string.Join(" / ", rows.Select(r => Text(r.Item))),
                rows.Where(r => r.Item.IsSelected).Select(r => Text(r.Item)).FirstOrDefault(),
                In<TextBlock>(_overlay).Any(t => t.IsVisible && t.Text.Contains("matches “", StringComparison.Ordinal)),
                In<TextBlock>(_overlay).FirstOrDefault(t => t.IsVisible && t.Text is "Searching…" or "Reading every pad…")?.Text ?? string.Empty));
        }

        private static string Text(ListBoxItem row) => row.DataContext is QuickOpenEntry e ? $"{e.Heading}:{e.Title}[{e.TitleParts.Match}]" : "?";
    }

    private static IEnumerable<T> In<T>(DependencyObject parent)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, i);
            if (child is T found)
            {
                yield return found;
            }

            foreach (T below in In<T>(child))
            {
                yield return below;
            }
        }
    }

    private static readonly IReadOnlyList<SearchableCard> OpenCards =
        [.. new[] { "Meeting notes", "Menu for the team lunch", "Milestones", "تقرير الربع الأول", "Shopping", "Memo to the team", "Release plan" }.Select((t, i) => Card(t, i, true))];

    private static readonly IReadOnlyList<SearchableCard> OtherCards =
        [.. Enumerable.Range(1, 60).Select(i => Card(i % 5 == 0 ? $"Meeting {i}" : i % 7 == 0 ? $"تقرير {i}" : $"Card {i}", 100 + i, false))];

    private static SearchableCard Card(string title, int age, bool isHere) =>
        new(Guid.NewGuid(), Guid.NewGuid(), "Some pad", title, $"The text of {title}: we meet on Monday 🙂 and write the minutes.", "NOTE", CanvasItemType.Text, DateTimeOffset.UnixEpoch.AddDays(isHere ? age : 200 - age), isHere);

    private static QuickOpenCatalog Catalog(Task<IReadOnlyList<SearchableCard>> others) => new()
    {
        Pads = [.. new[] { "Meetings", "Monday 📌", "Home", "Work", "Metrics", "المشروع", "Ideas" }.Select((t, i) => new QuickOpenPad(Guid.NewGuid(), t, i == 2, null, DateTimeOffset.UnixEpoch.AddDays(-i), i == 0))],
        OpenPadCards = OpenCards,
        LoadOtherCards = _ => others,
        Elements = ElementRegistry.Default.SearchEntries,
        RecentElements = [.. ElementRegistry.Default.SearchEntries.Take(3)],
        Commands = [.. Enumerable.Range(1, 80).Select(n => new ActionDescriptor($"c{n}", n % 3 == 0 ? $"Menu {n}" : $"Set {n}", new RelayCommand(() => { })))],
        Settings = [new QuickOpenSetting("theme", "Theme", "Look", "Light or dark", ["mode"]), new QuickOpenSetting("memory", "Memory", "AI", "What stays loaded", [])]
    };

    /// <summary>As the app's search by words and by meaning: the first hits soon, the others later.</summary>
    private sealed class SlowCardSearch : ICardSearchProvider
    {
        private readonly KeywordCardSearchProvider _keyword = new(new IdrakTextSearchService(NullLogger<IdrakTextSearchService>.Instance));

        public async Task<IReadOnlyList<CardSearchHit>> SearchAsync(string query, IReadOnlyList<SearchableCard> cards, int limit, CancellationToken ct = default,
            IProgress<IReadOnlyList<CardSearchHit>>? early = null)
        {
            IReadOnlyList<CardSearchHit> all = await _keyword.SearchAsync(query, cards, limit, ct);
            await Task.Delay(30, ct);
            early?.Report([.. all.Take(Math.Max(1, all.Count - 2))]);
            await Task.Delay(150, ct);
            return all;
        }
    }

    private sealed class NoNotifications : INotificationCenter
    {
        public void Publish(string title, string message, ToastSeverity severity = ToastSeverity.Info, NotificationCategory category = NotificationCategory.System, string? details = null)
        {
        }

        public void ReportCrash(string context, Exception exception) => throw exception;
    }
}
