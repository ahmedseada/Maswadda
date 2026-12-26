using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Xunit;

namespace Maswadda.Tests.Elements;

/// <summary>Real pages of a small site on this computer, in Link cards of a window outside every screen.</summary>
[Collection(LinkLiveCollection.Name)]
public sealed class LinkLiveTests
{
    private const string Reader = """{"linkView":"reader"}""";

    private static readonly Rect Place = new(10, 10, 520, 480);

    /// <summary>Without the browser runtime there is nothing to test here.</summary>
    private static bool HasBrowser
    {
        get
        {
            try
            {
                return CoreWebView2Environment.GetAvailableBrowserVersionString() is { Length: > 0 };
            }
            catch (WebView2RuntimeNotFoundException)
            {
                return false;
            }
        }
    }

    [Fact]
    public void ThePage_IsShown_AndItsTextAndPictureAreKept() => Run(async site =>
    {
        await using LinkPad pad = await LinkPad.OpenAsync("Dark", new Size(900, 600), (site.Root + "script", Place, null));
        LinkElementViewModel link = pad.Links[0];

        await LinkPad.UntilAsync(() => pad.Browser(0).IsShown, "The page was not shown.");
        await LinkPad.UntilAsync(() => link.ReaderText is not null && pad.Browser(0).HasPicture, "Nothing of the page was kept.");

        // Its scripts made the text, which a download alone would not have.
        Assert.Contains("# Made here", link.ReaderText, StringComparison.Ordinal);
        Assert.Equal("Built by script", link.Title);
        Assert.True(link.ShowsPage);

        await link.SetViewAsync(LinkView.Reader);
        await LinkPad.UntilAsync(() => pad.Live == 0, "The page stayed although the reader is shown.");
        Assert.True(link.ShowsReader);
        Assert.DoesNotContain("script", site.Asked.Skip(1)); // read from what was kept
    });

    [Fact]
    public void ASlowPage_ShowsThatItLoads_ThenThePage() => Run(async site =>
    {
        await using LinkPad pad = await LinkPad.OpenAsync("Dark", new Size(900, 600), (site.Root + "slow", Place, null));

        await LinkPad.UntilAsync(() => site.Asked.Contains("slow"), "The page was not asked for.");
        Assert.False(pad.Browser(0).IsShown);
        Assert.True(LinkPad.Find<App.Controls.Skeleton>(pad.Browser(0))!.IsLoading);
        await LinkPad.UntilAsync(() => pad.Browser(0).IsShown, "The page was not shown.");
    });

    [Fact]
    public void APageThatFails_GivesWayToItsKeptText_ElseToTheSummary() => Run(async site =>
    {
        await using LinkPad pad = await LinkPad.OpenAsync("Dark", new Size(1200, 600), (site.Root + "missing", Place, null), (site.Root + "article", new Rect(550, 10, 520, 480), Reader));
        LinkElementViewModel missing = pad.Links[0], kept = pad.Links[1];

        await LinkPad.UntilAsync(() => missing.HasPageProblem, "The card did not say what is wrong.");
        Assert.True(missing.ShowsSummary);
        Assert.Equal(LinkView.Page, missing.View); // still the user's choice
        Assert.Equal("The site has no page at this address now.", missing.PageProblem);

        await kept.RefreshPreviewAsync();
        Assert.NotNull(kept.ReaderText);
        site.Pages.TryRemove("article", out _);
        await kept.SetViewAsync(LinkView.Page);
        await LinkPad.UntilAsync(() => kept.HasPageProblem, "The card did not say what is wrong.");
        Assert.True(kept.ShowsReader);
    });

