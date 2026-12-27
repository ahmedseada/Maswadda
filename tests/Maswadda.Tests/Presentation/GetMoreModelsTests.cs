using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Maswadda.App.Controls.Ai;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.App.ViewModels.Ai;
using Maswadda.Application.Ai;
using Maswadda.Application.Elements;
using Maswadda.Application.PadAgent;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Tests.AgenticCode;
using Maswadda.Tests.Elements;
using Maswadda.Tests.TestDoubles;
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.Presentation;

/// <summary>The part "Get more" of a model choice (M1, M3). Nothing here uses the network: the downloads are pretend ones.</summary>
[Collection(PauseTests.Name)]
public sealed class GetMoreModelsTests(ITestOutputHelper output)
{
    private readonly PretendDownloads _pretend = new();
    private string? _picked;

    private ChatModelDownloads Downloads() => new(_pretend.Setup, _pretend, pickFolder: () => _picked);

    private static readonly Maswadda.Application.Arena.ArenaModelInfo Trained = ChatModelChoiceTests.Small with { Id = @"D:\models\Maswadda Functions 1.7B", Name = "Maswadda Functions 1.7B", ParameterCount = 1_700_000_000 };

    private ChatModelChoiceViewModel Choice(ChatModelDownloads downloads) =>
        new(new ChatModelListing(new ChatModelChoiceTests.Installed(ChatModelChoiceTests.Small), downloads: downloads), remark: FunctionModelTrials.Of);

    [Fact]
    public async Task GetMore_IsClosedAtFirst_AndOnlyInAnOpenList_AndNeverAChoice()
    {
        ChatModelChoiceViewModel choice = Choice(Downloads());
        await choice.ListAsync(withFits: true);
        Assert.All(choice.Rows, r => Assert.False(r.IsAction)); // arrows on the closed box reach only models

        await choice.OpenAsync();
        Assert.False(Assert.IsType<ChatModelMoreRow>(choice.Rows[^1]).IsOpen);
        Assert.Equal(3, choice.Rows.Count);

        await choice.ToggleMoreAsync();
        Assert.Equal(["Qwen3-0.6B · 378 MB", "Qwen3-235B-A22B 2507, full · 437.9 GB"], choice.Rows.OfType<ChatModelGetRow>().Select(r => r.Download.Title));
        Assert.Equal([typeof(ChatModelLinkRow), typeof(ChatModelOtherRow)], choice.Rows.TakeLast(2).Select(r => r.GetType()));
        Assert.Contains("not tested", choice.Rows.OfType<ChatModelGetRow>().First().Note, StringComparison.Ordinal);
        Assert.Empty(_pretend.Asked); // opening downloads nothing

        choice.Close();
        Assert.Equal(choice.Options, choice.Rows);
    }

    [Fact]
    public async Task ADownload_StartsOnlyWithItsClick_ShowsItsProgress_AndGoesOnWhenTheListCloses()
    {
        ChatModelDownloads downloads = Downloads();
        ChatModelChoiceViewModel choice = Choice(downloads);
        await choice.OpenAsync();
        await choice.ToggleMoreAsync();
        ChatModelDownload small = choice.Rows.OfType<ChatModelGetRow>().First().Download;

        small.ActionCommand.Execute(null);
        await Eventually.TrueAsync(() => _pretend.Asked.Count == 1);
        _pretend.Progress!.Report(new ModelDownloadProgress("q", 100L << 20, 400L << 20, null));
        await Eventually.TrueAsync(() => small.Percent == 25);
        Assert.Equal(("Cancel", "100 MB of 400 MB (25%)"), (small.ActionLabel, small.Status));

        choice.Close();
        ChatModelChoiceViewModel other = Choice(downloads); // another card
        await other.OpenAsync();
        Assert.Same(small, other.Rows.OfType<ChatModelGetRow>().First().Download); // open at once, because a download runs
        string? before = other.SelectedPath;
        _pretend.End.SetResult(AiResult<string>.Ok("D:/m"));
        await Eventually.TrueAsync(() => small.IsDone);
        Assert.Equal(("Downloaded", before), (small.Status, other.SelectedPath)); // it is not chosen by itself
        Assert.Equal(["q"], _pretend.Asked);
    }

