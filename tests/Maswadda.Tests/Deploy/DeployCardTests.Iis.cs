using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Maswadda.App.Controls;
using Maswadda.App.Elements;
using Maswadda.Application.Deploy;
using Maswadda.Application.Elements;
using Maswadda.Tests.Elements;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.Deploy;

/// <summary>The IIS view of the card: finding, grouping, choosing several, managing a pool or website in place, and checking logins.</summary>
public sealed partial class DeployCardTests
{
    private const string Service = @"CORP\svc-shop";

    // ---------------------------------------------------------------- finding and grouping

    [Fact]
    public async Task TheIisView_FindsNames_Paths_Addresses_AndAccounts()
    {
        (_, DeployIisView view) = await ShowIisAsync();
        Assert.Equal(["Websites 3", "Default Web Site", "/api", "legacy", "shop", "/admin", "Application pools 5", "DefaultAppPool", "legacy", "old", "shop", "spare"], Said(view));
        Assert.Equal(["Websites 1", "shop", "/admin"], Search("ADMIN"));
        Assert.Equal(["Websites 1", "legacy"], Search("intranet"));
        Assert.Equal(["Websites 1", "shop", "/admin"], Search(":8080"));
        Assert.Equal(["Websites 1", "legacy"], Search(@"D:\legacy"));
        Assert.Equal(["Application pools 1", "shop"], Search("svc-shop"));
        Assert.Equal([], Search("shop nobody"));
        Assert.Equal("Nothing fits the search and the filter.", view.EmptyText);

        // What was folded is found too, and is folded again afterwards.
        Search(string.Empty);
        view.Rows[0].ExpandCommand.Execute(null);
        Assert.Equal("Application pools 5", Said(view)[1]);
        Assert.Contains("/admin", Search("admin"));
        Assert.Equal("Application pools 5", Search(string.Empty)[1]);

        string[] Search(string text)
        {
            view.Search = text;
            return Said(view);
        }
    }

    [Fact]
    public async Task TheIisView_Filters_AndGroups_AndTheCardRemembersIt()
    {
        (DeployElementViewModel card, DeployIisView view) = await ShowIisAsync();
        await PickAsync("iis.show.pools", "iis.how.stopped");
        Assert.Equal(["Application pools 2", "legacy", "old"], Said(view));
        Assert.Equal("Pools, Stopped", view.FilterText);
        await PickAsync("iis.show.all", "iis.how.problems");
        Assert.Equal(["Websites 1", "legacy", "Application pools 1", "legacy"], Said(view));
        Assert.Equal(("Pool stopped", DeployTone.Bad, "Its application pool legacy is stopped."), view.Rows[1] is var site ? (site.StateText, site.Tone, site.StateHint) : default);
        await PickAsync("iis.how.any", "iis.from.cards");
        Assert.Equal(["Websites 1", "shop", "/admin", "Application pools 3", "old", "shop", "spare"], Said(view));
        await PickAsync("iis.from.any", "iis.by.pool");
        Assert.Equal(["Application pools 3", "DefaultAppPool", "Default Web Site", "Default Web Site/api", "legacy", "legacy", "shop", "shop", "shop/admin", "Not used 2", "old", "spare"], Said(view));
        DeployIisRow pool = view.Rows.Single(r => r is { Name: "shop", IsPool: true });
        Assert.Equal(("2 apps", true), (pool.CountText, pool.CanFoldPool));
        pool.FoldCommand.Execute(null);
        Assert.DoesNotContain("shop/admin", Said(view));
        await PickAsync("iis.by.state");
        Assert.Equal(["Problems 2", "legacy", "legacy", "Running 5", "Default Web Site", "/api", "shop", "/admin", "DefaultAppPool", "shop", "spare", "Stopped 1", "old"], Said(view));

        // The card keeps the grouping and the filter, but no search, and undo brings them back.
        await PickAsync("iis.how.running");
        view.Search = "shop";
        await RunAsync(card.ShowProjectsCommand);
        await RunAsync(card.ShowIisCommand);
        Assert.Equal((new DeployIisLook(DeployIisGrouping.State, How: DeployIisHow.Running), string.Empty), (DeployElementCore.Load(await StoredAsync(card.Id)).Data.Iis, card.Iis!.Search));
        Assert.Equal(["Problems 1", "Running 5"], Said(card.Iis!).Where(s => s.EndsWith('1') || s.EndsWith('5')));
        Assert.True(await _h.Board.UndoAsync());
        await Eventually.TrueAsync(() => Card(card.Id).Iis is not { } iis || iis.FilterText == "Filter");

        async Task PickAsync(params string[] ids)
        {
            foreach (string id in ids)
            {
                await RunAsync(view.FilterChoices.Concat(view.GroupChoices).Single(c => c.Id == id).Command!);
                Assert.True(view.FilterChoices.Concat(view.GroupChoices).Single(c => c.Id == id).IsChecked);
            }
        }
    }