    [Fact]
    public void APage_OpensNoWindows_TakesNoFiles_AndGetsNoPermission() => Run(async site =>
    {
        List<Uri> opened = [];
        Action<Uri> before = CardWebView.OpenOutside;
        CardWebView.OpenOutside = opened.Add;
        try
        {
            await using LinkPad pad = await LinkPad.OpenAsync("Dark", new Size(900, 600), (site.Root + "popups", Place, null), (site.Root + "file.zip", new Rect(10, 500, 520, 300), null));
            CoreWebView2? core = null;
            await LinkPad.UntilAsync(() => pad.Browser(0).IsShown && (core = pad.Browser(0).Core) is not null, "The page was not shown.");

            await LinkPad.UntilAsync(() => core!.DocumentTitle == "refused 1", "The place of this computer was not refused.");
            Assert.True(core!.IsMuted);
            Assert.False(core.Settings.IsWebMessageEnabled);
            Assert.False(core.Settings.AreHostObjectsAllowed);
            Assert.Equal("true", await core.ExecuteScriptAsync("document.getElementById('v').paused"));
            await core.ExecuteScriptAsync("document.getElementById('b').click(); document.getElementById('d').click()"); // a script's click is not the user's
            await LinkPad.UntilAsync(() => pad.Links[1].HasPageProblem, "A file was taken for a page.");

            Assert.StartsWith("This address is a file", pad.Links[1].PageProblem, StringComparison.Ordinal);
            Assert.False(pad.Links[0].HasPageProblem);
            Assert.Empty(opened);

            // After a real press on the page the same button opens the user's browser, still not a window of the page.
            WebView2CompositionControl page = LinkPad.Find<WebView2CompositionControl>(pad.Browser(0))!;
            page.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.PreviewMouseDownEvent });
            await core.ExecuteScriptAsync("document.getElementById('b').click()");
            await LinkPad.UntilAsync(() => opened.Count > 0, "The user's click opened nothing.");
            Assert.Equal(site.Root + "other", Assert.Single(opened).AbsoluteUri);
            Assert.DoesNotContain("ad", site.Asked);
            Assert.DoesNotContain("other", site.Asked);
        }
        finally
        {
            CardWebView.OpenOutside = before;
        }
    });

    [Fact]
    public void ManyCards_ShareAFewPages_AndThoseOffScreenLetGo() => Run(async site =>
    {
        await using LinkPad pad = await LinkPad.OpenAsync("Dark", new Size(1400, 700),
            [.. Enumerable.Range(0, 6).Select(i => (site.Root + "article?" + i, new Rect(10 + (i % 3 * 450), 10 + (i / 3 * 340), 440, 330), (string?)null))]);
        int most = 0;

        await LinkPad.UntilAsync(
            () =>
            {
                most = Math.Max(most, pad.Live);
                return Enumerable.Range(0, 6).All(i => pad.Browser(i).HasPicture);
            },
            "Not every card got a picture of its page.",
            60);
        Assert.Equal(LivePages.Most, most);

        pad.Look(0, 0, 0.2); // too small to read
        await LinkPad.UntilAsync(() => pad.Live == 0, "Pages stayed although none can be read.");
        Assert.All(Enumerable.Range(0, 6), i => Assert.True(pad.Browser(i).HasPicture));

        pad.Look(0, 0, 1);
        await LinkPad.UntilAsync(() => Enumerable.Range(0, 6).Any(i => pad.Browser(i).IsShown), "No page came back.");
        pad.Look(-20_000, 0, 1);
        await LinkPad.UntilAsync(() => pad.Live == 0, "Pages stayed off screen.");
    });

    [Fact]
    public void ABrowserThatIsTakenAgain_BringsNothingOfTheCardBefore() => Run(async site =>
    {
        await using LinkPad pad = await LinkPad.OpenAsync("Dark", new Size(900, 600), (site.Root + "tables", Place, null), (site.Root + "article", new Rect(5_000, 10, 520, 480), null));
        await LinkPad.UntilAsync(() => pad.Browser(0).IsShown, "The first page was not shown.");
        await pad.Links[0].SetViewAsync(LinkView.Summary);
        await LinkPad.UntilAsync(() => pad.Live == 0, "The page stayed.");

        Canvas.SetLeft(pad.Cards.Children[1], 10);
        await LinkPad.UntilAsync(() => pad.Browser(1).IsShown && pad.Links[1].ReaderText is not null, "The second page was not shown.");

        Assert.False(pad.Browser(1).Core!.CanGoBack);
        Assert.StartsWith("# Rivers", pad.Links[1].ReaderText, StringComparison.Ordinal);
        Assert.Null(pad.Links[0].PageProblem);
    });

    [Fact]
    public void Clear_StopsThePage_AndLeavesNothingOfIt_InAnyView() => Run(async site =>
    {
        await using LinkPad pad = await LinkPad.OpenAsync("Dark", new Size(1500, 600),
            (site.Root + "article", Place, null), (site.Root + "slow", new Rect(550, 10, 440, 480), null), (site.Root + "tables", new Rect(1010, 10, 440, 480), Reader));
        LinkElementViewModel shown = pad.Links[0], loading = pad.Links[1], read = pad.Links[2];
        await read.RefreshPreviewAsync();
        await LinkPad.UntilAsync(() => shown.ReaderText is not null && pad.Browser(0).HasPicture && read.ReaderText is not null, "The pages were not shown.");
        await LinkPad.UntilAsync(() => site.Asked.Contains("slow"), "The slow page was not asked for.");
        string text = read.ReaderText!;

        foreach (LinkElementViewModel link in pad.Links)
        {
            // What the board does after its question; this pad has no dialogs.
            typeof(CanvasItemViewModel).GetMethod("ClearContent", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(link, [DateTimeOffset.UtcNow]);
        }

        Assert.Equal(0, pad.Live);
        await Task.Delay(5_000); // longer than the slow page takes
        Assert.Equal(0, pad.Live);
        Assert.False(pad.Browser(0).HasPicture);
        Assert.All(pad.Links, l => Assert.True(l is { Url: "", ReaderText: null, PageProblem: null, Preview: null, IsFetching: false, IsSoundOn: false }));
        Assert.Equal(LinkView.Reader, read.View); // how the card looks is not its content

        // As undo does it: the address comes back, and with it what was kept.
        read.Model.UpdateText(site.Root + "tables", DateTimeOffset.UtcNow);
        read.RefreshFromModel();
        await LinkPad.UntilAsync(() => read.ReaderText == text && read.HasPreview, "The kept text did not come back.");
        shown.Model.UpdateText(site.Root + "article", DateTimeOffset.UtcNow);
        shown.RefreshFromModel();
        await LinkPad.UntilAsync(() => pad.Browser(0).IsShown, "The page did not come back.");
    });

    /// <summary>The bounds are wide, for a busy computer; what was measured is in <see cref="LivePages"/>.</summary>
    [Fact]
    public void TheWindow_NeverWaits_ForManyPages_ASilentServer_OrALongText() => Run(async site =>
    {
        site.Pages["long"] = "<main><h1>Long</h1><table>" + string.Concat(Enumerable.Range(0, 600).Select(i => $"<tr><td>{i}</td><td><a href='/{i}'>link</a></td><td>words</td></tr>")) + "</table></main>";
        string[] pages = ["never", "article", "long", "tables", "arabic", "script", "article?2", "article?3"];
        await using LinkPad pad = await LinkPad.OpenAsync("Dark", new Size(1540, 640), [.. pages.Select((p, i) => (site.Root + p, new Rect(10 + (i % 4 * 380), 10 + (i / 4 * 310), 370, 300), (string?)null))]);
        await LinkPad.UntilAsync(() => pad.Links.All(l => l.Host is not null), "The cards are not there.");

        double starting = await LinkPad.LongestPauseAsync(() => LinkPad.UntilAsync(() => Enumerable.Range(1, 7).All(i => pad.Browser(i).HasPicture), "One silent server held up the others.", 60));
        double reading = await LinkPad.LongestPauseAsync(async () =>
        {
            await pad.Links[2].SetViewAsync(LinkView.Reader);
            await LinkPad.UntilAsync(() => LinkPad.Find<ReaderList>(pad.Cards.Children[2]) is not null && pad.Links[2].ReaderParts.Count > 5, "The text is not there.");
            await Task.Delay(1_000);
        });

        Assert.InRange(starting, 0, 900);
        Assert.InRange(reading, 0, 900);
        Assert.InRange(((ItemsControl)LinkPad.Find<ReaderList>(pad.Cards.Children[2])!).Items.Count, 6, 100);
        Assert.NotNull(LinkPad.Find<VirtualizingStackPanel>(pad.Cards.Children[2]));
        Assert.InRange(LinkPad.Find<VirtualizingStackPanel>(pad.Cards.Children[2])!.Children.Count, 1, 5); // only what is on screen is made
    });

    private static void Run(Func<LinkSite, Task> test)
    {
        if (!HasBrowser)
        {
            return;
        }

        ElementScreen.OnUi(async () =>
        {
            using var site = new LinkSite();
            await test(site);
        });
    }
}

/// <summary>The browser's folder is one for the whole app; while it is set, a Link card of another test would load its page.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class LinkLiveCollection
{
    public const string Name = "Link pages";
}
