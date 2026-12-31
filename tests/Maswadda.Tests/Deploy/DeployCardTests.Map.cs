using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Maswadda.App.Actions;
using Maswadda.App.Elements;
using Maswadda.Application.Deploy;
using Maswadda.Tests.Elements;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.Deploy;

/// <summary>The map: the websites with the card's apps in them, and moving an app by dragging it.</summary>
public sealed partial class DeployCardTests
{
    [Fact]
    public async Task TheMap_ShowsWebsites_Pools_AndApps_AndWhatIsNowhere()
    {
        DeployElementViewModel card = await MapAsync();
        DeployMap map = card.Map!;
        Assert.Equal((true, false, true), (card.ShowsMap, card.ShowsApps, card.ShowsTop));
        Assert.Equal(["Default Web Site :80: tools[Files /files, Search /search] Shop[Shop /shop] Shop API[Shop API /shop/api  Failed to start]", "portal :8091: tools[Portal /]"], Drawn(map));
        Assert.Equal(("Not in IIS yet", "Billing drag it onto a website"), (map.HomelessText, string.Join(", ", map.Homeless.OfType<DeployMapApp>().Select(a => $"{a.Name} {a.Path}"))));

        // The same pool has the same color in both websites; one app's own pool has none.
        DeployMapPool[] pools = [.. map.Sites.OfType<DeployMapSite>().SelectMany(s => s.Pools.OfType<DeployMapPool>())];
        Assert.Single(pools.Where(p => p.Name == "tools").Select(p => p.Color).Distinct(), c => c is not null);
        Assert.All(pools.Where(p => p.Name != "tools"), p => Assert.Null(p.Color));

        // The websites of others are one click away.
        Assert.Equal("1 more website", map.OthersText);
        await RunAsync(map.OthersCommand);
        Assert.Equal(["Default Web Site", "portal", "legacy"], map.Sites.OfType<DeployMapSite>().Select(s => s.Name));
        Assert.Equal("2 apps", map.Sites.OfType<DeployMapSite>().Last().OthersText);
        await RunAsync(map.OthersCommand);

        // It follows what happens, and what stays is the same object.
        DeployMapSite first = map.Sites.OfType<DeployMapSite>().First();
        await RunAsync(card.Rows.Single(r => r.Name == "Files").ToggleCommand);
        await Eventually.TrueAsync(() => AppOf(map, "Files").Path == "/files  Stopped");
        Assert.Same(first, map.Sites[0]);
    }

    [Fact]
    public async Task OnTheMap_AClickOpensTheApp_AndIisGoesBackToTheMap()
    {
        DeployElementViewModel card = await MapAsync();
        AppOf(card.Map!, "Search").OpenCommand.Execute(null);
        Assert.Equal((null, true, true), (card.Map, card.ShowsApps, card.Rows.Single(r => r.Name == "Search").IsOpen));

        await RunAsync(card.ShowMapCommand);
        IReadOnlyList<ActionDescriptor> menu = AppOf(card.Map!, "Search").BuildMenu();
        menu.Single(a => a.Id == "map.iis").Command!.Execute(null);
        Assert.True(card.ShowsIis);
        await RunAsync(card.ShowAppsCommand); // "Back"
        Assert.True(card.ShowsMap);
        await RunAsync(card.ShowAppsCommand);
        Assert.True(card.ShowsApps);
        await RunAsync(card.ShowIisCommand);
        await RunAsync(card.ShowAppsCommand);
        Assert.True(card.ShowsApps);
    }

