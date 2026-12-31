using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Maswadda.App.Elements;
using Maswadda.Application.Deploy;
using Maswadda.Application.Elements;
using Maswadda.Tests.Elements;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.Deploy;

/// <summary>The apps as pipelines: what waits, what is wrong, their order, and the line above them.</summary>
public sealed partial class DeployCardTests
{
    [Fact]
    public async Task WhatWasChangedSinceThePublish_IsCounted_AndMakesTheAppWait()
    {
        string shop = Source("shop"), api = Source("api");
        DeployElementViewModel card = await AddAsync(Project("shop", source: shop), Project("api", source: api), Project("site"), Project("new", versions: 0, source: Source("new")));
        DeployRow row = card.Rows[0];
        await RunAsync(card.RefreshCommand);
        Assert.Equal(("Source", DeployWayState.Quiet), (row.SourceStop.Text, row.PublishWay.State)); // not known, so nothing is said
        Assert.Contains("not known", row.SourceStop.Tip, StringComparison.Ordinal);
        Assert.Equal(("Ready", DeployWayState.Waiting, DeployWayState.Blocked), (card.Rows[3].SourceStop.Text, card.Rows[3].PublishWay.State, card.Rows[3].DeployWay.State));
        Assert.Equal([shop, api], _changes.Asked.Select(a => a.Source).Distinct()); // nothing to look for in what was added published or never published
        Assert.All(_changes.Asked, a => Assert.Equal(row.Newest!.PublishedAt, a.Since));

        _changes.Of[shop] = new(12, ["Cart.cs", "Shop.csproj", "app.css"]);
        _changes.Of[api] = new(0, []);
        await Task.Delay(2100); // a look every now and then, not at every call
        await RunAsync(card.RefreshCommand);
        await Eventually.TrueAsync(() => row.PublishWay.State == DeployWayState.Waiting && card.Rows[1].SourceStop.Text == "No changes");
        Assert.Equal("12 changes", row.SourceStop.Text);
        Assert.Contains($"12 files were saved since the publish of {row.DateOf(row.Newest!)}: Cart.cs, Shop.csproj, app.css…", row.SourceStop.Tip, StringComparison.Ordinal);
        Assert.Equal((true, "Update 2"), (card.HasUpdates, card.UpdateText));

        // A publish takes them away.
        _changes.Of[shop] = new(0, []);
        await RunAsync(row.PublishCommand);
        await Eventually.TrueAsync(() => row.SourceStop.Text == "No changes");
        Assert.Equal(DeployWayState.Quiet, row.PublishWay.State);
    }

    [Fact]
    public async Task ALookForChanges_StopsWithTheCard_AndChangesNothingLater()
    {
        _changes.Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        DeployElementViewModel card = await AddAsync(Project("shop", source: Source("shop")));
        await RunAsync(card.RefreshCommand);
        await Eventually.TrueAsync(() => _changes.Asked.Count == 1);
        await RunAsync(card.RefreshCommand);
        Assert.Single(_changes.Asked); // one look at a time
        DeployRow row = card.Rows[0];
        await RemoveCardsAsync();
        _changes.Of[row.Project.Source] = new(5, ["a"]);
        _changes.Gate.SetResult();
        await Task.Delay(100);
        Assert.Equal("Source", row.SourceStop.Text);
    }

