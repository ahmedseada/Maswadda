using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Maswadda.App.Elements;
using Maswadda.App.Slides;
using Maswadda.App.ViewModels;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Application.Slides;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Tests.AppWindows;
using Maswadda.Tests.Elements;
using Maswadda.Tests.TestDoubles;
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.Slides;

/// <summary>The slides window on a real pad with a pretend model: writing, changing, keeping, showing, and what is never in it.</summary>
[Trait("Category", "Ai")]
public sealed class SlidesWindowTests(ITestOutputHelper output)
{
    [Fact]
    public void Slides_ComeOneByOne_AreChanged_KeptWithThePad_AndOpenAgain() => Run(async (rig, port, slides) =>
    {
        CanvasItemViewModel note = await rig.NewAsync(CanvasItemType.Text, "The hall holds 40 people", "The hall");
        CanvasItemViewModel code = await rig.NewAsync(CanvasItemType.Code, LongCode, "Seats", x: 700);
        CanvasItemViewModel picture = await PictureAsync(rig);
        SlidesViewModel vm = slides.Create(card: null)!;
        var window = new SlidesWindow(vm, Fail);
        window.Show();
        await HiddenDesktop.SettleAsync();
        CardPictures.Save(window, "slides-empty-light");
        Assert.True(vm.IsEmpty && !vm.ShowCommand.CanExecute(null));

        Task writing = vm.WriteAsync();
        await port.Asked.Task;
        Assert.Equal(["The hall", "Seats", "Plan"], port.Request!.Cards.Select(c => c.Title).Order(StringComparer.Ordinal).Reverse().OrderBy(t => t == "Plan" ? 2 : t == "Seats" ? 1 : 0));
        port.SoFar!.Report(new SlideShow("Our hall", [Hall(note)]));
        await AppWindowRig.UntilAsync(() => vm.Slides.Count == 2, "the first slide");
        SlideViewModel first = vm.Slides[1];
        await HiddenDesktop.SettleAsync();
        await Task.Delay(300); // the skeleton comes a little later
        CardPictures.Save(window, "slides-writing-light");
        Assert.True(vm.IsBusy && !vm.AddCommand.CanExecute(null) && !vm.ShowCommand.CanExecute(null));

        port.Finish(new SlideShow("Our hall", [Hall(note), new Slide("Seats", ["Counts the seats"], [code.Id]), new Slide("Plan", ["Doors at the left"], [picture.Id])]), notShown: ["Food"], dropped: 1);
        await writing;
        Assert.Same(first, vm.Slides[1]); // the one that was there did not flicker
        Assert.Equal([1, 2, 3, 4], vm.Slides.Select(s => s.Number));
        Assert.Contains("“Food”", vm.NoticeText, StringComparison.Ordinal);
        CanvasItemViewModel kept = Assert.Single(rig.H.Board.Items, SlidesPad.IsSlides);
        Assert.Equal(("Slides: Home", true), (kept.Title, ((CodeElementViewModel)kept).IsMarkdown));
        Assert.DoesNotContain(rig.H.Board.Items, i => i != kept && i.X + i.Width > kept.X && i.X < kept.X + kept.Width && i.Y + i.EffectiveHeight > kept.Y && i.Y < kept.Y + kept.EffectiveHeight);

        // Changes: words, order, a new slide, a deleted one.
        await Task.WhenAll(vm.Slides.Select(s => s.Loading));
        vm.Selected = vm.Slides[2];
        await HiddenDesktop.SettleAsync();
        CardPictures.Save(window, "slides-code-light");
        Assert.Equal(("The first 16 of 60 lines", 16), (vm.Slides[2].Visuals[0].Note, vm.Slides[2].Visuals[0].Code!.Split('\n').Length));
        Assert.NotNull(vm.Slides[3].Visuals[0].Picture);
        vm.Selected = vm.Slides[3];
        vm.UpCommand.Execute(null);
        vm.UpCommand.Execute(null);
        Assert.False(vm.UpCommand.CanExecute(null)); // the title slide stays the first
        Assert.Equal(["Our hall", "Plan", "The hall", "Seats"], vm.Slides.Select(s => s.Title));
        vm.AddCommand.Execute(null);
        vm.Selected!.Title = "Mine";
        vm.Selected.PointsText = "one\n\n two ";
        vm.Selected = vm.Slides[^1];
        vm.DeleteCommand.Execute(null);
        vm.Slides[0].Title = "The big hall";
        vm.Selected = vm.Slides[0];
        Assert.False(vm.DeleteCommand.CanExecute(null));
        await HiddenDesktop.SettleAsync();
        CardPictures.Save(window, "slides-title-light");
        Assert.Equal("The big hall", AppWindowRig.In<TextBox>(window).First(b => b.IsVisible).Text);

        window.Close();
        await AppWindowRig.UntilAsync(() => rig.H.Board.Items.Any(i => SlidesPad.IsSlides(i) && i.TextContent!.Contains("Mine", StringComparison.Ordinal)), "the changes are kept");
        await rig.H.Main.ShowPadAsync(rig.Second.Id);
        await rig.H.Main.ShowPadAsync(rig.Pad.Id);
        kept = Assert.Single(rig.H.Board.Items, SlidesPad.IsSlides);
        SlidesViewModel again = slides.Create(kept)!;
        Assert.Equal(["The big hall", "Plan", "Mine", "The hall"], again.Slides.Select(s => s.Title));
        Assert.Equal(["one", "two"], again.Slides[2].Points);
        Assert.Equal(picture.Id, Assert.Single(again.Slides[1].Links).Id);

        // A click on a card's name asks for that card.
        (Guid, Guid)? asked = null;
        CardLinks.Open = (board, card) => asked = (board, card);
        again.OpenCardCommand.Execute(again.Slides[1].Links[0]);
        Assert.Equal((rig.Pad.Id, picture.Id), asked);

        await rig.H.Board.UndoAsync(); // one step per keeping
        Assert.DoesNotContain("Mine", rig.H.Board.Items.Single(SlidesPad.IsSlides).TextContent, StringComparison.Ordinal);
    });