    [Fact]
    public async Task AnAppDraggedToAnotherWebsite_AsksWithThatPlace_AndThenMoves()
    {
        DeployElementViewModel card = await MapAsync();
        DeployMap map = card.Map!;
        DeployMapApp shop = AppOf(map, "Shop");
        Assert.True(map.Start(shop));
        Assert.Equal((true, 3), (shop.IsLeaving, map.Sites.Count)); // every website is a place
        DeployMapSite portal = map.Sites.OfType<DeployMapSite>().Single(s => s.Name == "portal"), own = (DeployMapSite)map.Sites[0];
        Assert.False(map.Over(own, null));
        Assert.Null(own.Hint);
        Assert.True(map.Over(portal, null));
        Assert.Equal("Shop moves here", portal.Hint);
        DeployMapPool tools = portal.Pools.OfType<DeployMapPool>().Single();
        Assert.True(map.Over(portal, tools));
        Assert.Equal((null, "Shop moves here, into this pool"), (portal.Hint, tools.Hint));

        // Let go beside every website: nothing is asked, and the map is as before.
        map.End(isMoved: false);
        Assert.Equal((false, 2, null, 0), (shop.IsLeaving, map.Sites.Count, tools.Hint, _windows.Places.Count));

        // The window begins with the place, and no is no.
        _windows.Place = null;
        await map.DropAsync(shop, "portal", "tools");
        Assert.Equal(("portal", "/shop", "tools", true), _windows.Places.Single() is var asked ? (asked.OtherSite, asked.Path, asked.Pool, asked.IsOtherSite) : default);
        Assert.Empty(_iis.Taken());
        _windows.Place = _ => { };
        await map.DropAsync(shop, "portal", "tools");
        Assert.Contains("deploy Shop portal/shop", _iis.Taken());
        await Eventually.TrueAsync(() => Drawn(map)[1] == "portal :8091: tools[Portal /, Shop /shop]");
        Assert.True(card.ShowsMap);
    }

    [Fact]
    public async Task AnAppDraggedToAnotherPool_IsAskedAbout_AndItsFilesStay()
    {
        DeployElementViewModel card = await MapAsync();
        DeployMap map = card.Map!;
        DeployMapApp shop = AppOf(map, "Shop");
        Assert.True(map.Start(shop));
        DeployMapSite site = (DeployMapSite)map.Sites[0];
        DeployMapPool tools = site.Pools.OfType<DeployMapPool>().Single(p => p.Name == "tools");
        Assert.True(map.Over(site, tools));
        Assert.Equal("Shop goes into this pool", tools.Hint);
        Assert.False(map.Over(site, site.Pools.OfType<DeployMapPool>().Single(p => p.Name == "Shop")));
        map.End(isMoved: true);

        _dialogs.Accept = false;
        await map.DropAsync(shop, site.Name, "tools");
        Assert.Contains("Put Shop into the pool “tools”?", _dialogs.Asked.Last(), StringComparison.Ordinal);
        Assert.Empty(_iis.Taken());
        _dialogs.Accept = true;
        await map.DropAsync(shop, site.Name, "tools");
        Assert.Equal(["pool of Default Web Site/shop tools"], _iis.Taken());
        await Eventually.TrueAsync(() => Drawn(map)[0].StartsWith("Default Web Site :80: tools[Files /files, Search /search, Shop /shop]", StringComparison.Ordinal));
        Assert.Empty(_windows.Places);
    }

    [Fact]
    public async Task ANewAppDraggedOntoAWebsite_GetsItsPlace_AndNothingIsDeployed_AlsoFromTheMenu()
    {
        DeployElementViewModel card = await MapAsync();
        DeployMap map = card.Map!;
        await map.DropAsync(AppOf(map, "Billing"), "portal", null);
        Assert.Equal((true, "/Billing"), (_windows.Places.Single().IsChoice, _windows.Places.Single().Path));
        Assert.Equal("goes to portal/Billing", AppOf(map, "Billing").Path);
        Assert.Empty(_iis.Taken());

        // The keyboard has the same in the menu.
        ActionDescriptor move = AppOf(map, "Shop").BuildMenu().Single(a => a.Id == "map.move");
        Assert.Equal([("Default Web Site", false), ("legacy", true), ("portal", true), ("A Website of Its Own…", true)], move.ResolveChildren().Select(c => (c.Label, c.IsEnabled)));
        _windows.Place = null;
        await RunAsync(move.ResolveChildren().Last().Command!);
        Assert.Equal(("Move Shop", true), (_windows.Places.Last().Title, _windows.Places.Last().IsOwnSite));

        // What is worked on stays where it is, and says why.
        _publisher.Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task publish = RunAsync(card.Rows.Single(r => r.Name == "Files").PublishCommand);
        await Eventually.TrueAsync(() => card.Rows.Any(r => r.IsBusy));
        Assert.True(map.Start(AppOf(map, "Files")));
        DeployMapSite portal = map.Sites.OfType<DeployMapSite>().Single(s => s.Name == "portal");
        Assert.False(map.Over(portal, null));
        Assert.Equal("It is being published", portal.Hint);
        map.End(isMoved: false);
        _publisher.Gate.SetResult();
        await publish;
    }