    [Fact]
    public async Task TheApps_ComeWithWhatNeedsSomethingFirst_AndStayWhileSomebodyIsThere()
    {
        DeployElementViewModel card = await ServerAsync();
        Assert.Equal(["Shop API", "Shop", "Reports", "Billing", "Old site", "4 up to date", "Admin", "Files", "Help", "Search"], Shown());
        Assert.Equal(["Shop API", "Shop", "Reports", "Billing"], card.Rows.Where(r => r.IsOpen).OrderBy(r => r.Rank).Select(r => r.Name));
        DeployRow files = card.Rows.Single(r => r.Name == "Files"), help = card.Rows.Single(r => r.Name == "Help");

        // Somebody points at the list: it says what is new, and nothing changes its place.
        string[] before = Shown();
        card.Apps.IsHeld = true;
        _iis.Set(files.Project.Id, new(DeployState.FailedToStart, "It needs .NET 11.", files.Live));
        await RunAsync(card.RefreshCommand);
        Assert.Equal(before, Shown());
        Assert.Equal(("Failed to start", false), (files.LineText, files.IsOpen));
        card.Apps.IsHeld = false;
        Assert.Equal(["Files", "Shop API"], Shown().Take(2).Order());
        Assert.True(files.IsOpen);

        // The one with the keyboard in it stays, and the others go on.
        files.HasKeyboard = true;
        _iis.Set(files.Project.Id, new(DeployState.Running, null, files.Live));
        _iis.Set(help.Project.Id, new(DeployState.FailedToStart, "It needs .NET 11.", help.Live));
        await RunAsync(card.RefreshCommand);
        Assert.Equal((true, true, DeployTone.Good), (files.IsOpen, Array.IndexOf(Shown(), "Files") < 3, files.Tone));
        Assert.True(Array.IndexOf(Shown(), "Help") < 3);
        files.HasKeyboard = false;
        card.Apps.Arrange();
        Assert.False(files.IsOpen);

        // The user's own order holds inside a part, and only there.
        await RunAsync(files.MoveUpCommand);
        Assert.Equal(["Files", "Admin", "Search"], Shown().Where(n => n is "Files" or "Admin" or "Search"));
        await RunAsync(files.MoveUpCommand);
        Assert.Equal(["Files", "Admin", "Search"], Shown().Where(n => n is "Files" or "Admin" or "Search"));

        // What the user opens stays open until its state changes.
        await RunAsync(files.ToggleOpenCommand);
        await RunAsync(card.RefreshCommand);
        Assert.True(files.IsOpen);

        string[] Shown() => [.. card.Apps.Shown.Select(i => i is DeployRow row ? row.Name : ((DeployHeading)i).Text)];
    }

    [Fact]
    public async Task ASearch_FindsNamesPlacesPoolsAndStates_AndIsNotKept()
    {
        DeployElementViewModel card = await ServerAsync();
        Assert.True(card.Apps.CanSearch);
        foreach ((string words, string[] found) in new (string, string[])[]
        {
            ("shop", ["Shop API", "Shop"]), ("stopped", ["Old site"]), ("failed", ["Shop API"]), ("8090", ["Old site"]), ("/help", ["Help"]), ("not published", ["Billing"]), ("shop running", ["Shop"]), ("tools", ["Files", "Search"]), ("nowhere", [])
        })
        {
            card.Apps.Search = words;
            Assert.Equal((words, string.Join(',', found)), (words, string.Join(',', card.Apps.Shown.OfType<DeployRow>().Select(r => r.Name))));
        }

        Assert.Equal("No app fits “nowhere”", card.Apps.EmptyText);
        Assert.DoesNotContain("nowhere", await StoredAsync(card.Id), StringComparison.Ordinal);
        card.Apps.ClearSearchCommand.Execute(null);
        Assert.Equal((10, string.Empty), (card.Apps.Shown.Count, card.Apps.EmptyText));
    }