    [Fact]
    public void SecretCards_AreNeverInIt_AndASelectionLimitsIt() => Run(async (rig, port, slides) =>
    {
        CanvasItemViewModel note = await rig.NewAsync(CanvasItemType.Text, "Public words", "Open");
        CanvasItemViewModel second = await rig.NewAsync(CanvasItemType.Text, "More words", "Second", x: 600);
        foreach (CanvasItemType type in Enum.GetValues<CanvasItemType>().Where(t => PrivateCards.Has(t) && t is not CanvasItemType.Terminal))
        {
            await rig.NewAsync(type, "HIDDEN-" + type, "HIDDEN-" + type, x: 1500 + ((int)type * 700));
        }

        note.IsSelected = true;
        SlidesPad pad = SlidesPad.Of(rig.H.Board)!;
        Assert.Equal([note.Id, second.Id], pad.Sources.Select(s => s.Card.Id));
        Assert.True(pad.PrivateCards >= 6);
        SlidesViewModel vm = slides.Create(card: null)!;
        Assert.Equal(["Selected cards (1)", "The whole pad (2)"], vm.CardChoices.Select(c => c.Label));
        port.Finish(new SlideShow("Open", [new Slide("Open", ["Public words"], [note.Id])]));
        await vm.WriteAsync();
        Assert.Equal(note.Id, Assert.Single(port.Request!.Cards).Id);

        // The kept show is no source, and remembers what it was made from.
        CanvasItemViewModel kept = rig.H.Board.Items.Single(SlidesPad.IsSlides);
        Assert.Equal(note.Id.ToString(), CardMetadata.Parse(kept.Model.Metadata).GetText(SlideShowText.Mark));
        Assert.Equal(2, SlidesPad.Of(rig.H.Board)!.Sources.Count);
        Assert.Equal("The same cards (1)", slides.Create(kept)!.CardChoices[0].Label);
    });