    [Fact]
    public async Task Cancel_StopsTheDownload_AndAFailureSaysWhy()
    {
        ChatModelDownload download = (await Downloads().ReadAsync()).Models[0];
        download.ActionCommand.Execute(null);
        await Eventually.TrueAsync(() => _pretend.Asked.Count == 1);
        download.ActionCommand.Execute(null);
        await Eventually.TrueAsync(() => !download.IsRunning);
        Assert.Equal(("Cancelled", "Download"), (download.Status, download.ActionLabel));

        _pretend.End.SetResult(AiResult<string>.Fail("The disk is full."));
        download.ActionCommand.Execute(null);
        await Eventually.TrueAsync(() => !download.IsRunning && _pretend.Asked.Count == 2);
        Assert.Equal("The disk is full.", download.Status);
    }

    [Fact]
    public async Task AnyOtherModel_GoesToTheFetcher_AndAFolderIsLinked()
    {
        ChatModelChoiceViewModel choice = Choice(Downloads());
        await choice.OpenAsync();
        await choice.ToggleMoreAsync();
        var other = (ChatModelOtherRow)choice.Rows[^1];
        await choice.GetOtherAsync(); // no name yet
        Assert.Empty(_pretend.Asked);

        other.Name = " owner/name/file.gguf ";
        Task getting = choice.GetOtherAsync();
        await Eventually.TrueAsync(() => choice.Rows.OfType<ChatModelGetRow>().Any(r => r.Download.Title == "owner/name/file.gguf"));
        Assert.Same(other, choice.Rows[^1]);
        _pretend.End.SetResult(AiResult<string>.Ok("D:/m"));
        await getting;
        Assert.Equal(["fetch owner/name/file.gguf"], _pretend.Asked);

        await choice.LinkFolderAsync(); // no folder picked
        _picked = @"D:\some\merged";
        await choice.LinkFolderAsync();
        Assert.Equal(@"link D:\some\merged", _pretend.Asked[^1]);
        Assert.Equal(2, _pretend.Asked.Count);
    }