    [Fact]
    public async Task TheLineAboveTheApps_CountsWhatWaitsAndWhatGoesOn_AlsoWhenOneIsRed()
    {
        DeployElementViewModel card = await ServerAsync();
        Assert.Equal(("6 of 8 running", "Update 3", true), (card.CountText, card.UpdateText, card.HasUpdates)); // the red one and the stopped one do not run
        Assert.Contains("Shop, Reports, Billing", card.UpdateTip, StringComparison.Ordinal);
        Assert.Equal([false, false, false], card.Rows.Where(r => r.Waits).Select(r => r.PublishWay.IsOnly || r.DeployWay.IsOnly));

        _publisher.Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        DeployRow shop = Row("Shop"), billing = Row("Billing");
        _publisher.Waits = r => r.Source == billing.Project.Source ? "Waits for Shop: both build Common" : null;
        Task first = RunAsync(shop.PublishCommand);
        await Eventually.TrueAsync(() => shop.IsBusy);
        Assert.Equal(("Updating Shop", false), (card.UpdateText, card.HasUpdates));
        Task second = RunAsync(billing.PublishCommand);
        await Eventually.TrueAsync(() => billing.PublishWay.State == DeployWayState.Next && card.UpdateTip.EndsWith("waiting", StringComparison.Ordinal));
        Assert.Equal(("Updating 1 of 2", "1 running, 1 waiting"), (card.UpdateText, card.UpdateTip));
        Assert.Equal(("Publish next", DeployWayState.Next, "Waits for Shop: both build Common"), (billing.PublishWay.Text, billing.PublishWay.State, billing.Step));
        await RunAsync(shop.CancelCommand);
        await first;
        _publisher.Turn.SetResult();
        await Eventually.TrueAsync(() => card.UpdateText == "Updating 2 of 2");
        _publisher.Gate.SetResult();
        await second;
        await RunAsync(card.RefreshCommand);
        Assert.Equal("Update 3", card.UpdateText);

        // Nothing waits any more, but one is red: "up to date" would sound as if all were well.
        _changes.Of[shop.Project.Source] = new(0, []);
        await WhenItCanAsync(shop.PublishAndDeployCommand);
        await WhenItCanAsync(Row("Reports").DeployCommand);
        await WhenItCanAsync(billing.DeployCommand);
        _changes.Of[billing.Project.Source] = new(0, []);
        await Task.Delay(2100);
        await RunAsync(card.RefreshCommand);
        await Eventually.TrueAsync(() => card.UpdateText == "Nothing to update");
        Assert.False(card.HasUpdates);
        _iis.Set(Row("Shop API").Project.Id, new(DeployState.Running, null, Row("Shop API").Live));
        await RunAsync(card.RefreshCommand);
        Assert.Equal(("8 of 9 running", "Everything is up to date"), (card.CountText, card.UpdateText));

        DeployRow Row(string name) => card.Rows.Single(r => r.Name == name);
    }

    [Fact]
    public async Task WhileItIsPublished_ADeployCanFollow_AndCanBeLeftOutAgain()
    {
        DeployElementViewModel card = await AddAsync(Project("shop", versions: 0, source: Source("shop")), Project("api", versions: 0, source: Source("api")));
        DeployRow shop = card.Rows[0], api = card.Rows[1];
        Assert.False(shop.DeployWayCommand.CanExecute(null));
        await RunAsync(card.ConnectCommand);
        _publisher.Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task publish = RunAsync(shop.PublishCommand);
        await Eventually.TrueAsync(() => shop.IsBusy);
        await RunAsync(shop.DeployWayCommand);
        Assert.Equal((1, "✓ then Deploy", DeployWayState.Next), (_windows.Places.Count, shop.DeployWay.Text, shop.DeployWay.State)); // the place is asked now, not after the build
        await RunAsync(shop.DeployWayCommand);
        Assert.Equal(DeployWayState.Quiet, shop.DeployWay.State);
        await RunAsync(shop.DeployWayCommand);
        _publisher.Gate.SetResult();
        await publish;
        await Eventually.TrueAsync(() => shop.StateText == "Running");
        Assert.Equal(["deploy shop shop/"], _iis.Taken());

        // It was left out, and it failed: nothing goes to IIS.
        foreach (bool fails in new[] { false, true })
        {
            _publisher.Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _publisher.Fails = fails ? new DeployException("It does not build.") : null;
            publish = RunAsync(api.PublishCommand);
            await Eventually.TrueAsync(() => api.IsBusy);
            await RunAsync(api.DeployWayCommand);
            if (!fails)
            {
                await RunAsync(api.DeployWayCommand);
            }

            _publisher.Gate.SetResult();
            await publish;
            await Task.Delay(100);
            Assert.Equal((0, DeployWayState.Next), (_iis.Taken().Length, api.DeployWay.State == DeployWayState.Next ? DeployWayState.Blocked : DeployWayState.Next));
        }

        Assert.Equal("Publish failed", api.StateText);
    }