    [Fact]
    public void ThePalette_OpensTheWindow_AndTheCardOfTheSlides_OpensThemAgain() => Run(async (rig, port, slides) =>
    {
        CanvasItemViewModel note = await rig.NewAsync(CanvasItemType.Text, "The hall holds 40 people", "The hall");
        var main = new Window { Width = 300, Height = 200 };
        main.Show();
        slides.Attach(main);
        rig.H.Main.BuildCommandActions().Single(a => a.Id == "pad.slides").Command!.Execute(null);
        await AppWindowRig.UntilAsync(() => main.OwnedWindows.Count == 1, "the window");
        var window = (SlidesWindow)main.OwnedWindows[0];
        port.Finish(new SlideShow("Our hall", [Hall(note)]));
        await ((SlidesViewModel)window.DataContext).WriteAsync();

        // The card of this window brings it to the front instead of opening a second one.
        CanvasItemViewModel kept = rig.H.Board.Items.Single(SlidesPad.IsSlides);
        kept.GetActions(rig.H.Board.CreateActionContext()).Single(a => a.Id == SlidesHost.ActionId).Command!.Execute(null);
        Assert.Single(main.OwnedWindows.Cast<Window>());
        window.Close();
        await HiddenDesktop.SettleAsync();

        kept.GetActions(rig.H.Board.CreateActionContext()).Single(a => a.Id == SlidesHost.ShowActionId).Command!.Execute(null);
        await AppWindowRig.UntilAsync(() => main.OwnedWindows.Count == 1 && ((SlidesWindow)main.OwnedWindows[0]).OpenShow is not null, "the show");
        window = (SlidesWindow)main.OwnedWindows[0];
        window.OpenShow!.Close();
        window.Close();

        // Nothing selected: the palette opens the pad's slides again.
        rig.H.Board.ClearSelection();
        rig.H.Main.BuildCommandActions().Single(a => a.Id == "pad.slides").Command!.Execute(null);
        await AppWindowRig.UntilAsync(() => main.OwnedWindows.Count == 1, "the window again");
        Assert.Equal(2, ((SlidesViewModel)((Window)main.OwnedWindows[0]).DataContext).Slides.Count);
        Assert.DoesNotContain(note.GetActions(rig.H.Board.CreateActionContext()), a => a.Id == SlidesHost.ActionId);
        main.OwnedWindows[0].Close();
        main.Close();
        await HiddenDesktop.SettleAsync();
    });

    [Fact]
    public void Stop_KeepsWhatIsDone_AndAFailedRunBringsTheSlidesBack() => Run(async (rig, port, slides) =>
    {
        CanvasItemViewModel note = await rig.NewAsync(CanvasItemType.Text, "The hall holds 40 people", "The hall");
        SlidesViewModel vm = slides.Create(card: null)!;
        Task writing = vm.WriteAsync();
        await port.Asked.Task;
        port.SoFar!.Report(new SlideShow("Our hall", [Hall(note)]));
        await AppWindowRig.UntilAsync(() => vm.Slides.Count == 2, "the first slide");
        vm.StopCommand.Execute(null);
        await writing;
        Assert.True(port.Stopped.IsCancellationRequested);
        Assert.Equal((false, 2), (vm.IsBusy, vm.Slides.Count));
        Assert.Contains("Stopped", vm.ProblemText, StringComparison.Ordinal);
        await AppWindowRig.UntilAsync(() => rig.H.Board.Items.Any(SlidesPad.IsSlides), "it is kept");

        port.Answer(AiResult<WrittenSlides>.NotConfigured("Get a chat model in Settings."));
        await vm.WriteAsync();
        Assert.Equal(("Get a chat model in Settings.", "Our hall", "The hall"), (vm.ProblemText, vm.Slides[0].Title, vm.Slides[1].Title));
        Assert.Single(rig.H.Board.Items, SlidesPad.IsSlides);
    });