    [Fact]
    public void TheOpenList_WorksWithMouseAndKeyboard_StaysInItsCard_AndDoesNotStopTheWindow() => ElementScreen.OnHiddenDesktop(async () =>
    {
        _pretend.Many = true;
        await OnCardAsync("Light", rtl: false, async (card, chrome, list) =>
        {
            list.IsDropDownOpen = true;
            await HiddenDesktop.SettleAsync();
            var drop = (FrameworkElement)((Popup)list.Template.FindName("PART_Popup", list)).Child;
            ComboBoxItem Row<T>() => SmallCard.In<ComboBoxItem>(drop).First(i => i.Content is T);

            Row<ChatModelMoreRow>().RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = Mouse.PreviewMouseUpEvent });
            await Eventually.TrueAsync(() => card.ModelChoice.Rows.OfType<ChatModelGetRow>().Any());
            await HiddenDesktop.SettleAsync();
            Assert.True(list.IsDropDownOpen);
            Point start = list.TranslatePoint(default, chrome);
            Assert.True(start.X + drop.ActualWidth <= chrome.ActualWidth, $"{start.X} + {drop.ActualWidth} in {chrome.ActualWidth}");
            Assert.True(drop.ActualHeight <= chrome.ActualHeight, $"{drop.ActualHeight} in {chrome.ActualHeight}");

            // Enter on a model that is not here downloads it; it does not choose it.
            ComboBoxItem get = Row<ChatModelGetRow>();
            get.Focus();
            Press(get, Key.Enter);
            await Eventually.TrueAsync(() => _pretend.Asked.Count == 1);
            Assert.True(list.IsDropDownOpen);
            Assert.Null(card.ModelChoice.SelectedPath);
            Assert.Same(card.ModelChoice.Options[0], list.SelectedItem);
            Press(get, Key.Enter); // and again cancels it
            await Eventually.TrueAsync(() => !((ChatModelGetRow)get.Content).Download.IsRunning);

            // Enter on the last row goes to its box, and Enter there downloads the name.
            ComboBoxItem other = Row<ChatModelOtherRow>();
            other.Focus();
            Press(other, Key.Enter);
            TextBox name = SmallCard.In<TextBox>(other).Single();
            Assert.True(name.IsKeyboardFocused);
            Assert.True(list.IsDropDownOpen);
            name.Text = "owner/name";
            Press(name, Key.Enter);
            await Eventually.TrueAsync(() => _pretend.Asked.Contains("fetch owner/name"));

            Press(Row<ChatModelMoreRow>(), Key.Enter); // closes the part
            Assert.DoesNotContain(card.ModelChoice.Rows, r => r is ChatModelGetRow);
            TimeSpan longest = await UiPause.LongestAsync(async () =>
            {
                Press(Row<ChatModelMoreRow>(), Key.Enter);
                await Eventually.TrueAsync(() => card.ModelChoice.Rows.Count > 40);
                await HiddenDesktop.SettleAsync();
            });
            output.WriteLine($"40 models to get, opened: longest pause {longest.TotalMilliseconds:F0} ms");
            Assert.True(longest < UiPause.Allowed, $"{longest.TotalMilliseconds} ms");
            list.IsDropDownOpen = false;
            await Eventually.TrueAsync(() => card.ModelChoice.Rows.SequenceEqual(card.ModelChoice.Options)); // after the list has faded
        });
    });

    [Theory]
    [InlineData("Light", false)]
    [InlineData("Dark", false)]
    [InlineData("Light", true)]
    public void Pictures(string theme, bool rtl) => ElementScreen.OnHiddenDesktop(async () =>
    {
        _pretend.Many = true;
        await OnCardAsync(theme, rtl, async (card, chrome, list) =>
        {
            string name = $"get-more-{(rtl ? "Arabic" : theme)}";
            list.IsDropDownOpen = true;
            await Eventually.TrueAsync(() => card.ModelChoice.Options[^1].Note.Contains("fits this computer", StringComparison.Ordinal));
            await HiddenDesktop.SettleAsync();
            var drop = (FrameworkElement)((Popup)list.Template.FindName("PART_Popup", list)).Child;
            await Task.Delay(300);
            Draw(chrome, list, drop, name + "-closed");
            await card.ModelChoice.ToggleMoreAsync();
            ChatModelDownload running = card.ModelChoice.Rows.OfType<ChatModelGetRow>().Skip(1).First().Download;
            running.ActionCommand.Execute(null);
            await Eventually.TrueAsync(() => _pretend.Progress is not null);
            _pretend.Progress!.Report(new ModelDownloadProgress("q", 180L << 20, 508L << 20, null));
            await Eventually.TrueAsync(() => running.Percent > 0);
            await HiddenDesktop.SettleAsync();
            SmallCard.In<ScrollViewer>(drop).First().ScrollToEnd();
            await HiddenDesktop.SettleAsync();
            SmallCard.In<ComboBoxItem>(drop).First(i => i.Content is ChatModelMoreRow).BringIntoView();
            await HiddenDesktop.SettleAsync();
            Draw(chrome, list, drop, name + "-downloading");
            SmallCard.In<ScrollViewer>(drop).First().ScrollToEnd();
            await HiddenDesktop.SettleAsync();
            Draw(chrome, list, drop, name + "-end");
            running.ActionCommand.Execute(null);
            list.IsDropDownOpen = false;
        });
    });

    private static void Press(UIElement target, Key key) =>
        target.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(target)!, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent });

    private async Task OnCardAsync(string theme, bool rtl, Func<ChatElementViewModel, ElementChrome, ComboBox, Task> test)
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync(appServices: h => new DictionaryServiceProvider(h.Services)
            .Add<IDateTimeProvider>(h.Clock).Add(new ChatModelListing(new ChatModelChoiceTests.Installed(ChatModelChoiceTests.Small, Trained), downloads: Downloads())));
        Board pad = await h.CreatePadAsync("Pad");
        CanvasItem item = CanvasItem.Create(pad.Id, CanvasItemType.Chat, rtl ? "محادثة" : "Chat", CanvasRect.Create(0, 0, 420, 520), StorageMode.Inline, h.Clock.UtcNow, textContent: new ChatElementCore().Save());
        await h.Items.SaveAsync(item);
        await h.Main.InitializeAsync();
        await h.Main.OpenPadAsync(pad.Id);
        var card = (ChatElementViewModel)h.Board.Items.Single();
        card.ToggleAgentCommand.Execute(null);
        (Window window, ElementChrome chrome) = await SmallCard.ShowAsync(card, theme);
        chrome.FlowDirection = rtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        AgenticModelTests.Dress(chrome, window.Resources);
        await Eventually.TrueAsync(() => card.ModelChoice.Options.Count == 3);
        ComboBox list = SmallCard.In<ComboBox>(SmallCard.In<ChatModelChoice>(chrome).Single()).Single();
        await test(card, chrome, list);
        window.Close();
    }

    // The list is a window of its own, so it is drawn on the picture of the card where it opens.
    private static void Draw(ElementChrome chrome, ComboBox list, FrameworkElement drop, string name)
    {
        Point at = chrome.PointFromScreen(drop.PointToScreen(default));
        bool rtl = chrome.FlowDirection == FlowDirection.RightToLeft;
        double left = rtl ? chrome.ActualWidth - at.X - drop.ActualWidth : at.X;
        var both = new Canvas { Width = chrome.ActualWidth + 40, Height = Math.Max(chrome.ActualHeight, at.Y + drop.ActualHeight) + 40, Background = (Brush)chrome.FindResource("CanvasBackgroundBrush") };
        void Put(FrameworkElement what, double x, double y, bool mirror = false)
        {
            var picture = new Border { Width = what.ActualWidth, Height = what.ActualHeight, Background = new VisualBrush(what) { Stretch = Stretch.None } };
            picture.RenderTransformOrigin = new Point(0.5, 0.5);
            picture.RenderTransform = new ScaleTransform(mirror ? -1 : 1, 1);
            Canvas.SetLeft(picture, 20 + x);
            Canvas.SetTop(picture, 20 + y);
            both.Children.Add(picture);
        }

        Put(chrome, 0, 0);
        Put(drop, left, at.Y, rtl);
        both.Measure(new Size(both.Width, both.Height));
        both.Arrange(new Rect(0, 0, both.Width, both.Height));
        CardPictures.Save(both, name, scale: 1.5);
    }

    /// <summary>Two (or very many) models to get, whose downloads end when the test says so.</summary>
    private sealed class PretendDownloads : IIdrakModelCatalogPort
    {
        public PretendDownloads()
        {
            Setup = DispatchProxy.Create<IAiModelSetupPort, SetupProxy>();
            ((SetupProxy)(object)Setup).Owner = this;
        }

        public IAiModelSetupPort Setup { get; }

        public bool Many { get; set; }

        public List<string> Asked { get; } = [];

        public IProgress<ModelDownloadProgress>? Progress { get; private set; }

        public TaskCompletionSource<AiResult<string>> End { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<AiResult<IReadOnlyList<string>>> ListLocalModelsAsync(CancellationToken ct = default) => throw new NotSupportedException();

        public Task<AiResult<string>> FetchModelAsync(string modelIdOrRepo, CancellationToken ct = default, IProgress<ModelDownloadProgress>? progress = null) =>
            DownloadAsync($"fetch {modelIdOrRepo}", progress, ct);

        public Task<AiResult<string>> DownloadAsync(string what, IProgress<ModelDownloadProgress>? progress, CancellationToken ct)
        {
            Progress = progress;
            Asked.Add(what);
            return End.Task.WaitAsync(ct);
        }

        public IReadOnlyList<RecommendedModelInfo> Offered() => Many
            ? [.. Maswadda.Ai.Idrak.RecommendedModels.MoreChat.Select(m => Info(m.Key, m.DisplayName, m.ApproxDownloadBytes, m.InstalledName!) with { Purpose = m.Purpose, License = m.License })]
            : [Info("q", "Qwen3-0.6B", 396_705_472, "Qwen3-0.6B-Q4_K_M"), Info("big", "Qwen3-235B-A22B 2507, full", 470_211_089_152, "Qwen/Qwen3-235B-A22B-Instruct-2507")];

        private static RecommendedModelInfo Info(string key, string name, long bytes, string installed) =>
            new(key, AiModelSlot.Chat, name, "Hugging Face", "https://huggingface.co", bytes, 1, "Apache-2.0", "Fast chats", false, null, MachineFitVerdict.Unknown, true, null, installed);
    }

    public class SetupProxy : DispatchProxy
    {
        internal object Owner { get; set; } = null!;

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            var owner = (PretendDownloads)Owner;
            switch (method!.Name)
            {
                case nameof(IAiModelSetupPort.GetMoreChatModels):
                    return owner.Offered();
                case nameof(IAiModelSetupPort.GetMachineProfile):
                    return new MachineProfileInfo(8, 32L << 30, 16L << 30, "CPU", 4, [new DetectedComputeDevice("cuda:0", "cuda", "CUDA", "Card A", 8L << 30, true)]);
                case nameof(IAiModelSetupPort.DownloadAsync):
                    return owner.DownloadAsync((string)args![0]!, (IProgress<ModelDownloadProgress>?)args[1], (CancellationToken)args[2]!);
                case nameof(IAiModelSetupPort.LinkFolderAsync):
                    owner.Asked.Add($"link {args![0]}");
                    return Task.FromResult(AiResult<string>.Ok("linked"));
                default:
                    throw new NotSupportedException(method.Name);
            }
        }
    }
}