    [Fact]
    public void AnOldCard_HasTheUsualLook_AndAnUnusualOneIsKept()
    {
        var core = DeployElementCore.Load("""{"Projects":[]}""");
        Assert.Null(core.Data.Iis);
        core.Look(new DeployIisLook(DeployIisGrouping.Pool));
        Assert.Equal(DeployIisGrouping.Pool, DeployElementCore.Load(core.Save()).Data.Iis!.By);
        core.Look(new DeployIisLook());
        Assert.DoesNotContain("Iis", core.Save(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ALine_StaysTheSame_WhenIisChanges()
    {
        (DeployElementViewModel card, DeployIisView view) = await ShowIisAsync();
        DeployIisRow shop = view.Rows.Single(r => r is { Name: "shop", Kind: DeployIisKind.Site });
        shop.ExpandCommand.Execute(null);
        object details = shop.Details!;
        _iis.Sites[1] = _iis.Sites[1] with { State = IisRunState.Stopped };
        _iis.Pools.Insert(0, new("another", IisRunState.Started, IisIdentity.ApplicationPool, "", [], false));
        await RunAsync(card.RefreshCommand);
        Assert.Contains(shop, view.Rows);
        Assert.Equal(("Stopped", "Start"), (shop.StateText, shop.ToggleText));
        Assert.Same(details, shop.Details);
        Assert.NotEqual(string.Empty, view.LookedText);
    }

    // ---------------------------------------------------------------- several at once

    [Fact]
    public async Task SeveralLines_AreChangedAfterOneQuestion_ThatNamesAll()
    {
        (DeployElementViewModel card, DeployIisView view) = await ShowIisAsync();
        DeployIisRow site = Row("shop", isPool: false), foreign = Row("Default Web Site", isPool: false), pool = Row("shop", isPool: true), old = Row("old", isPool: true);
        view.Select([site, foreign, pool, old]);
        Assert.Equal((true, "4 selected"), (view.HasSeveral, view.SeveralText));
        _dialogs.Accept = false;
        await RunAsync(view.StopSelectedCommand);
        Assert.Empty(_iis.Taken());
        Assert.Equal("Stop 3 websites and pools?\nWebsites: shop, Default Web Site\n\nApplication pools: shop\n\nNo Deploy card made: Default Web Site", Assert.Single(_dialogs.Asked));
        _dialogs.Accept = true;
        await RunAsync(view.StopSelectedCommand);
        Assert.Equal(["stop site shop", "stop site Default Web Site", "stop pool shop"], _iis.Taken());
        await RunAsync(view.StartSelectedCommand);
        Assert.Equal(["start pool shop", "start pool old", "start site shop", "start site Default Web Site"], _iis.Taken());
        _dialogs.Asked.Clear();
        await RunAsync(view.RecycleSelectedCommand);
        Assert.Equal(["recycle pool shop", "recycle pool old"], _iis.Taken());

        // Something still uses the pool "shop", because the website "legacy" is not deleted with it.
        _iis.Sites[2] = _iis.Sites[2] with { Applications = [new("/", "shop", @"D:\legacy", false)] };
        await RunAsync(card.RefreshCommand);
        _dialogs.Asked.Clear();
        view.Select([site, pool, old, Row("DefaultAppPool", isPool: true)]);
        await RunAsync(view.DeleteSelectedCommand);
        Assert.Equal("Delete 2 websites and pools?\nWebsites: shop\n\nApplication pools: old\n\nThey go with it: shop/admin\n\nThey stay, because something still uses them: shop\n\nFolders stay on the disk. This can't be undone.", Assert.Single(_dialogs.Asked));
        Assert.Equal(["delete site shop", "delete pool old"], _iis.Taken());

        DeployIisRow Row(string name, bool isPool) => view.Rows.Single(r => r.Name == name && r.IsPool == isPool && !r.IsHeading);
    }

    [Fact]
    public async Task UnusedPools_AreListed_AndOthersAreNotTicked()
    {
        _iis.Pools.Add(new("foreign", IisRunState.Started, IisIdentity.ApplicationPool, "", [], false));
        (DeployElementViewModel card, DeployIisView view) = await ShowIisAsync();
        await RunAsync(view.UnusedCommand);
        DeployUnusedPools panel = Assert.IsType<DeployUnusedPools>(view.Panel);
        Assert.Equal([("foreign", false), ("old", true), ("spare", true)], panel.Items.Select(i => (i.Name, i.IsChecked)).Order());
        panel.Items.Single(i => i.Name == "spare").IsChecked = false;
        Assert.Equal("Delete 1…", panel.DeleteText);
        await RunAsync(panel.DeleteCommand);
        Assert.Contains("old", Assert.Single(_dialogs.Asked), StringComparison.Ordinal);
        Assert.Equal(["delete pool old"], _iis.Taken());
        Assert.Null(view.Panel);

        _iis.Pools.RemoveAll(p => p.Name is "spare" or "foreign");
        await RunAsync(card.RefreshCommand);
        await RunAsync(view.UnusedCommand);
        Assert.Equal("Every application pool is used.", card.Notice);
    }

    // ---------------------------------------------------------------- in place

    [Fact]
    public async Task APool_IsManagedUnderItsLine()
    {
        _iis.Looks["shop"] = new(new IisPoolSettings(false, 20, 1740, false), "v4.0");
        (DeployElementViewModel card, DeployIisView view) = await ShowIisAsync();
        DeployIisRow row = view.Rows.Single(r => r is { Name: "shop", IsPool: true });
        row.ExpandCommand.Execute(null);
        DeployPoolDetails pool = Assert.IsType<DeployPoolDetails>(row.Details);
        await Eventually.TrueAsync(() => pool.HasSettings);
        Assert.Equal((Service, "v4.0", "20", "1740", 0, false), (pool.AccountText, pool.RuntimeText, pool.Idle, pool.Recycle, pool.StartIndex, pool.IsChanged));
        Assert.Equal(["shop", "shop/admin"], pool.Applications.Select(a => a.Name));

        (pool.Idle, pool.StartIndex, pool.Is32Bit) = ("abc", 1, true);
        await RunAsync(pool.SetCommand);
        Assert.Contains("Type the minutes", pool.Problem, StringComparison.Ordinal);
        pool.Idle = "99999";
        await RunAsync(pool.SetCommand);
        Assert.Contains("43200", pool.Problem, StringComparison.Ordinal);
        Assert.Empty(_iis.Taken());
        pool.Idle = "0";
        await RunAsync(pool.SetCommand);
        Assert.Contains("shop/admin", Assert.Single(_dialogs.Asked), StringComparison.Ordinal); // more than one app is in it
        Assert.Equal(["settings shop True 0 1740 True"], _iis.Taken());
        Assert.Equal((null, false), (pool.Problem, pool.IsChanged));

        _iis.SettingsFail = new DeployException("IIS said no.");
        pool.Idle = "7";
        await RunAsync(pool.SetCommand);
        Assert.Equal(("IIS said no.", "7", true), (card.Notice, pool.Idle, pool.IsChanged));

        // An app in it is a click away, also when the filter hides it.
        await RunAsync(view.FilterChoices.Single(c => c.Id == "iis.show.pools").Command!);
        DeployIisRow? shown = null;
        view.Revealed += r => shown = r;
        pool.Applications[1].GoCommand.Execute(null);
        Assert.Equal(("shop", "/admin"), (shown!.Site, shown.Name));

        DeployIisRow unused = view.Rows.Single(r => r.Name == "spare");
        unused.ExpandCommand.Execute(null);
        Assert.Equal(("not used", null), (((DeployPoolDetails)unused.Details!).ApplicationsNote, row.Details)); // one is open at a time
    }

    [Fact]
    public async Task AWebsite_IsManagedUnderItsLine()
    {
        (_, DeployIisView view) = await ShowIisAsync();
        DeployIisRow row = view.Rows.Single(r => r is { Name: "legacy", Kind: DeployIisKind.Site });
        row.ExpandCommand.Execute(null);
        DeploySiteDetails site = Assert.IsType<DeploySiteDetails>(row.Details);
        Assert.Equal(("http://intranet", @"D:\legacy", true), (site.AddressesText, site.FolderText, site.CanChangeFolder));
        DeployIisLink root = Assert.Single(site.Applications);
        Assert.Equal(("/", "legacy", true), (root.Name, root.Pool, root.HasProblem));
        _dialogs.Pick = "shop";
        await RunAsync(root.PoolCommand);
        Assert.Contains("No Deploy card made this website.", _dialogs.Asked[0], StringComparison.Ordinal);
        Assert.Equal(["pool of legacy/ shop"], _iis.Taken());

        // A pool of its own, whose login can be checked first.
        bool canCheck = false;
        _dialogs.Pick = "+new";
        _windows.Form = f => (f.Name, canCheck) = ("legacy2", f.Account.Checks is not null);
        await RunAsync(Assert.Single(((DeploySiteDetails)row.Details!).Applications).PoolCommand);
        Assert.Equal(["create pool legacy2 ApplicationPool", "pool of legacy/ legacy2"], _iis.Taken());
        Assert.True(canCheck);
        _windows.Form = f => f.Bindings = "8099";
        await RunAsync(site.AddressesCommand);
        Assert.Equal(["bindings legacy http::8099"], _iis.Taken());
    }

    // ---------------------------------------------------------------- logins

    [Fact]
    public async Task ThePoolsLogin_IsCheckedOncePerClick_AndNothingElse()
    {
        (DeployElementViewModel card, DeployIisView view) = await ShowIisAsync();
        DeployIisRow row = view.Rows.Single(r => r is { Name: "shop", IsPool: true });
        Assert.DoesNotContain(view.Rows.Single(r => r.Name == "spare").BuildMenu(), a => a.Id == "iis.login");
        row.ExpandCommand.Execute(null);
        await RunAsync(card.RefreshCommand);
        Assert.Empty(_iis.Tried); // opening and looking tries nothing

        _iis.LoginGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var pool = (DeployPoolDetails)row.Details!;
        Task checking = RunAsync(pool.CheckCommand);
        await Eventually.TrueAsync(() => _iis.Tried.Count == 1);
        Assert.Equal(("Checking…", true, false), (pool.LoginText, pool.IsChecking, view.CheckAllCommand.CanExecute(null)));
        await RunAsync(row.BuildMenu().Single(a => a.Id == "iis.login").Command!);
        Assert.Single(_iis.Tried);
        pool.StopCheckCommand.Execute(null);
        await checking;
        Assert.Equal((string.Empty, false), (pool.LoginText, pool.IsChecking));

        _iis.LoginGate = null;
        _iis.Logins[Service] = new(LoginOutcome.Refused, "This account is locked.");
        await RunAsync(row.BuildMenu().Single(a => a.Id == "iis.login").Command!);
        Assert.Equal(("This account is locked.", DeployTone.Bad, "Login fails", DeployTone.Bad), (pool.LoginText, pool.LoginTone, row.StateText, row.Tone));
        Assert.Empty(_iis.Taken());

        // Another account: what was said is about the old one.
        _iis.Pools[2] = _iis.Pools[2] with { UserName = @"CORP\svc-new" };
        await RunAsync(card.RefreshCommand);
        Assert.Equal((string.Empty, "Started"), (pool.LoginText, row.StateText));
    }

    [Fact]
    public async Task AllAccounts_AreCheckedOnceEach_AfterAYes()
    {
        _iis.Pools.Add(new("reports", IisRunState.Started, IisIdentity.ServiceAccount, Service, [], true));
        _iis.Pools.Add(new("mail", IisRunState.Started, IisIdentity.ServiceAccount, @"CORP\svc-mail", [], false));
        _iis.Logins[@"CORP\svc-mail"] = new(LoginOutcome.Wrong, "The account or its password is wrong.");
        (_, DeployIisView view) = await ShowIisAsync();
        _dialogs.Accept = false;
        await RunAsync(view.CheckAllCommand);
        Assert.Empty(_iis.Tried);
        string asked = Assert.Single(_dialogs.Asked);
        Assert.StartsWith("Check 2 service accounts?", asked, StringComparison.Ordinal);
        Assert.Contains("lockout", asked, StringComparison.Ordinal);
        _dialogs.Accept = true;
        await RunAsync(view.CheckAllCommand);
        Assert.Equal([@"CORP\svc-mail", Service], _iis.Tried.Order());
        DeployAccountChecks panel = Assert.IsType<DeployAccountChecks>(view.Panel);
        Assert.Equal([("mail", "The account or its password is wrong.", DeployTone.Bad), ("reports, shop", "The login works.", DeployTone.Good)], panel.Items.OrderBy(i => i.PoolsText).Select(i => (i.PoolsText, i.Text, i.Tone)));
        Assert.Equal("Login fails", view.Rows.Single(r => r.Name == "mail").StateText);
        Assert.Equal("Started", view.Rows.Single(r => r.Name == "reports").StateText);
        Assert.Empty(_iis.Taken());
    }

    [Fact]
    public async Task ATypedLogin_IsTriedOnce_UntilSomethingElseIsTyped()
    {
        List<(string User, string Password)> tried = [];
        AccountLogin answer = new(LoginOutcome.Wrong, "The account or its password is wrong.");
        TaskCompletionSource? gate = null;
        var account = new DeployAccountViewModel(IisIdentity.ServiceAccount, Service)
        {
            Checks = async (a, ct) =>
            {
                tried.Add((a.UserName, a.Password));
                await (gate?.Task.WaitAsync(ct) ?? Task.CompletedTask);
                return answer;
            }
        };
        await account.CheckAsync(string.Empty);
        Assert.Equal((0, true), (tried.Count, account.LoginText.StartsWith("Type the password", StringComparison.Ordinal)));
        await account.CheckAsync(Password);
        await account.CheckAsync(Password);
        Assert.Equal((1, answer.Text, false, DeployTone.Bad), (tried.Count, account.LoginText, account.IsCheckEnabled, account.LoginTone));
        account.InputChanged(); // the password box
        Assert.Equal((string.Empty, true), (account.LoginText, account.IsCheckEnabled));

        // Typing stops an attempt; its answer is about something else.
        gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task checking = account.CheckAsync(Password);
        Assert.Equal(("Cancel", "Checking…"), (account.CheckText, account.LoginText));
        account.UserName = "other";
        await checking;
        Assert.Equal((string.Empty, "Check login"), (account.LoginText, account.CheckText));
        account.Choice = DeployIdentityChoice.All[0];
        Assert.False(account.CanCheck);
        Assert.DoesNotContain(Password, System.Text.Json.JsonSerializer.Serialize(account.LoginText + account.UserName), StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheForms_CanCheckALogin()
    {
        (_, DeployIisView view) = await ShowIisAsync();
        List<bool> can = [];
        _windows.Form = f =>
        {
            f.Account.Choice = DeployIdentityChoice.All.First(c => c.Identity == IisIdentity.ServiceAccount);
            f.Account.UserName = "svc";
            f.Name = "fresh";
            can.Add(f.Account.CanCheck);
        };
        _windows.Password = Password;
        await RunAsync(view.NewChoices.Single(c => c.Id == "iis.new.pool").Command!);
        await RunAsync(view.Rows.Single(r => r is { Name: "shop", IsPool: true }).BuildMenu().Single(a => a.Id == "iis.account").Command!);
        Assert.Equal([true, true], can);
        Assert.Empty(_iis.Tried);
    }

    [Fact]
    public async Task NotConnected_TheTabSaysSo()
    {
        DeployElementViewModel card = await AddAsync(Project("shop"));
        await RunAsync(card.RefreshCommand);
        await RunAsync(card.ShowIisCommand);
        Assert.True(card.ShowsConnect);
        Assert.Contains("Connect to IIS", card.Iis!.EmptyText, StringComparison.Ordinal);
        Assert.All(card.Iis.MoreChoices, c => Assert.Equal((false, "Connect to IIS first"), (c.Command!.CanExecute(null), c.ToolTip)));
        Assert.All(card.Iis.NewChoices, c => Assert.False(c.IsEnabled));
    }

    // ---------------------------------------------------------------- real clicks

    [Fact]
    public Task Clicks_InTheIisView() => InOwnProcessAsync(nameof(Clicks_InTheIisView), async () =>
    {
        FillIis();
        DeployElementViewModel card = await ShowPadAsync(Project("site"));
        card.UpdateSizeFromResize(520, 640, _h.Clock.UtcNow);
        await RunAsync(card.ConnectCommand);
        await ClickInCardAsync("IIS");
        await Eventually.TrueAsync(() => Lines().Any(l => l.DataContext is DeployIisRow { Name: "spare" }));
        await HiddenDesktop.SettleAsync();
        List<string> opened = [];
        card.OpenAddress = opened.Add;

        // Every line has its buttons without the mouse over it.
        Assert.Equal(["Details", "Stop", "Open in the browser", "More"], await NamesAsync(DeployIisKind.Site, "shop"));
        Assert.Equal(["Open in the browser", "More"], await NamesAsync(DeployIisKind.Application, "/admin"));
        Assert.Equal(["Details", "Stop", "Recycle", "More"], await NamesAsync(DeployIisKind.Pool, "shop"));
        await ButtonAsync(DeployIisKind.Site, "shop", "Open in the browser");
        await ButtonAsync(DeployIisKind.Application, "/admin", "Open in the browser");
        Assert.Equal(["http://localhost:8080", "http://localhost:8080/admin"], opened);
        await ButtonAsync(DeployIisKind.Pool, "spare", "Stop", "stop pool spare");
        await ButtonAsync(DeployIisKind.Pool, "spare", "Start", "start pool spare");
        await ButtonAsync(DeployIisKind.Pool, "spare", "Recycle", "recycle pool spare");
        await ButtonAsync(DeployIisKind.Pool, "shop", "More");
        Assert.Equal(["Stop", "Recycle", "Account…", "Check Login", "Settings", "- Delete…: shop and 1 more use it"], TakeMenu());

        // Ctrl and Shift choose more lines; the bar acts on them.
        await LineAsync(DeployIisKind.Pool, "old");
        Assert.False(card.Iis!.HasSeveral);
        await HeldAsync(ModifierKeys.Control, () => LineAsync(DeployIisKind.Pool, "spare"));
        Assert.Equal("2 selected", card.Iis.SeveralText);
        await ClickInCardAsync("Recycle the selected");
        await DoneAsync("recycle pool spare");
        await LineAsync(DeployIisKind.Pool, "legacy");
        await HeldAsync(ModifierKeys.Shift, () => LineAsync(DeployIisKind.Pool, "shop"));
        Assert.Equal("3 selected", card.Iis.SeveralText);
        await HiddenDesktop.RightClickAsync(await IisLineAsync(DeployIisKind.Pool, "old"));
        Assert.Equal(["Start", "Stop", "Recycle", "Delete…"], TakeMenu().Select(i => i.TrimStart('-', ' ').Split(':')[0]));

        // The keys are the list's, not the card's.
        _window.PreviewKeyDown += (_, e) => // as the windows of the app do
        {
            if (!e.Handled && e.Key == Key.Delete)
            {
                _h.Board.DeleteSelectedCommand.Execute(null);
            }
        };
        card.IsSelected = true;
        await LineAsync(DeployIisKind.Pool, "old");
        await HeldAsync(ModifierKeys.Control, () => HiddenDesktop.PressAsync(_window, Key.A));
        Assert.Equal("8 selected", card.Iis.SeveralText);
        await HiddenDesktop.PressAsync(_window, Key.Escape);
        Assert.False(card.Iis.HasSeveral);
        await LineAsync(DeployIisKind.Pool, "spare"); // another line, so that it is no double-click
        await HiddenDesktop.PressAsync(_window, Key.Enter);
        Assert.NotNull(card.Iis.Rows.Single(r => r.Name == "spare").Details);
        await HiddenDesktop.PressAsync(_window, Key.Enter);
        await LineAsync(DeployIisKind.Pool, "old");
        await HiddenDesktop.PressAsync(_window, Key.Delete);
        await DoneAsync("delete pool old");
        Assert.Contains(card, _h.Board.Items);

        // Details: the login, the settings, and an app of the pool.
        await ButtonAsync(DeployIisKind.Pool, "shop", "Details");
        DeployIisRow shop = card.Iis.Rows.Single(r => r is { Name: "shop", IsPool: true });
        await Eventually.TrueAsync(() => shop.Details is DeployPoolDetails { HasSettings: true });
        await HiddenDesktop.SettleAsync();
        await ClickInCardAsync("Check login");
        await Eventually.TrueAsync(() => ((DeployPoolDetails)shop.Details!).LoginText == "The login works.");
        Assert.Equal([Service], _iis.Tried);
        TextBox idle = SmallCard.In<TextBox>(_padControl).Single(b => b.IsVisible && System.Windows.Automation.AutomationProperties.GetName(b) == "Idle time-out in minutes");
        idle.BringIntoView();
        await HiddenDesktop.SettleAsync();
        await HiddenDesktop.ClickAsync(idle);
        idle.SelectAll();
        await HiddenDesktop.TypeAsync(_window, "5");
        Button set = SmallCard.In<Button>(_padControl).Single(b => b.IsVisible && NameOf(b) == "Set the pool's settings");
        set.BringIntoView();
        await HiddenDesktop.SettleAsync();
        await ClickAsync(set);
        await DoneAsync("settings shop False 5 1740 False");
        Button app = SmallCard.In<Button>(_padControl).Single(b => b.IsVisible && b.Content as string == "shop/admin");
        app.BringIntoView();
        await HiddenDesktop.SettleAsync();
        await ClickAsync(app);
        await Eventually.TrueAsync(() => Keyboard.FocusedElement is ListBoxItem { DataContext: DeployIisRow { Name: "/admin" } });

        // The menus of the toolbar, and the search.
        await ClickInCardAsync("Filter");
        await ChooseAsync("Only Application Pools");
        await Eventually.TrueAsync(() => card.Iis.FilterText == "Pools");
        await ClickInCardAsync("Group");
        await ChooseAsync("By Pool");
        await Eventually.TrueAsync(() => card.Iis.GroupText == "By pool");
        await ClickInCardAsync("More for IIS");
        await ChooseAsync("Delete Unused Pools…");
        Assert.IsType<DeployUnusedPools>(card.Iis.Panel);
        await HiddenDesktop.SettleAsync();
        await ClickInCardAsync("Close");
        await ClickInCardAsync("More for IIS");
        await ChooseAsync("Check All Accounts…");
        await Eventually.TrueAsync(() => card.Iis.Panel is DeployAccountChecks { IsOver: true });
        Assert.Equal(2, _iis.Tried.Count);
        await HiddenDesktop.SettleAsync();
        await ClickInCardAsync("Close");
        await HiddenDesktop.ClickAsync(SmallCard.In<TextBox>(_padControl).Single(b => b.IsVisible && System.Windows.Automation.AutomationProperties.GetName(b) == "Search"));
        await HiddenDesktop.TypeAsync(_window, "spare");
        await Eventually.TrueAsync(() => Said(card.Iis).SequenceEqual(["Not used 1", "spare"]));
        await HiddenDesktop.SettleAsync(); // its button came just now
        await ClickInCardAsync("Clear the search");
        Assert.False(card.Iis.HasSearch);
        await ClickInCardAsync("Refresh");

        // On a narrow card there are fewer buttons, but never none.
        card.UpdateSizeFromResize(300, 640, _h.Clock.UtcNow);
        await HiddenDesktop.SettleAsync();
        Assert.Equal(["Details", "Stop", "More"], await NamesAsync(DeployIisKind.Pool, "shop"));

        async Task<string[]> NamesAsync(DeployIisKind kind, string name)
        {
            DeployRowPanel line = await IisLineAsync(kind, name);
            return [.. SmallCard.In<Button>(line).Where(b => b.IsVisible).OrderBy(b => b.TranslatePoint(default, line).X).Select(NameOf)];
        }

        async Task ButtonAsync(DeployIisKind kind, string name, string button, string? call = null)
        {
            await ClickAsync(SmallCard.In<Button>(await IisLineAsync(kind, name)).Single(b => b.IsVisible && NameOf(b) == button));
            await (call is null ? HiddenDesktop.SettleAsync() : DoneAsync(call));
        }

        async Task LineAsync(DeployIisKind kind, string name) =>
            await HiddenDesktop.ClickAsync(SmallCard.In<TextBlock>(await IisLineAsync(kind, name)).Single(t => t.Name == "NameText"));

        async Task DoneAsync(string call)
        {
            await Eventually.TrueAsync(() => _iis.Calls.Contains(call));
            await RunAsync(card.RefreshCommand);
            await HiddenDesktop.SettleAsync();
            Assert.Equal(call, Assert.Single(_iis.Taken()));
        }

        static async Task HeldAsync(ModifierKeys keys, Func<Task> work)
        {
            HiddenDesktop.Held = keys;
            try
            {
                await work();
            }
            finally
            {
                HiddenDesktop.Held = ModifierKeys.None;
            }
        }
    });

    [Fact]
    public void HundredsOfWebsites_NeverHoldUpTheWindow() => HiddenDesktop.Run(async () =>
    {
        FillIis();
        for (int i = 0; i < 200; i++)
        {
            string name = $"site{i:000}";
            _iis.Sites.Add(new(name, i % 9 == 0 ? IisRunState.Stopped : IisRunState.Started, [new("http", "*", 9000 + i, $"{name}.test")], [new("/", name, $@"D:\{name}", false), new("/api", name, $@"D:\{name}\api", false)], i % 2 == 0));
            _iis.Pools.Add(new(name, i % 7 == 0 ? IisRunState.Stopped : IisRunState.Started, i % 5 == 0 ? IisIdentity.ServiceAccount : IisIdentity.ApplicationPool, i % 5 == 0 ? Service : "", [], i % 2 == 0));
        }

        DeployElementViewModel card = await AddAsync(Project("shop"));
        card.UpdateSizeFromResize(520, 480, _h.Clock.UtcNow);
        (Window window, _) = await SmallCard.ShowAsync(card, "Light");
        await RunAsync(card.ConnectCommand);
        await HiddenDesktop.SettleAsync();
        TimeSpan open = await UiPause.LongestAsync(async () =>
        {
            await RunAsync(card.ShowIisCommand);
            await Eventually.TrueAsync(() => card.Iis!.Rows.Count > 600);
        });
        DeployIisView view = card.Iis!;
        TimeSpan group = await UiPause.LongestAsync(() => RunAsync(view.GroupChoices[1].Command!)), state = await UiPause.LongestAsync(() => RunAsync(view.GroupChoices[2].Command!));
        TimeSpan search = await UiPause.LongestAsync(async () =>
        {
            foreach (string text in new[] { "s", "site1", "site19", "" })
            {
                view.Search = text;
                await HiddenDesktop.SettleAsync();
            }
        });
        TimeSpan refresh = await UiPause.LongestAsync(async () =>
        {
            _iis.Sites[5] = _iis.Sites[5] with { State = IisRunState.Stopped };
            await RunAsync(card.RefreshCommand);
        });
        DeployIisList list = SmallCard.In<DeployIisList>(window).Single();
        TimeSpan all = await UiPause.LongestAsync(async () =>
        {
            list.SelectAll();
            await HiddenDesktop.SettleAsync();
        });
        Assert.True(view.HasSeveral);
        _iis.Taken();
        TimeSpan stop = await UiPause.LongestAsync(() => RunAsync(view.StopSelectedCommand));
        Assert.True(_iis.Taken().Length > 300);
        window.Close();
        output.WriteLine($"Longest pause: open {open.TotalMilliseconds:F0} ms, by pool {group.TotalMilliseconds:F0} ms, by state {state.TotalMilliseconds:F0} ms, search {search.TotalMilliseconds:F0} ms, refresh {refresh.TotalMilliseconds:F0} ms, select all {all.TotalMilliseconds:F0} ms, stop all {stop.TotalMilliseconds:F0} ms");
        Assert.All([open, group, state, search, refresh, all, stop], p => Assert.InRange(p, TimeSpan.Zero, UiPause.Allowed));
    });

    /// <summary>A domain that does not answer, and a change that takes long: the window goes on, and Cancel is there.</summary>
    [Fact]
    public void ASlowLogin_AndASlowChange_CanBeCancelled() => HiddenDesktop.Run(async () =>
    {
        FillIis();
        DeployElementViewModel card = await AddAsync(Project("shop"));
        (Window window, _) = await SmallCard.ShowAsync(card, "Light");
        await RunAsync(card.ConnectCommand);
        await RunAsync(card.ShowIisCommand);
        DeployIisView view = card.Iis!;
        await Eventually.TrueAsync(() => view.Rows.Count > 0);
        _iis.LoginGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        DeployIisRow row = view.Rows.Single(r => r is { Name: "shop", IsPool: true });
        TimeSpan pause = await UiPause.LongestAsync(async () =>
        {
            Task checking = RunAsync(row.BuildMenu().Single(a => a.Id == "iis.login").Command!);
            await Task.Delay(300);
            Assert.False(checking.IsCompleted);
            ((DeployPoolDetails)row.Details!).StopCheckCommand.Execute(null);
            await checking;
        });

        _iis.Slow = TimeSpan.FromSeconds(20);
        var pool = (DeployPoolDetails)row.Details!;
        await Eventually.TrueAsync(() => pool.HasSettings);
        pool.Idle = "3";
        Task setting = RunAsync(pool.SetCommand);
        await Eventually.TrueAsync(() => view.Works.Count == 1);
        Assert.Equal("Changing shop…", view.Works[0].Text);
        _iis.Slow = TimeSpan.Zero;
        view.Works[0].CancelCommand.Execute(null);
        await setting;
        Assert.Empty(view.Works);
        Assert.Empty(_iis.Taken());
        window.Close();
        Assert.InRange(pause, TimeSpan.Zero, UiPause.Allowed);
    });

    /// <summary>What to look at; saved when MASWADDA_TEST_PICTURES names a folder.</summary>
    [Fact]
    public void PicturesOfTheIisView() => HiddenDesktop.Run(async () =>
    {
        _iis.Logins[@"CORP\svc-mail"] = new(LoginOutcome.Refused, "This account is locked.");
        FillIis();
        _iis.Pools.Add(new("mail", IisRunState.Started, IisIdentity.ServiceAccount, @"CORP\svc-mail", [], false));
        foreach (string theme in new[] { "Light", "Dark" })
        {
            DeployElementViewModel card = await AddAsync(Project("Shop"));
            card.Title = "Company server";
            card.UpdateSizeFromResize(520, 500, _h.Clock.UtcNow);
            await RunAsync(card.ShowIisCommand);
            await PictureAsync(card, "iis-not-connected", theme);
            await RunAsync(card.ConnectCommand);
            DeployIisView view = card.Iis!;
            await Eventually.TrueAsync(() => view.Rows.Count > 0);
            await PictureAsync(card, "iis", theme);
            await PictureAsync(card, "iis-several", theme, w => SmallCard.In<DeployIisList>(w).Single() is var list ? () => view.Rows.Where(r => r.CanToggle).Take(3).ToList().ForEach(r => list.SelectedItems.Add(r)) : () => { });
            await RunAsync(view.CheckAllCommand);
            await PictureAsync(card, "iis-accounts", theme);
            ((DeployAccountChecks)view.Panel!).CloseCommand.Execute(null);
            await RunAsync(view.UnusedCommand);
            await PictureAsync(card, "iis-unused", theme);
            ((DeployUnusedPools)view.Panel!).CloseCommand.Execute(null);
            card.UpdateSizeFromResize(520, 640, _h.Clock.UtcNow);
            await RunAsync(view.GroupChoices[1].Command!);
            await PictureAsync(card, "iis-by-pool", theme);
            DeployIisRow pool = view.Rows.Single(r => r is { Name: "shop", IsPool: true });
            pool.ExpandCommand.Execute(null);
            await Eventually.TrueAsync(() => ((DeployPoolDetails)pool.Details!).HasSettings);
            ((DeployPoolDetails)pool.Details!).Idle = "0";
            await PictureAsync(card, "iis-pool-details", theme);
            await RunAsync(view.GroupChoices[2].Command!);
            await PictureAsync(card, "iis-by-state", theme);
            await RunAsync(view.GroupChoices[0].Command!);
            view.Rows.Single(r => r is { Name: "legacy", Kind: DeployIisKind.Site }).ExpandCommand.Execute(null);
            await PictureAsync(card, "iis-website-details", theme);
            card.Direction = FlowDirection.RightToLeft;
            await PictureAsync(card, "iis-arabic", theme);
            card.Direction = FlowDirection.LeftToRight;
            card.UpdateSizeFromResize(300, 500, _h.Clock.UtcNow);
            await PictureAsync(card, "iis-narrow", theme);
            await RemoveCardsAsync();
            _iis.Readiness = _iis.Readiness with { Connected = false };
            await _runs.RefreshAsync([]);
        }

        async Task PictureAsync(DeployElementViewModel card, string name, string theme, Func<Window, Action>? before = null)
        {
            (Window window, _) = await SmallCard.ShowAsync(card, theme);
            (window.Width, window.Height) = (card.Width + 60, card.Height + 90);
            window.Background = (Brush)window.FindResource("CanvasBackgroundBrush");
            await HiddenDesktop.SettleAsync();
            before?.Invoke(window)();
            await Task.Delay(400);
            CardPictures.Save((FrameworkElement)VisualTreeHelper.GetChild(window, 0), $"{name}-{theme}", 1.5);
            window.Close();
        }
    });

    /// <summary>The button beside the boxes of an account.</summary>
    [Fact]
    public Task CheckLogin_BesideTheBoxes() => InOwnProcessAsync(nameof(CheckLogin_BesideTheBoxes), async () =>
    {
        foreach (string theme in new[] { "Light", "Dark" })
        {
            System.Windows.Application.Current.Resources = ElementScreen.LoadResources(theme);
            var form = new DeployFormViewModel(DeployFormKind.Account, new IisPicture([], []), pool: new IisPool("shop", IisRunState.Started, IisIdentity.ServiceAccount, Service, [], true));
            form.Account.Checks = (_, _) => Task.FromResult(new AccountLogin(LoginOutcome.Wrong, "The account or its password is wrong."));
            var window = new DeployFormWindow(form) { Left = 0, Top = 0 };
            window.Show();
            await HiddenDesktop.SettleAsync();
            SmallCard.In<PasswordBox>(window).Single().Password = "typed";
            await HiddenDesktop.ClickAsync(SmallCard.In<Button>(window).Single(b => b.Content as string == "Check login"));
            Assert.Equal(("The account or its password is wrong.", false), (form.Account.LoginText, form.Account.IsCheckEnabled));
            CardPictures.Save((FrameworkElement)VisualTreeHelper.GetChild(window, 0), $"check-login-{theme}", 1.5);
            SmallCard.In<PasswordBox>(window).Single().Password = "typed again";
            Assert.True(form.Account.IsCheckEnabled);
            window.Close();
        }
    });

    // ---------------------------------------------------------------- helpers

    /// <summary>Three websites and five pools: made by cards and by others, running and stopped, used and not.</summary>
    private void FillIis()
    {
        _iis.Sites[0] = _iis.Sites[0] with { Applications = [_iis.Sites[0].Applications[0], new("/api", "DefaultAppPool", @"C:\api", false)] };
        _iis.Sites.Add(new("shop", IisRunState.Started, [new("http", "*", 8080, "")], [new("/", "shop", @"C:\Deployed\shop", true), new("/admin", "shop", @"C:\Deployed\admin", true)], true));
        _iis.Sites.Add(new("legacy", IisRunState.Started, [new("http", "*", 80, "intranet")], [new("/", "legacy", @"D:\legacy", false)], false));
        _iis.Pools.Add(new("legacy", IisRunState.Stopped, IisIdentity.ApplicationPool, "", ["legacy/"], false));
        _iis.Pools.Add(new("shop", IisRunState.Started, IisIdentity.ServiceAccount, Service, ["shop/", "shop/admin"], true));
        _iis.Pools.Add(new("old", IisRunState.Stopped, IisIdentity.NetworkService, "", [], true));
        _iis.Pools.Add(new("spare", IisRunState.Started, IisIdentity.ApplicationPool, "", [], true));
    }

    private async Task<(DeployElementViewModel Card, DeployIisView View)> ShowIisAsync()
    {
        FillIis();
        DeployElementViewModel card = await AddAsync(Project("site"));
        await RunAsync(card.ConnectCommand);
        await RunAsync(card.ShowIisCommand);
        await Eventually.TrueAsync(() => card.Iis!.Rows.Count > 0);
        _iis.Taken();
        return (card, card.Iis!);
    }

    private static string[] Said(DeployIisView view) => [.. view.Rows.Select(r => r.IsHeading ? $"{r.Name} {r.CountText}" : r.Label)];
}