    [Fact]
    public void Show_FillsTheScreen_AndFollowsTheKeys_AlsoFromRightToLeft() => Run(async (rig, port, slides) =>
    {
        CanvasItemViewModel code = await rig.NewAsync(CanvasItemType.Code, LongCode, "Seats");
        CanvasItemViewModel picture = await PictureAsync(rig);
        SlidesViewModel vm = slides.Create(card: null)!;
        port.Finish(new SlideShow("Our hall", [new Slide("Seats", ["Counts the seats", "Says when the hall is full"], [code.Id]), new Slide("Plan", ["Doors at the left"], [picture.Id]), new Slide("Many", [.. Enumerable.Range(1, 14).Select(i => $"Point {i} is a rather long one that needs more than one line on the slide")], [])]));
        var window = new SlidesWindow(vm, Fail);
        window.Show();
        await vm.WriteAsync();
        await Task.WhenAll(vm.Slides.Select(s => s.Loading));
        vm.Selected = vm.Slides[0];
        window.ShowSlides();
        await AppWindowRig.UntilAsync(() => window.OpenShow is not null, "the show");
        SlideShowWindow show = window.OpenShow!;
        await HiddenDesktop.SettleAsync();
        Assert.Equal(WindowState.Maximized, show.WindowState);
        Assert.True(show.ActualWidth >= SystemParameters.PrimaryScreenWidth && show.ActualHeight >= SystemParameters.PrimaryScreenHeight, $"{show.ActualWidth} x {show.ActualHeight}");
        CardPictures.Save((FrameworkElement)show.Content, "show-title-light");
        await PressAsync(show, (Key.Right, 1), (Key.Space, 2), (Key.PageDown, 3), (Key.Down, 3), (Key.Left, 2), (Key.PageUp, 1), (Key.End, 3), (Key.Home, 0), (Key.Up, 0), (Key.Right, 1));
        CardPictures.Save((FrameworkElement)show.Content, "show-code-light");
        rig.Theme = "Dark";
        await PressAsync(show, (Key.Right, 2));
        CardPictures.Save((FrameworkElement)show.Content, "show-picture-dark");
        await PressAsync(show, (Key.Right, 3));
        CardPictures.Save((FrameworkElement)show.Content, "show-many-dark");
        await HiddenDesktop.PressAsync(show, Key.Escape);
        await AppWindowRig.UntilAsync(() => window.OpenShow is null, "Escape ends it");
        Assert.Equal(3, vm.Slides.IndexOf(vm.Selected!));
        CardPictures.Save(window, "slides-many-dark");

        // Arabic: the left arrow goes on.
        foreach ((SlideViewModel slide, string title, string points) in vm.Slides.Zip(["قاعتنا", "المقاعد", "المخطط", "أخيرا"], ["", "تعد المقاعد الفارغة\nتقول متى تمتلئ القاعة", "الأبواب على اليسار", "نهاية"]).Select(z => (z.First, z.Second, z.Third)))
        {
            slide.Title = title;
            slide.PointsText = points;
        }

        vm.Selected = vm.Slides[1];
        await HiddenDesktop.SettleAsync();
        CardPictures.Save(window, "slides-arabic-dark");
        rig.Theme = "Light";
        window.ShowSlides();
        await AppWindowRig.UntilAsync(() => window.OpenShow is not null, "the show");
        show = window.OpenShow!;
        await HiddenDesktop.SettleAsync();
        CardPictures.Save((FrameworkElement)show.Content, "show-arabic-light");
        await PressAsync(show, (Key.Left, 2), (Key.Right, 1), (Key.Right, 0));
        show.Close();
        window.Close();
        await HiddenDesktop.SettleAsync();

        async Task PressAsync(SlideShowWindow to, params (Key Key, int Slide)[] keys)
        {
            foreach ((Key key, int slide) in keys)
            {
                await HiddenDesktop.PressAsync(to, key);
                await HiddenDesktop.SettleAsync();
                Assert.Equal((key, slide), (key, vm.Slides.IndexOf(to.Current)));
            }
        }
    });

    [Fact]
    [RunsAlone]
    public void OpeningAndWriting_DoNotStopTheWindow_OnABigPad() => Run(async (rig, port, slides) =>
    {
        CanvasItem[] many = [.. Enumerable.Range(0, 150).Select(i => New(rig, CanvasItemType.Text, $"Card {i}", string.Join('\n', Enumerable.Repeat($"Words of card {i}.", 60)), i % 15 * 400, i / 15 * 300))];
        await StoreAsync(rig, many);
        CanvasItemViewModel picture = await PictureAsync(rig, 4000);
        SlidesViewModel vm = null!;
        SlidesWindow window = null!;
        for (int round = 1; round <= 3; round++)
        {
            TimeSpan reading = await UiPause.LongestAsync(() =>
            {
                vm = slides.Create(card: null)!;
                return Task.CompletedTask;
            });
            TimeSpan opening = await UiPause.LongestAsync(async () =>
            {
                window = new SlidesWindow(vm, Fail);
                window.Show();
                await HiddenDesktop.SettleAsync();
            });
            port.Finish(new SlideShow("Many", [.. many.Take(20).Select((c, i) => new Slide($"Card {i}", [$"Words of card {i}"], [c.Id, picture.Id]))]));
            TimeSpan writing = await UiPause.LongestAsync(async () =>
            {
                await vm.WriteAsync();
                await Task.WhenAll(vm.Slides.Select(s => s.Loading));
            });
            TimeSpan showing = await UiPause.LongestAsync(async () =>
            {
                window.ShowSlides();
                await AppWindowRig.UntilAsync(() => window.OpenShow is not null, "the show");
                await HiddenDesktop.SettleAsync();
                window.OpenShow!.Close();
            });
            output.WriteLine($"PAUSE round {round}: read the pad {reading.TotalMilliseconds:N0} ms, open {opening.TotalMilliseconds:N0} ms, write, picture and keep {writing.TotalMilliseconds:N0} ms, show {showing.TotalMilliseconds:N0} ms");
            Assert.True(new[] { reading, opening, writing, showing }.Max() < UiPause.Allowed);
            window.Close();
            await HiddenDesktop.SettleAsync();
        }
    });