    [Fact]
    public async Task WithoutIis_TheMapSaysWhatItNeeds()
    {
        DeployElementViewModel card = await AddAsync(Project("shop"));
        await RunAsync(card.ShowMapCommand);
        Assert.True(card.ShowsMap);
        Assert.Equal((0, "The map shows the websites once the card is connected to IIS.", null), (card.Map!.Sites.Count, card.Map.EmptyText, card.Map.OthersText));
        await RunAsync(card.ConnectCommand);
        await Eventually.TrueAsync(() => card.Map!.HomelessText is not null);
        Assert.Equal(string.Empty, card.Map!.EmptyText);

        // A card that gets empty shows how to begin.
        await RunAsync(card.Rows[0].RemoveCommand);
        Assert.Equal((false, true), (card.ShowsMap, card.ShowsHint));
    }

    [Fact]
    public void ManyAppsOnTheMap_NeverStopTheWindow() => HiddenDesktop.Run(async () =>
    {
        DeployElementViewModel card = await AddAsync([.. Enumerable.Range(0, 200).Select(i => Project($"App {i:000}"))]);
        for (int i = 0; i < 200; i++)
        {
            DeployProject project = card.Rows[i].Project;
            string site = i % 5 == 0 ? IisPlaces.DefaultSite : $"site{i % 40:00}";
            var app = new IisApplication($"/app{i}", $"pool{i % 60}", @"C:\Deployed", true);
            int at = _iis.Sites.FindIndex(s => s.Name == site);
            if (at < 0)
            {
                _iis.Sites.Add(new(site, IisRunState.Started, [new("http", "*", 9000 + i, "")], [app], true));
            }
            else
            {
                _iis.Sites[at] = _iis.Sites[at] with { Applications = [.. _iis.Sites[at].Applications, app] };
            }

            _iis.Install(Installed(project, project.Versions[0], new(site, app.Path, 80, "", app.Pool)), new(DeployState.Running, null, project.Versions[0].Id, new Uri($"http://localhost/app{i}")));
        }

        card.UpdateSizeFromResize(900, 700, _h.Clock.UtcNow);
        (Window window, _) = await SmallCard.ShowAsync(card, "Light");
        await RunAsync(card.ConnectCommand);
        await HiddenDesktop.SettleAsync();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        TimeSpan opening = await UiPause.LongestAsync(async () =>
        {
            await RunAsync(card.ShowMapCommand);
            await Eventually.TrueAsync(() => card.Map!.Sites.OfType<DeployMapSite>().Sum(s => s.Pools.OfType<DeployMapPool>().Sum(p => p.Apps.Count)) == 200);
            await HiddenDesktop.SettleAsync();
        });
        output.WriteLine($"All apps are on the map after {watch.ElapsedMilliseconds} ms");
        TimeSpan looking = await UiPause.LongestAsync(async () =>
        {
            for (int i = 0; i < 3; i++)
            {
                await RunAsync(card.RefreshCommand);
            }

            await HiddenDesktop.SettleAsync();
        });
        TimeSpan dragging = await UiPause.LongestAsync(async () =>
        {
            DeployMap map = card.Map!;
            DeployMapSite[] sites = [.. map.Sites.OfType<DeployMapSite>()];
            Assert.True(map.Start(sites[0].Pools.OfType<DeployMapPool>().First().Apps.OfType<DeployMapApp>().First()));
            foreach (DeployMapSite site in sites)
            {
                map.Over(site, null);
            }

            await HiddenDesktop.SettleAsync();
            map.End(isMoved: false);
            await HiddenDesktop.SettleAsync();
        });
        window.Close();
        output.WriteLine($"Longest pause of the map with 200 apps: opening {opening.TotalMilliseconds:F0} ms, three looks {looking.TotalMilliseconds:F0} ms, dragging {dragging.TotalMilliseconds:F0} ms");
        Assert.All([opening, looking, dragging], p => Assert.InRange(p, TimeSpan.Zero, UiPause.Allowed));
    });