    [Fact]
    public async Task SeveralApps_AreChosen_AndDoTheSameTogether()
    {
        DeployElementViewModel card = await ServerAsync();
        DeployRow admin = Row("Admin"), files = Row("Files"), help = Row("Help");
        card.Apps.Choose(admin, isRange: false);
        card.Apps.Choose(help, isRange: true);
        Assert.Equal(("3 selected", true), (card.ChosenText, files.IsSelected));
        await RunAsync(card.StopChosenCommand);
        Assert.All([admin, files, help], r => Assert.Equal("Stopped", r.StateText));
        Assert.False(card.StopChosenCommand.CanExecute(null));
        await WhenItCanAsync(card.StartChosenCommand);
        _iis.Taken();
        await WhenItCanAsync(card.RestartChosenCommand);
        Assert.Equal(["recycle pool Admin", "recycle pool tools", "recycle pool Help"], _iis.Taken());
        await RunAsync(card.ChosenPoolChoices.Single(a => a.Label == "DefaultAppPool").Command!);
        Assert.All([admin, files, help], r => Assert.Equal("DefaultAppPool", r.PoolName));
        _iis.Taken();

        await RunAsync(admin.RemoveCommand); // one of them stands for all
        Assert.Contains("Remove 3 apps from this card?", _dialogs.Asked[^1], StringComparison.Ordinal);
        Assert.Equal((6, null, 0), (card.Rows.Count, card.ChosenText, _iis.Taken().Length));

        card.Apps.ChooseAll();
        Assert.Equal("6 selected", card.ChosenText);
        Assert.True(card.Apps.ChooseNone());
        Assert.False(card.Apps.ChooseNone());

        DeployRow Row(string name) => card.Rows.Single(r => r.Name == name);
    }

    /// <summary>200 apps with their search, their looks in the background and their new places.</summary>
    [Fact]
    public void ManyApps_NeverStopTheWindow() => HiddenDesktop.Run(async () =>
    {
        DeployElementViewModel card = await AddAsync([.. Enumerable.Range(0, 200).Select(i => Project($"App {i:000}", source: i % 2 == 0 ? Path.Combine(_folder, $"s{i}") : ""))]);
        card.UpdateSizeFromResize(900, 700, _h.Clock.UtcNow);
        (Window window, _) = await SmallCard.ShowAsync(card, "Light");
        await HiddenDesktop.SettleAsync();
        TimeSpan connecting = await UiPause.LongestAsync(() => RunAsync(card.ConnectCommand));
        TimeSpan searching = await UiPause.LongestAsync(async () =>
        {
            foreach (string words in new[] { "1", "17", "app 1", "", "waits", "" })
            {
                card.Apps.Search = words;
                await HiddenDesktop.SettleAsync();
            }
        });
        TimeSpan all = await UiPause.LongestAsync(async () =>
        {
            await RunAsync(card.Apps.Shown.OfType<DeployMore>().Single().Command);
            await HiddenDesktop.SettleAsync();
        });
        TimeSpan looking = await UiPause.LongestAsync(async () =>
        {
            for (int i = 0; i < 5; i++)
            {
                await RunAsync(card.RefreshCommand);
            }

            await HiddenDesktop.SettleAsync();
        });
        window.Close();
        output.WriteLine($"Longest pause with 200 apps: connecting {connecting.TotalMilliseconds:F0} ms, search {searching.TotalMilliseconds:F0} ms, all lines {all.TotalMilliseconds:F0} ms, five looks {looking.TotalMilliseconds:F0} ms");
        Assert.All([connecting, searching, all, looking], p => Assert.InRange(p, TimeSpan.Zero, UiPause.Allowed));
    });

    /// <summary>The words at the stops whose highlight is cut off by what they stand in.</summary>
    private static string[] CutWords(Window window) =>
        [.. SmallCard.In<Button>(window).Where(b => b.IsVisible && b.DataContext is DeployStop && !IsWhole(b)).Select(b => ((DeployStop)b.DataContext).Text)];