    private static readonly string LongCode = "public static int CountTheSeatsThatAreStillFreeInTheBigHallOfTheHouse(IReadOnlyList<Seat> seats)\n" + string.Join('\n', Enumerable.Range(2, 59).Select(i => $"    seats[{i}].Check();"));

    private static Slide Hall(CanvasItemViewModel card) => new("The hall", ["Holds 40 people"], [card.Id]);

    private static void Fail(Exception ex) => throw new InvalidOperationException("The slides window failed.", ex);

    private static CanvasItem New(AppWindowRig rig, CanvasItemType type, string title, string? text, double x, double y, string? file = null) =>
        CanvasItem.Create(rig.Pad.Id, type, title, CanvasRect.Create(x, y, 320, 240), StorageMode.Inline, rig.H.Clock.UtcNow, textContent: text, filePath: file);

    private static async Task<CanvasItemViewModel> PictureAsync(AppWindowRig rig, int width = 1200)
    {
        string file = Path.Combine(rig.NewFolder("pictures"), "plan.png");
        var drawing = new DrawingVisual();
        using (DrawingContext draw = drawing.RenderOpen())
        {
            draw.DrawRectangle(Brushes.SteelBlue, null, new Rect(0, 0, width, width / 2));
            draw.DrawEllipse(Brushes.Gold, null, new Point(width / 4, width / 4), width / 8, width / 8);
        }

        var picture = new RenderTargetBitmap(width, width / 2, 96, 96, PixelFormats.Pbgra32);
        picture.Render(drawing);
        var png = new PngBitmapEncoder { Frames = { BitmapFrame.Create(picture) } };
        using (FileStream stream = File.Create(file))
        {
            png.Save(stream);
        }

        CanvasItem card = New(rig, CanvasItemType.Image, "Plan", null, 100, 3200, file);
        await StoreAsync(rig, card);
        return rig.H.Board.Items.Single(i => i.Id == card.Id);
    }

    private static async Task StoreAsync(AppWindowRig rig, params CanvasItem[] cards)
    {
        await rig.H.Items.SaveBatchAsync(cards);
        await rig.H.Main.ShowPadAsync(rig.Second.Id);
        await rig.H.Main.ShowPadAsync(rig.Pad.Id);
    }

    private void Run(Func<AppWindowRig, FakeSlides, SlidesHost, Task> test, [System.Runtime.CompilerServices.CallerMemberName] string name = "") => AppWindowRig.Run(
        output,
        rig =>
        {
            var port = new FakeSlides();
            return test(rig, port, new SlidesHost(rig.H.Main, port, rig.H.Items, rig.H.Bus, rig.H.Clock, rig.Notifications));
        },
        name,
        typeof(SlidesWindowTests));

    /// <summary>A model that answers when the test says so.</summary>
    private sealed class FakeSlides : ISlidesPort
    {
        private readonly TaskCompletionSource<AiResult<WrittenSlides>> _first = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private AiResult<WrittenSlides>? _next;

        public TaskCompletionSource Asked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public SlidesRequest? Request { get; private set; }

        public IProgress<SlideShow>? SoFar { get; private set; }

        public CancellationToken Stopped { get; private set; }

        public void Finish(SlideShow show, IReadOnlyList<string>? notShown = null, int dropped = 0) => Answer(AiResult<WrittenSlides>.Ok(new WrittenSlides(show, notShown ?? [], dropped, null)));

        public void Answer(AiResult<WrittenSlides> answer)
        {
            _next = answer;
            _first.TrySetResult(answer);
        }

        public async Task<AiResult<WrittenSlides>> WriteAsync(SlidesRequest request, IProgress<SlideShow>? soFar = null, IProgress<string>? progress = null, CancellationToken ct = default)
        {
            (Request, SoFar, Stopped) = (request, soFar, ct);
            Asked.TrySetResult();
            try
            {
                return _next ?? await _first.Task.WaitAsync(ct);
            }
            catch (OperationCanceledException)
            {
                return AiResult<WrittenSlides>.Fail("Stopped.");
            }
        }
    }
}