    [Fact]
    public void TheMapOnScreen_FindsThePlaceUnderTheMouse_AndTheKeyboardGoesToTheApp() => HiddenDesktop.Run(async () =>
    {
        DeployElementViewModel card = await MapAsync();
        (Window window, _) = await SmallCard.ShowAsync(card, "Light");
        await HiddenDesktop.SettleAsync();
        DeployMapTile[] tiles = [.. SmallCard.In<DeployMapTile>(window)];
        Assert.Equal(["Billing", "Files", "Search", "Shop", "Shop API", "Portal"], tiles.Select(t => ((DeployMapApp)t.DataContext).Name));
        Assert.All(tiles, t => Assert.StartsWith(((DeployMapApp)t.DataContext).Name, AutomationProperties.GetName(t), StringComparison.Ordinal));

        // As Windows tells it while the mouse is held.
        DeployMap map = card.Map!;
        DeployMapApp shop = AppOf(map, "Shop");
        Assert.True(map.Start(shop));
        await HiddenDesktop.SettleAsync();
        DeployMapTile portal = SmallCard.In<DeployMapTile>(window).Single(t => ((DeployMapApp)t.DataContext).Name == "Portal"), files = SmallCard.In<DeployMapTile>(window).Single(t => ((DeployMapApp)t.DataContext).Name == "Files");
        Assert.Equal(DragDropEffects.Move, Drag(portal, DragDrop.DragOverEvent, shop));
        Assert.Equal("Shop moves here, into this pool", ((DeployMapSite)map.Sites[1]).Pools.OfType<DeployMapPool>().Single().Hint);
        Assert.Equal(DragDropEffects.Move, Drag(files, DragDrop.DragOverEvent, shop));
        Assert.Equal(DragDropEffects.None, Drag(SmallCard.In<ScrollViewer>(window).Single(v => v.DataContext == map), DragDrop.DragOverEvent, shop));
        Assert.Equal(DragDropEffects.Move, Drag(portal, DragDrop.DropEvent, shop));
        map.End(isMoved: true);
        await Eventually.TrueAsync(() => Drawn(map)[1] == "portal :8091: tools[Portal /, Shop /shop]");
        Assert.Equal(("portal", "/shop", "tools"), _windows.Places.Single() is var asked ? (asked.OtherSite, asked.Path, asked.Pool) : default);
        await Eventually.TrueAsync(() => card.Rows.All(r => !r.IsBusy));
        await HiddenDesktop.SettleAsync();

        DeployMapTile search = SmallCard.In<DeployMapTile>(window).Single(t => ((DeployMapApp)t.DataContext).Name == "Search");
        search.Focus();
        search.Command.Execute(null);
        await HiddenDesktop.SettleAsync();
        Assert.True(card.ShowsApps);

        // The line in IIS is found although the list is only drawn then.
        await RunAsync(card.ShowMapCommand);
        await HiddenDesktop.SettleAsync();
        AppOf(card.Map!, "Shop").BuildMenu().Single(a => a.Id == "map.iis").Command!.Execute(null);
        await HiddenDesktop.SettleAsync();
        await Eventually.TrueAsync(() => SmallCard.In<ListBox>(window).Any(l => l.SelectedItem is DeployIisRow { Name: "/shop" }));
        window.Close();

        static DragDropEffects Drag(FrameworkElement on, RoutedEvent what, DeployMapApp app)
        {
            var e = (DragEventArgs)typeof(DragEventArgs).GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic).Single()
                .Invoke([new DataObject("Maswadda.DeployMapApp", app), DragDropKeyStates.LeftMouseButton, DragDropEffects.Move, on, new Point(5, 5)]);
            (e.RoutedEvent, e.Effects) = (what, DragDropEffects.None);
            on.RaiseEvent(e);
            return e.Effects;
        }
    });

    [Fact]
    public void PicturesOfTheMap() => HiddenDesktop.Run(async () =>
    {
        foreach (string theme in new[] { "Dark", "Light" })
        {
            _iis.Reset();
            DeployElementViewModel card = await MapAsync();
            foreach ((double width, double height) in new[] { (300.0, 900.0), (420, 620), (480, 560), (900, 420) })
            {
                await SaveAsync("map", width, height);
            }

            DeployMap map = card.Map!;
            Assert.True(map.Start(AppOf(map, "Shop")));
            DeployMapSite portal = map.Sites.OfType<DeployMapSite>().Single(s => s.Name == "portal");
            map.Over(portal, null);
            await SaveAsync("map-drag-site", 480, 620);
            map.Over(portal, portal.Pools.OfType<DeployMapPool>().Single());
            await SaveAsync("map-drag-pool", 480, 620);
            map.End(isMoved: false);
            card.Direction = FlowDirection.RightToLeft;
            await SaveAsync("map-arabic", 480, 560);
            card.Direction = FlowDirection.LeftToRight;
            await RemoveCardsAsync();

            async Task SaveAsync(string name, double width, double height)
            {
                card.Title = card.Direction == FlowDirection.RightToLeft ? "خادم الشركة" : "Company server";
                card.UpdateSizeFromResize(width, height, _h.Clock.UtcNow);
                (Window window, _) = await SmallCard.ShowAsync(card, theme);
                (window.Width, window.Height) = (card.Width + 60, card.Height + 90);
                window.Background = (Brush)window.FindResource("CanvasBackgroundBrush");
                await HiddenDesktop.SettleAsync();
                await Task.Delay(200);
                CardPictures.Save((FrameworkElement)VisualTreeHelper.GetChild(window, 0), $"{name}-{width}-{theme}", 1.5);
                window.Close();
            }
        }
    });

    private static DeployMapApp AppOf(DeployMap map, string name) =>
        map.Homeless.OfType<DeployMapApp>().Concat(map.Sites.OfType<DeployMapSite>().SelectMany(s => s.Pools.OfType<DeployMapPool>()).SelectMany(p => p.Apps.OfType<DeployMapApp>())).Single(a => a.Name == name);

    private static string[] Drawn(DeployMap map) =>
        [.. map.Sites.OfType<DeployMapSite>().Select(s => $"{s.Name} {s.Address}: {string.Join(' ', s.Pools.OfType<DeployMapPool>().Select(p => $"{p.Name}[{string.Join(", ", p.Apps.OfType<DeployMapApp>().Select(a => $"{a.Name} {a.Path}"))}]"))}")];

    /// <summary>Six apps in two websites, one of them red, and a website of others.</summary>
    private async Task<DeployElementViewModel> MapAsync()
    {
        (string Name, string Site, string Path, string Pool)[] apps = [("Shop", IisPlaces.DefaultSite, "/shop", "Shop"), ("Files", IisPlaces.DefaultSite, "/files", "tools"), ("Shop API", IisPlaces.DefaultSite, "/shop/api", "Shop API"), ("Search", IisPlaces.DefaultSite, "/search", "tools"), ("Portal", "portal", "/", "tools"), ("Billing", "", "", "")];
        DeployElementViewModel card = await AddAsync([.. apps.Select(a => Project(a.Name, source: Source(a.Name.Replace(" ", "-", StringComparison.Ordinal))) with { Target = a.Site.Length == 0 ? null : new DeployTarget(a.Site, a.Path, a.Path == "/" ? 8091 : 80, "", a.Pool) })]);
        if (_iis.Sites.All(s => s.Name != "legacy"))
        {
            _iis.Sites.Add(new("legacy", IisRunState.Started, [new("http", "*", 80, "intranet.local")], [new("/", "DefaultAppPool", @"D:\legacy", false), new("/a", "DefaultAppPool", @"D:\legacy\a", false), new("/b", "DefaultAppPool", @"D:\legacy\b", false)], false));
        }

        await RunAsync(card.ConnectCommand);
        foreach (DeployRow row in card.Rows.Where(r => r.Name != "Billing").ToList())
        {
            await WhenItCanAsync(row.DeployCommand);
        }

        DeployRow api = card.Rows.Single(r => r.Name == "Shop API");
        _iis.Set(api.Project.Id, new(DeployState.FailedToStart, "The account of the application pool can't log on: its password has expired.", api.Live, new Uri("http://localhost/shop/api")));
        await RunAsync(card.RefreshCommand);
        await Eventually.TrueAsync(() => card.Rows.All(r => r.WhyNotRemoved is null));
        _iis.Taken();
        _windows.Places.Clear();
        await RunAsync(card.ShowMapCommand);
        return card;
    }
}