    private static bool IsWhole(FrameworkElement part)
    {
        for (DependencyObject? at = part; at is not null and not DeployAppPanel; at = VisualTreeHelper.GetParent(at))
        {
            if (at is FrameworkElement element && LayoutInformation.GetLayoutClip(element) is { } clip
                && !Rect.Inflate(clip.Bounds, 0.7, 0.7).Contains(part.TransformToVisual(element).TransformBounds(new Rect(part.RenderSize))))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>What to look at; saved when MASWADDA_TEST_PICTURES names a folder.</summary>
    [Fact]
    public void PicturesOfTheApps() => HiddenDesktop.Run(async () =>
    {
        foreach (string theme in new[] { "Dark", "Light" })
        {
            _iis.Reset();
            _publisher.Gate = null;
            _windows.Place = _ => { };
            DeployElementViewModel empty = await AddAsync();
            await SaveAsync(empty, "0-empty", 480, 380);
            await SaveAsync(empty, "0-empty", 320, 340);
            await RemoveCardsAsync();
            DeployElementViewModel fresh = await AddAsync(Project("Billing", versions: 0, source: Source("billing")));
            await RunAsync(fresh.RefreshCommand);
            await SaveAsync(fresh, "1-added", 480, 300);
            await RemoveCardsAsync();

            // As an exported card on a server: nothing can be built there.
            DeployElementViewModel exported = await AddAsync(Project("Shop") with { Target = new(IisPlaces.DefaultSite, "/shop", 80, "", "Shop") }, Project("Shop API"), Project("Portal"));
            await RunAsync(exported.RefreshCommand);
            await SaveAsync(exported, "9-exported", 480, 480);
            await exported.AskAsync(exported.Rows);
            await SaveAsync(exported, "9-exported-update", 480, 420);
            await RemoveCardsAsync();

            DeployElementViewModel card = await ServerAsync();
            foreach ((double width, double height) in new[] { (320.0, 1000.0), (420, 1000), (480, 1000), (900, 640) })
            {
                await SaveAsync(card, "2-server", width, height);
            }

            _publisher.Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Task publish = RunAsync(card.Rows.Single(r => r.Name == "Shop").PublishCommand);
            await Eventually.TrueAsync(() => card.Rows.Any(r => r.IsBusy));
            await RunAsync(card.Rows.Single(r => r.Name == "Shop").DeployWayCommand);
            _publisher.Waits = r => r.Source.EndsWith("Billing", StringComparison.Ordinal) ? "Waits for Shop: both build Common" : null;
            Task next = RunAsync(card.Rows.Single(r => r.Name == "Billing").PublishCommand);
            await SaveAsync(card, "3-updating", 480, 900);
            await SaveAsync(card, "3-updating", 320, 900);
            _publisher.Gate.SetResult();
            _publisher.Turn.TrySetResult();
            await Task.WhenAll(publish, next);
            _publisher.Waits = _ => null;
            await Eventually.TrueAsync(() => card.Rows.All(r => !r.IsBusy && r.Then is null));

            DeployRow reports = card.Rows.Single(r => r.Name == "Reports");
            _changes.Of[card.Rows.Single(r => r.Name == "Shop").Project.Source] = new(3, ["Cart.cs"]);
            _iis.Changed = new ChangedFiles(true, 2, ["appsettings.json", "web.config"]);
            await card.AskAsync(card.Rows);
            await SaveAsync(card, "7-update", 480, 560);
            await SaveAsync(card, "7-update", 320, 560);
            card.Update!.ShowRestCommand.Execute(null);
            card.Update.DeploysAll = true;
            await SaveAsync(card, "7-update-all", 480, 620);
            await RunAsync(card.Update.CancelCommand);
            await RunAsync(card.Rows.Single(r => r.Name == "Shop API").LogCommand);
            await SaveAsync(card, "8-log", 480, 620);
            await RunAsync(card.ShowAppsCommand);
            foreach (DeployPlaceInLine stop in new[] { DeployPlaceInLine.Source, DeployPlaceInLine.Published, DeployPlaceInLine.Live })
            {
                reports.OpenStop = stop;
                await SaveAsync(card, $"4-sheet-{stop}", 480, 760);
                await SaveAsync(card, $"4-sheet-{stop}", 320, 860);
            }

            reports.OpenStop = DeployPlaceInLine.None;
            _iis.Folders = (_, target, folder) => folder is @"C:\Windows\reports" ? new(folder, "Windows is in this folder. Choose another one.")
                : new(folder is { Length: > 0 } ? folder : $@"C:\inetpub\wwwroot{target.Path.Replace('/', '\\')}", null, folder is { Length: > 0 } ? @"C:\inetpub\wwwroot\reports" : null);
            foreach ((string typed, string name) in new[] { (@"C:\Windows\reports", "refused"), (@"D:\Apps\reports", "moves") })
            {
                reports.OpenStop = DeployPlaceInLine.Live;
                reports.Facts!.Single(f => f.Box is not null).Box!.Text = typed;
                await Task.Delay(600);
                await SaveAsync(card, $"4-folder-{name}", 480, 760);
                await SaveAsync(card, $"4-folder-{name}", 320, 860);
                reports.OpenStop = DeployPlaceInLine.None;
            }

            card.Apps.Choose(card.Rows[0], isRange: false);
            card.Apps.Choose(card.Rows.Single(r => r.Name == "Files"), isRange: false);
            await SaveAsync(card, "5-chosen", 480, 760);
            await SaveAsync(card, "5-chosen", 320, 760);
            card.Apps.ChooseNone();
            card.Direction = FlowDirection.RightToLeft;
            await SaveAsync(card, "6-arabic", 480, 760);
            card.Direction = FlowDirection.LeftToRight;
            await RemoveCardsAsync();

            async Task SaveAsync(DeployElementViewModel shown, string name, double width, double height)
            {
                shown.Title = shown.Direction == FlowDirection.RightToLeft ? "خادم الشركة" : "Company server";
                shown.UpdateSizeFromResize(width, height, _h.Clock.UtcNow);
                (Window window, _) = await SmallCard.ShowAsync(shown, theme);
                (window.Width, window.Height) = (shown.Width + 60, shown.Height + 90);
                window.Background = (Brush)window.FindResource("CanvasBackgroundBrush");
                await HiddenDesktop.SettleAsync();
                await Task.Delay(300);
                CardPictures.Save((FrameworkElement)VisualTreeHelper.GetChild(window, 0), $"{name}-{width}-{theme}", 1.5);
                Assert.Empty(CutWords(window));
                window.Close();
            }
        }
    });

    /// <summary>Nine apps of a company: one red, one stopped, three that wait for something, and four that need nothing.</summary>
    private async Task<DeployElementViewModel> ServerAsync()
    {
        (string Name, string Path, string Pool)[] apps = [("Admin", "/admin", "Admin"), ("Shop", "/shop", "Shop"), ("Files", "/files", "tools"), ("Shop API", "/shop/api", "Shop API"), ("Help", "/help", "Help"), ("Old site", "", "Old site"), ("Reports", "/reports", "Reports"), ("Search", "/search", "tools"), ("Billing", "", "")];
        DeployElementViewModel card = await AddAsync([.. apps.Select(a => Project(a.Name, versions: a.Name == "Billing" ? 0 : 1, source: Source(a.Name.Replace(" ", "-", StringComparison.Ordinal))) with
        {
            Target = a.Path.Length > 0 ? new DeployTarget(IisPlaces.DefaultSite, a.Path, 80, "", a.Pool) : a.Name == "Billing" ? null : new DeployTarget(a.Name, "/", 8090, "", a.Pool)
        })]);
        foreach (DeployRow row in card.Rows)
        {
            _changes.Of[row.Project.Source] = row.Name == "Shop" ? new(12, ["Cart.cs", "Shop.csproj", "app.css"]) : new(0, []);
        }

        await RunAsync(card.ConnectCommand);
        foreach (DeployRow row in card.Rows.Where(r => r.Newest is not null).ToList())
        {
            await WhenItCanAsync(row.DeployCommand);
        }

        await WhenItCanAsync(card.Rows.Single(r => r.Name == "Reports").PublishCommand);
        await WhenItCanAsync(card.Rows.Single(r => r.Name == "Old site").ToggleCommand);
        DeployRow api = card.Rows.Single(r => r.Name == "Shop API");
        _iis.Set(api.Project.Id, new(DeployState.FailedToStart, "The account of the application pool can't log on: its password has expired.", api.Live, new Uri("http://localhost/shop/api")));
        await RunAsync(card.RefreshCommand);
        await Eventually.TrueAsync(() => card.Rows.All(r => r.Newest is null || r.SourceStop.Text != "Source"));
        _iis.Taken();
        return card;
    }

    /// <summary>IIS is still looked at after the action before this one.</summary>
    private static async Task WhenItCanAsync(ICommand command)
    {
        await Eventually.TrueAsync(() => command.CanExecute(null));
        await RunAsync(command);
    }
}
