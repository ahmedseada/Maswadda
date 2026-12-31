using System.Windows.Media;
using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Maswadda.App.Controls;
using Maswadda.App.Elements;
using Maswadda.Application.Deploy;
using Maswadda.Application.Elements;
using Maswadda.Tests.Elements;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.Deploy;

/// <summary>
/// Every action of every line, by a real click on a real pad: that it can be found, that it does what it says, and that one which can't be
/// used says why. docs of the branch: each test is one kind of line.
/// </summary>
public sealed partial class DeployCardTests
{
    private const string NotConnected = "Connect to IIS first", NotThere = "Not deployed from this card";

    private Window _window = null!;

    private const string RemoveIt = "Remove from this card";
    private SpatialCanvasControl _padControl = null!;

    [Fact]
    public Task Clicks_OnAProject_ThatWasNeverDeployed() => InOwnProcessAsync(nameof(Clicks_OnAProject_ThatWasNeverDeployed), async () =>
    {
        DeployElementViewModel card = await ShowPadAsync(Project("new", versions: 0, source: Source("new")), Project("site"));
        DeployRow fresh = card.Rows[0];

        // Not connected: what needs IIS says so, on hover and in the menu.
        await RunAsync(card.RefreshCommand);
        Assert.Equal([("Publish or deploy", true, "Publish or deploy…"), ("Publish", true, "Publish"), ("Start", false, NotConnected), ("Restart", false, NotConnected), ("Open in the browser", false, NotConnected), ("Open its folder in IIS", false, NotConnected), ("Log", true, "Log"), ("Backup", true, "Backup"), (RemoveIt, true, RemoveIt)], await ButtonsAsync(0));
        Assert.Equal(
        [
            "Publish…", "- Deploy: It has no version yet. Publish it first.", "Publish and Deploy…", $"- Start: {NotConnected}", $"- Restart: {NotConnected}", $"- Open in the Browser: {NotConnected}", $"- Open Folder in IIS: {NotConnected}", "Log", "Backup", "Set Up", "- Environment Variables…: It has no version yet. Publish it first: its published files are scanned.", "Rename",
            "Choose Place…", $"- Application Pool…: {NotConnected}", "Publish Folder", "Open Folder", "Copy Path", $"- Copy Address: {NotConnected}", "Duplicate", "Clear Published", "Remove from This Card…"
        ], await MenuAsync(0));

        // The button and the first publish ask, in the card.
        await ClickAsync(0, "Publish or deploy");
        Assert.Equal((true, 0), (card.HasAsk, _publisher.Requests.Count));
        await ClickInCardAsync("Cancel");
        Assert.False(card.HasAsk);
        await PickAsync(0, "Publish…");
        Assert.Equal(DeployAct.Publish, card.Ask!.Act);
        await ClickAsync(SmallCard.In<Button>(_padControl).Single(b => b.IsVisible && b.DataContext == card.Ask && NameOf(b) == "Publish"));
        await Eventually.TrueAsync(() => fresh.Project.Versions.Count == 1 && !fresh.IsBusy);
        Assert.Equal((0, 0), (_iis.Connects, _iis.Taken().Length));
        await PickAsync(0, "Publish");
        await Eventually.TrueAsync(() => _publisher.Requests.Count == 2 && !fresh.IsBusy);
        Assert.False(card.HasAsk);

        // Place first, then deploy: it asks nothing again.
        await PickAsync(0, "Choose Place…");
        await Eventually.TrueAsync(() => fresh.Project.Target is not null);
        Assert.Equal((1, "Not deployed"), (_windows.Places.Count, fresh.StateText));
        Assert.Contains($"- Start: {NotThere}", await MenuAsync(0));
        await PickAsync(0, "Deploy");
        await Eventually.TrueAsync(() => fresh.StateText == "Running");
        Assert.Equal((1, "deploy new new/"), (_windows.Places.Count, _iis.Taken()[^1]));

        // What was added published has no question: its button deploys.
        Assert.StartsWith("Deploy the version of", (await ButtonsAsync(1))[0].Tip, StringComparison.Ordinal);
        await ClickAsync(1, "Publish or deploy");
        await Eventually.TrueAsync(() => card.Rows[1].StateText == "Running");
        await PickAsync(1, "New Version from a Folder…", () => _creation.Folder = null);
        Assert.Single(card.Rows[1].Project.Versions);
    });

    [Fact]
    public Task Clicks_OnAProject_ThatRuns() => InOwnProcessAsync(nameof(Clicks_OnAProject_ThatRuns), async () =>
    {
        DeployElementViewModel card = await ShowPadAsync(Project("shop", versions: 2, source: Source("shop")), Project("api", source: Source("api")));
        DeployRow row = card.Rows[0];
        await RunAsync(row.DeployCommand);
        _iis.Taken();
        List<string> opened = [];
        card.OpenAddress = opened.Add;

        Assert.Equal([("Publish or redeploy", true), ("Republish", true), ("Stop", true), ("Restart", true), ("Open in the browser", true), ("Open its folder in IIS", true), ("Log", true), ("Backup", true), (RemoveIt, true)], (await ButtonsAsync(0)).Select(b => (b.Name, b.IsEnabled)));
        await ClickAsync(0, "Stop");
        await Eventually.TrueAsync(() => row.StateText == "Stopped" && row.ToggleCommand.CanExecute(null));
        Assert.Contains("Redeploy…", await MenuAsync(0)); // also what IIS has already
        await ClickAsync(0, "Start");
        await Eventually.TrueAsync(() => row.StateText == "Running" && row.ToggleCommand.CanExecute(null));
        await ClickAsync(0, "Restart");
        await Eventually.TrueAsync(() => _iis.Calls.Count == 3 && row.ToggleCommand.CanExecute(null));
        Assert.Equal(["stop site shop", "start site shop", "recycle pool shop"], _iis.Taken());
        await PickAsync(0, "Stop");
        await Eventually.TrueAsync(() => row.StateText == "Stopped" && row.ToggleCommand.CanExecute(null));
        await PickAsync(0, "Start");
        await Eventually.TrueAsync(() => row.StateText == "Running" && row.ToggleCommand.CanExecute(null));
        await PickAsync(0, "Restart");
        await Eventually.TrueAsync(() => _iis.Calls.Count == 3 && row.ToggleCommand.CanExecute(null));
        _iis.Taken();

        await ClickAsync(0, "Open in the browser");
        await PickAsync(0, "Open in the Browser");
        Assert.Equal([row.Address, row.Address], opened);
        _iis.Folder = _folder;
        await HiddenDesktop.HoverAsync(Lines()[0]);
        CardPictures.Save((FrameworkElement)VisualTreeHelper.GetChild(_window, 0), "deploy-row-buttons", 1.5);
        await ClickAsync(0, "Open its folder in IIS");
        await Eventually.TrueAsync(() => _h.Shell.OpenedPaths.Contains(_folder));
        _iis.Folder = null; // IIS lost it: the card says so
        await PickAsync(0, "Open Folder in IIS");
        await Eventually.TrueAsync(() => card.Notice?.Contains("Its folder is not there.", StringComparison.Ordinal) == true);
        Assert.Equal(["see shop/", "see shop/"], _iis.Taken());
        await PickAsync(0, "Copy Address");
        await Eventually.TrueAsync(() => _h.Clipboard.LastSetText == row.Address);
        await PickAsync(0, "Copy Path");
        await Eventually.TrueAsync(() => _h.Clipboard.LastSetText == row.Project.Source);

        foreach (bool isMenu in new[] { false, true })
        {
            await (isMenu ? PickAsync(0, "Log") : ClickAsync(0, "Log"));
            Assert.True(card.ShowsLog);
            await ClickInCardAsync("‹ Back");
            await (isMenu ? PickAsync(0, "Backup") : ClickAsync(0, "Backup"));
            Assert.True(card.ShowsBackup);
            await ClickInCardAsync("‹ Back");
            Assert.True(card.ShowsProjects);
        }

        await PickAsync(0, "Publish and Deploy");
        await Eventually.TrueAsync(() => _publisher.Requests.Count == 1 && row.Project.Versions.Count == 1 && row.Newest!.Id == row.Live && row.ToggleCommand.CanExecute(null));
        Assert.Equal(["deploy shop shop/"], _iis.Taken());
        _windows.Place = w => w.Port = "8099";
        await PickAsync(0, "Move…");
        await Eventually.TrueAsync(() => row.Installed!.Target.Port == 8099 && row.ToggleCommand.CanExecute(null));
        _iis.Taken();

        await PickAsync(0, "Duplicate");
        await Eventually.TrueAsync(() => card.Rows.Count == 3);
        Assert.Equal("shop copy", card.Rows[1].Name);
        await PickAsync(1, "Remove from This Card…");
        await Eventually.TrueAsync(() => card.Rows.Count == 2);
        Assert.Empty(_iis.Taken());
        await PickAsync(0, "Remove from IIS…");
        await Eventually.TrueAsync(() => row.StateText == "Not deployed");
        Assert.Equal(["remove shop"], _iis.Taken());
        Assert.Equal(2, card.Rows.Count);
    });

    [Fact]
    public Task Clicks_OnTheNameAndTheSetup_AndTheKeyboard() => InOwnProcessAsync(nameof(Clicks_OnTheNameAndTheSetup_AndTheKeyboard), async () =>
    {
        _publisher.Choices = _publisher.Choices with { Environments = ["production", "staging"] };
        DeployElementViewModel card = await ShowPadAsync(Project("shop", source: Source("shop")), Project("api", source: Source("api")));
        DeployRow row = card.Rows[0];

        // One click opens the setup, as on the Environment card; a double click takes the name for typing.
        await HiddenDesktop.ClickAsync(NameOf(0));
        Assert.Equal((true, false), (row.IsExpanded, row.IsRenaming));
        await Task.Delay(600); // two quick clicks are a double click
        await HiddenDesktop.ClickAsync(NameOf(0));
        Assert.False(row.IsExpanded);
        await Task.Delay(600);
        await HiddenDesktop.DoubleClickAsync(NameOf(0));
        await Eventually.TrueAsync(() => Keyboard.FocusedElement is DeployNameBox);
        await HiddenDesktop.TypeAsync(_window, "Web");
        await RunAsync(card.RefreshCommand); // a look in the background must not take away what is typed
        Assert.Equal(("Web", "shop"), (((DeployNameBox)Keyboard.FocusedElement).Text, row.Name));
        await HiddenDesktop.PressAsync(_window, Key.Enter);
        await Eventually.TrueAsync(() => row.Name == "Web");
        await HiddenDesktop.TypeAsync(_window, "api"); // taken
        await HiddenDesktop.PressAsync(_window, Key.Enter);
        await Eventually.TrueAsync(() => card.Notice?.Contains("already", StringComparison.Ordinal) == true);
        await HiddenDesktop.PressAsync(_window, Key.Escape);
        Assert.Equal(("Web", true), (((DeployNameBox)Keyboard.FocusedElement).Text, row.IsExpanded));

        // Each field of the setup.
        await Eventually.TrueAsync(() => row.HasEnvironments);
        await HiddenDesktop.ClickAsync(InSetup("Environment"));
        await ChooseAsync("staging");
        await Eventually.TrueAsync(() => row.Project.Environment == "staging");
        _creation.Folder = Out;
        await HiddenDesktop.ClickAsync(InSetup("Publish folder"));
        await ChooseAsync("A folder of its own…");
        await Eventually.TrueAsync(() => row.FolderPath == Out);
        await HiddenDesktop.ClickAsync(InSetup("Place in IIS"));
        await Eventually.TrueAsync(() => row.Project.Target is not null);
        Assert.Equal((false, NotThere), (InSetup("Account…").IsEnabled, InSetup("Account…").ToolTip));
        await RunAsync(row.DeployCommand);
        _windows.Form = f => f.Account.Choice = DeployIdentityChoice.All.First(c => c.Identity == IisIdentity.NetworkService);
        await HiddenDesktop.ClickAsync(InSetup("Account…"));
        await Eventually.TrueAsync(() => _iis.Calls.Contains("account Web NetworkService") && row.ToggleCommand.CanExecute(null));
        _creation.Folder = Source("moved");
        await HiddenDesktop.ClickAsync(InSetup("Project folder"));
        await Eventually.TrueAsync(() => row.Project.Source == _creation.Folder);

        // The keyboard on the name: F2 as elsewhere in Windows, Alt and the arrows move the row, Enter opens and closes.
        ((Button)NameOf(0)).Focus();
        await HiddenDesktop.PressAsync(_window, Key.Enter);
        Assert.False(row.IsExpanded);
        await HiddenDesktop.PressAsync(_window, Key.F2);
        await Eventually.TrueAsync(() => Keyboard.FocusedElement is DeployNameBox && row.IsExpanded);
        ((Button)NameOf(0)).Focus();
        await HiddenDesktop.PressAsync(_window, Key.Down, withAlt: true);
        await Eventually.TrueAsync(() => card.Rows[1] == row);
        await Eventually.TrueAsync(() => Lines().Length == 2);
        await PickAsync(1, "Close Setup");
        Assert.False(row.IsExpanded);
        await PickAsync(1, "Rename");
        await Eventually.TrueAsync(() => row.IsExpanded && Keyboard.FocusedElement is DeployNameBox);
    });

    [Fact]
    public Task Clicks_WhileItIsPublishedOrDeployed_AfterAFailure_AndWhenHeld() => InOwnProcessAsync(nameof(Clicks_WhileItIsPublishedOrDeployed_AfterAFailure_AndWhenHeld), async () =>
    {
        DeployElementViewModel card = await ShowPadAsync(Project("shop", source: Source("shop")), Project("site"));
        DeployRow row = card.Rows[0];
        await RunAsync(row.DeployCommand);
        _iis.Taken();
        _publisher.Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await PickAsync(0, "Publish");
        await Eventually.TrueAsync(() => row.IsBusy);
        await HiddenDesktop.SettleAsync();
        Assert.Equal([("Cancel", true), ("Log", true)], (await ButtonsAsync(0)).Select(b => (b.Name, b.IsEnabled)));
        string[] busy = await MenuAsync(0);
        Assert.Equal("Cancel", busy[0]);
        const string why = ": It is being published";
        Assert.All(["Publish", "Redeploy…", "Publish and Deploy", "Stop", "Restart", "Move…", "Application Pool…", "Remove from IIS…", "Remove from This Card…"], a => Assert.Contains($"- {a}{why}", busy));
        Assert.All(["Open in the Browser", "Log", "Backup", "Set Up", "Rename", "Duplicate"], a => Assert.Contains(a, busy)); // what runs is still there
        await ClickInCardAsync("Cancel");
        await Eventually.TrueAsync(() => !row.IsBusy);
        Assert.Null(row.Reason);

        // The reason of a failure is one click away, and the actions are back.
        _publisher.Gate = null;
        _publisher.Fails = new DeployException("The build failed: Shop.cs(3,1) CS1002.");
        await PickAsync(0, "Publish");
        await Eventually.TrueAsync(() => row.StateText == "Publish failed");
        await HiddenDesktop.ClickAsync(SmallCard.In<TextBlock>(Lines()[0]).Single(t => t.Text == "Publish failed"));
        Assert.True(row.ShowsReason);
        _publisher.Fails = null;
        await PickAsync(0, "Publish");
        await Eventually.TrueAsync(() => row.StateText == "Running" && row.HasNew);

        // It is held by somebody else: no menu of the line, no button, and each says why.
        bool wasHeld = card.IsHeld;
        card.HeldBy = "Sam";
        await Eventually.TrueAsync(() => card.IsHeld != wasHeld && !card.CanUse);
        await HiddenDesktop.SettleAsync();
        Assert.All((await ButtonsAsync(0)).Where(b => b.Name is "Publish or deploy" or "Publish or redeploy" or "Republish" or "Stop" or "Restart" or RemoveIt), b => Assert.Equal((false, "The card can't be changed now"), (b.IsEnabled, b.Tip)));
        Assert.Empty(row.BuildMenu());
    });

    [Fact]
    public Task Clicks_OnWebsitesPoolsAndTheBackup() => InOwnProcessAsync(nameof(Clicks_OnWebsitesPoolsAndTheBackup), async () =>
    {
        DeployElementViewModel card = await ShowPadAsync(Project("shop", source: Source("shop")), Project("api"));
        DeployRow row = card.Rows[0];
        await RunAsync(row.DeployCommand);
        _windows.Place = w => (w.IsDefaultSite, w.Path) = (true, "/api");
        await RunAsync(card.Rows[1].DeployCommand);
        List<string> opened = [];
        card.OpenAddress = opened.Add;

        // The backup, after a second deploy.
        await RunAsync(row.PublishAndDeployCommand);
        await ClickAsync(0, "Backup");
        await HiddenDesktop.SettleAsync();
        Assert.Equal(2, BackupLines().Length);
        Assert.Equal(["Redeploy"], SmallCard.In<Button>(BackupLines()[0]).Where(b => b.IsVisible).Select(NameOf));
        Assert.Equal(["Restore", "Delete the backup"], SmallCard.In<Button>(BackupLines()[1]).Where(b => b.IsVisible).Select(NameOf));
        string first = row.Installed!.Backup!;
        _iis.Taken();
        await ClickAsync(SmallCard.In<Button>(BackupLines()[1]).First(b => b.IsVisible));
        await Eventually.TrueAsync(() => row.Live == first && BackupLines().Length == 3 && card.Backup!.Rows[2].DeleteCommand!.CanExecute(null));
        Assert.Equal([$"switch {first}"], _iis.Taken());
        await HiddenDesktop.SettleAsync();
        await HiddenDesktop.RightClickAsync(BackupLines()[2]);
        Assert.Equal(["Restore", "Delete…"], TakeMenu());
        await HiddenDesktop.RightClickAsync(BackupLines()[1]);
        Assert.Equal(["Deploy"], TakeMenu());
        await HiddenDesktop.RightClickAsync(BackupLines()[2]);
        await ChooseAsync("Restore");
        await Eventually.TrueAsync(() => row.Live != first && BackupLines().Length == 2 && card.Backup!.Rows[1].DeleteCommand!.CanExecute(null));
        await HiddenDesktop.SettleAsync();
        await ClickAsync(SmallCard.In<Button>(BackupLines()[1]).Single(b => NameOf(b) == "Delete the backup"));
        await Eventually.TrueAsync(() => BackupLines().Length == 1 && row.Installed!.Backup is null);
        await ClickInCardAsync("‹ Back");

        // The websites and pools: a click on the switch, then every entry of every menu.
        await ClickInCardAsync("IIS");
        await Eventually.TrueAsync(() => card.Iis!.Rows.Any(r => r is { Name: "shop", IsPool: true }));
        await HiddenDesktop.SettleAsync();
        _iis.Taken();
        await IisClickAsync(DeployIisKind.Site, "shop", "Stop", "stop site shop");
        await IisClickAsync(DeployIisKind.Site, "shop", "Start", "start site shop");
        await IisClickAsync(DeployIisKind.Pool, "shop", "Recycle", "recycle pool shop");
        await IisClickAsync(DeployIisKind.Pool, "shop", "Stop", "stop pool shop");
        await IisClickAsync(DeployIisKind.Pool, "shop", "Start", "start pool shop");

        Assert.Equal(["Stop", "Open in the Browser", "Open Folder", "Addresses…", "Application Pool…", "Remove from IIS…", "Delete…"], await IisMenuAsync(DeployIisKind.Site, "shop"));
        Assert.Equal(["Open in the Browser", "Open Folder", "Application Pool…", "Remove from IIS…"], await IisMenuAsync(DeployIisKind.Application, "/api"));
        Assert.Equal(["Stop", "Recycle", "Account…", "Settings", "- Delete…: shop uses it"], await IisMenuAsync(DeployIisKind.Pool, "shop"));
        Assert.Contains("Folder…", await IisMenuAsync(DeployIisKind.Site, "Default Web Site"));

        await IisPickAsync(DeployIisKind.Site, "shop", "Open in the Browser");
        await IisPickAsync(DeployIisKind.Application, "/api", "Open in the Browser");
        Assert.Equal(["http://localhost:8080", "http://localhost/api"], opened);
        _windows.Form = f => f.Bindings = "8077";
        await IisPickAsync(DeployIisKind.Site, "shop", "Addresses…", "bindings shop http::8077");
        _dialogs.Pick = "DefaultAppPool";
        await IisPickAsync(DeployIisKind.Site, "shop", "Application Pool…", "pool of shop/ DefaultAppPool");
        await IisPickAsync(DeployIisKind.Application, "/api", "Application Pool…", "pool of Default Web Site/api DefaultAppPool");
        _creation.Folder = Out;
        await IisPickAsync(DeployIisKind.Site, "Default Web Site", "Folder…", "folder Default Web Site/");
        _windows.Form = f => f.Account.Choice = DeployIdentityChoice.All.First(c => c.Identity == IisIdentity.NetworkService);
        await IisPickAsync(DeployIisKind.Pool, "shop", "Account…", "account shop NetworkService");
        await IisPickAsync(DeployIisKind.Pool, "shop", "Stop", "stop pool shop");
        await IisPickAsync(DeployIisKind.Pool, "shop", "Recycle", "recycle pool shop");
        _windows.Form = f => (f.Name, f.Port) = ("extra", "8066");
        await ClickInCardAsync("New");
        await ChooseAsync("Website…");
        await Eventually.TrueAsync(() => _iis.Calls.Contains("create site extra 8066 extra"));
        _windows.Form = f => f.Name = "more";
        await ClickInCardAsync("New");
        await ChooseAsync("Application Pool…");
        await Eventually.TrueAsync(() => _iis.Calls.Contains("create pool more ApplicationPool") && card.Iis!.Rows.Any(r => r is { Name: "more" }));
        _iis.Taken();
        await IisPickAsync(DeployIisKind.Pool, "more", "Delete…", "delete pool more");
        await IisPickAsync(DeployIisKind.Application, "/api", "Remove from IIS…", "remove api");
        await IisPickAsync(DeployIisKind.Site, "shop", "Delete…", "delete site shop");
        await ClickInCardAsync("‹ Back");
        Assert.True(card.ShowsProjects);

        DeployRowPanel[] BackupLines() => [.. SmallCard.In<DeployRowPanel>(_padControl).Where(l => l.IsVisible && l.DataContext is DeployBackupRow)];

        async Task IisClickAsync(DeployIisKind kind, string name, string button, string call)
        {
            DeployRowPanel line = await IisLineAsync(kind, name);
            await ClickAsync(SmallCard.In<Button>(line).Single(b => b.IsVisible && NameOf(b) == button));
            await DoneAsync(call);
        }

        async Task IisPickAsync(DeployIisKind kind, string name, string item, string? call = null)
        {
            await HiddenDesktop.RightClickAsync(await IisLineAsync(kind, name));
            await ChooseAsync(item);
            await (call is null ? HiddenDesktop.SettleAsync() : DoneAsync(call));
        }

        async Task DoneAsync(string call)
        {
            await Eventually.TrueAsync(() => _iis.Calls.Contains(call));
            await RunAsync(card.RefreshCommand);
            await HiddenDesktop.SettleAsync();
            Assert.Equal([call], _iis.Taken());
        }

        async Task<string[]> IisMenuAsync(DeployIisKind kind, string name)
        {
            await HiddenDesktop.RightClickAsync(await IisLineAsync(kind, name));
            return TakeMenu();
        }
    });

    /// <summary>A narrow card keeps the name: what has no room is in the menu.</summary>
    [Fact]
    public Task Clicks_OnANarrowCard_AndTheButtonsOfTheCard() => InOwnProcessAsync(nameof(Clicks_OnANarrowCard_AndTheButtonsOfTheCard), async () =>
    {
        DeployElementViewModel card = await ShowPadAsync(Project("A project with quite a long name", source: Source("shop")), Project("api", source: Source("api")));
        await RunAsync(card.Rows[0].DeployCommand);
        card.UpdateSizeFromResize(300, 420, _h.Clock.UtcNow);
        await HiddenDesktop.SettleAsync();
        Assert.Equal(["Publish or redeploy", "Stop", "Log"], (await ButtonsAsync(0)).Select(b => b.Name));
        Assert.All(new[] { 0, 1 }, i => Assert.True(NameOf(i).ActualWidth >= 60, $"{NameOf(i).ActualWidth}"));
        Assert.Contains("Backup", await MenuAsync(0));

        card.UpdateSizeFromResize(480, 420, _h.Clock.UtcNow);
        await HiddenDesktop.SettleAsync();
        _iis.Taken();
        await ClickInCardAsync("■  Stop all");
        await Eventually.TrueAsync(() => card.Rows[0].StateText == "Stopped" && card.StartAllCommand.CanExecute(null));
        await ClickInCardAsync("▶  Start all");
        await Eventually.TrueAsync(() => card.Rows[0].StateText == "Running");
        await ClickAsync(SmallCard.In<Button>(_padControl).Single(b => b.IsVisible && NameOf(b) == "Publish or deploy" && b.DataContext == card));
        Assert.Equal(2, card.Ask!.Items.Count);
        await ClickAsync(SmallCard.In<Button>(_padControl).Single(b => b.IsVisible && NameOf(b) == "What the button does"));
        await ChooseAsync("Publish and deploy");
        Assert.Equal(("Publish and deploy", 0), (card.Ask.ActText, _publisher.Requests.Count));
        await HiddenDesktop.ClickAsync(SmallCard.In<CheckBox>(_padControl).First(c => c.IsVisible && c.DataContext is DeployAskItem));
        Assert.False(card.Ask.Items[0].IsChecked);
        await ClickInCardAsync("Publish and deploy");
        await Eventually.TrueAsync(() => card.Rows[1].StateText == "Running" && !card.Rows[1].IsBusy);
        Assert.Single(_publisher.Requests);

        (_creation.Folder, _creation.File) = (Source("third"), Source("fourth"));
        await ClickInCardAsync("+ Add project");
        await ChooseAsync("Folder…");
        await Eventually.TrueAsync(() => card.Rows.Count == 3);
        await ClickInCardAsync("+ Add project");
        await ChooseAsync("Project File…");
        await Eventually.TrueAsync(() => card.Rows.Count == 4);
        Assert.Equal((false, 1), (card.HasAsk, _publisher.Requests.Count));
        _creation.Folder = Out;
        await PickAsync(3, "Publish Folder", then: "A folder of its own…");
        await Eventually.TrueAsync(() => card.Rows[3].FolderPath == Out);
        await ClickInCardAsync("Publish all");
        await Eventually.TrueAsync(() => _publisher.Requests.Count == 5 && card.Rows.All(r => !r.IsBusy && r.Newest is not null));
        Assert.False(card.HasAsk);
    });

    /// <summary>With the card selected, as it is after a click: Delete is for the line, and never reaches the card.</summary>
    [Fact]
    public Task Clicks_ToRemoveAProject() => InOwnProcessAsync(nameof(Clicks_ToRemoveAProject), async () =>
    {
        DeployElementViewModel card = await ShowPadAsync(Project("a", source: Source("a")), Project("b"), Project("c"), Project("d"));
        _window.PreviewKeyDown += (_, e) => // as the windows of the app do
        {
            if (CardLinePanel.TakesKey(e.Key, Keyboard.Modifiers, e.IsRepeat))
            {
                e.Handled = true;
            }
            else if (e.Key == Key.Delete)
            {
                _h.Board.DeleteSelectedCommand.Execute(null);
            }
        };
        card.IsSelected = true;
        await HiddenDesktop.HoverAsync(Lines()[1]);
        CardPictures.Save((FrameworkElement)VisualTreeHelper.GetChild(_window, 0), "deploy-remove", 1.5);
        _dialogs.Accept = false;
        await ClickAsync(1, RemoveIt);
        Assert.Contains("IIS and the publish folder are not touched", Assert.Single(_dialogs.Asked), StringComparison.Ordinal);
        Assert.Equal(4, card.Rows.Count);
        _dialogs.Accept = true;
        await ClickAsync(1, RemoveIt);
        await NamesAsync("a", "c", "d");
        await HiddenDesktop.PressAsync(_window, Key.Delete); // the next line has the keyboard
        await NamesAsync("a", "d");
        await HiddenDesktop.PressAsync(_window, Key.Delete);
        await NamesAsync("a");

        // Nothing is removed while it is published, and the card says why. The setup has it too.
        await HiddenDesktop.ClickAsync(NameOf(0));
        _publisher.Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        card.Rows[0].PublishCommand.Execute(null);
        await Eventually.TrueAsync(() => card.Rows[0].IsBusy);
        await HiddenDesktop.SettleAsync();
        Assert.Equal((false, "It is being published"), (InSetup("Remove…").IsEnabled, InSetup("Remove…").ToolTip));
        ((Button)NameOf(0)).Focus();
        await HiddenDesktop.PressAsync(_window, Key.Delete);
        Assert.Equal((1, "a: It is being published"), (card.Rows.Count, card.Notice));
        _publisher.Gate.SetResult();
        await Eventually.TrueAsync(() => !card.Rows[0].IsBusy);
        await HiddenDesktop.SettleAsync();
        await Eventually.TrueAsync(() => InSetup("Remove…").IsEnabled);
        InSetup("Remove…").BringIntoView();
        await HiddenDesktop.SettleAsync();
        await ClickAsync((Button)InSetup("Remove…"));
        await Eventually.TrueAsync(() => card.Rows.Count == 0);
        Assert.Contains(card, _h.Board.Items);
        Assert.Empty(_iis.Taken());
        Assert.True(await _h.Board.UndoAsync());
        Assert.Equal("a", Assert.Single(Card(card.Id).Rows).Name);

        async Task NamesAsync(params string[] names)
        {
            await Eventually.TrueAsync(() => card.Rows.Select(r => r.Name).SequenceEqual(names) && Keyboard.FocusedElement is Button { IsVisible: true });
            Assert.Contains(card, _h.Board.Items);
        }
    });

    [Fact]
    public Task Clicks_OnWhatAnotherCardDeployed() => InOwnProcessAsync(nameof(Clicks_OnWhatAnotherCardDeployed), async () =>
    {
        DeployElementViewModel first = await AddAsync(Project("Hello API"));
        await RunAsync(first.Rows[0].DeployCommand);
        Guid there = first.Rows[0].Project.Id;
        await RemoveCardsAsync();
        DeployElementViewModel card = await ShowPadAsync(Project("Hello API"), Project("other"));
        await RunAsync(card.RefreshCommand);
        await HiddenDesktop.SettleAsync();
        string opened = "";
        card.OpenAddress = a => opened = a;
        Assert.Contains(("Start", false, NotThere), await ButtonsAsync(0));
        await ClickAsync(0, "Open in the browser");
        Assert.Equal(card.Rows[0].OpenTip, "Open " + opened);
        Assert.Contains("Use This One…", await MenuAsync(0));
        Assert.DoesNotContain("Use This One…", await MenuAsync(1));
        _iis.Taken();
        _dialogs.Accept = false;
        await PickAsync(0, "Use This One…");
        Assert.NotEqual(there, card.Rows[0].Project.Id);
        _dialogs.Accept = true;
        await ClickInCardAsync("Use this one…");
        await Eventually.TrueAsync(() => card.Rows[0].StateText == "Running");
        Assert.Equal((there, 0), (card.Rows[0].Project.Id, _iis.Taken().Length));
        await ClickAsync(0, "Stop");
        await Eventually.TrueAsync(() => card.Rows[0].StateText == "Stopped");
    });

    // ---------------------------------------------------------------- the real pad

    /// <summary>It needs the app's resources, and a process can have one app only.</summary>
    private async Task InOwnProcessAsync(string test, Func<Task> work)
    {
        if (Environment.GetEnvironmentVariable(OwnProcess) == "1")
        {
            HiddenDesktop.Run(async () =>
            {
                _ = new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown, Resources = ElementScreen.LoadResources("Light") };
                try
                {
                    await work();
                }
                finally
                {
                    _window?.Close();
                    await DisposeAsync(); // on the thread of the pad
                }
            });
            return;
        }

        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (string argument in new[] { "test", typeof(DeployCardTests).Assembly.Location, "--filter", "FullyQualifiedName~" + test })
        {
            start.ArgumentList.Add(argument);
        }

        start.Environment[OwnProcess] = "1";
        using Process process = Process.Start(start)!;
        Task<string> errors = process.StandardError.ReadToEndAsync();
        string said = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0, said + await errors);
    }

    private async Task<DeployElementViewModel> ShowPadAsync(params DeployProject[] projects)
    {
        DeployElementViewModel card = await AddAsync(projects);
        card.UpdateSizeFromResize(480, 560, _h.Clock.UtcNow);
        _padControl = new SpatialCanvasControl { DataContext = _h.Board };
        _window = new Window { Content = _padControl, Left = 0, Top = 0, Width = 1000, Height = 800, WindowStyle = WindowStyle.None, ShowInTaskbar = false };
        _window.Show();
        _window.Activate();
        await Eventually.TrueAsync(() => Lines().Length == projects.Length);
        await HiddenDesktop.SettleAsync();
        return card;
    }

    private DeployRowPanel[] Lines() => [.. SmallCard.In<DeployRowPanel>(_padControl).Where(l => l.IsVisible)];

    /// <summary>The line, scrolled to.</summary>
    private async Task<DeployRowPanel> IisLineAsync(DeployIisKind kind, string name)
    {
        // The list draws only the lines that can be seen.
        DeployIisList list = SmallCard.In<DeployIisList>(_padControl).Single();
        DeployIisRow row = list.Items.OfType<DeployIisRow>().Single(r => r.Kind == kind && r.Name == name);
        list.ScrollIntoView(row);
        await HiddenDesktop.SettleAsync();
        return Lines().Single(l => l.DataContext == row);
    }

    /// <summary>The button with the name in it.</summary>
    private FrameworkElement NameOf(int line) => SmallCard.In<Button>(Lines()[line]).Single(b => AutomationProperties.GetHelpText(b) == "Opens the setup");

    private FrameworkElement InSetup(string name) => SmallCard.In<Button>(_padControl).Single(b => b.IsVisible && b.DataContext is DeployRow { IsExpanded: true } && NameOf(b) == name && !SmallCard.In<DeployRowPanel>(_padControl).Any(p => p.IsAncestorOf(b)));

    private static string NameOf(Button button) => AutomationProperties.GetName(button) is { Length: > 0 } name ? name : button.Content as string ?? string.Empty;

    /// <summary>The buttons that the mouse brings, in their order; each must be drawn.</summary>
    private async Task<(string Name, bool IsEnabled, string? Tip)[]> ButtonsAsync(int line)
    {
        await HiddenDesktop.HoverAsync(Lines()[line]);
        return [.. SmallCard.In<Button>(Lines()[line]).Where(b => b.IsVisible && AutomationProperties.GetHelpText(b).Length == 0).Select(b =>
        {
            Assert.True(b.Parent is not StackPanel { Opacity: < 1 }, $"{NameOf(b)} is not drawn.");
            return (NameOf(b), b.IsEnabled, b.ToolTip as string);
        })];
    }

    private async Task ClickAsync(int line, string button)
    {
        await HiddenDesktop.HoverAsync(Lines()[line]);
        await ClickAsync(SmallCard.In<Button>(Lines()[line]).Single(b => b.IsVisible && NameOf(b) == button));
    }

    private Task ClickInCardAsync(string button) => ClickAsync(SmallCard.In<Button>(_padControl).Single(b => b is { IsVisible: true, IsEnabled: true } && NameOf(b) == button));

    private static async Task ClickAsync(Button button)
    {
        bool isClicked = false;
        button.AddHandler(Button.ClickEvent, new RoutedEventHandler((_, _) => isClicked = true), handledEventsToo: true);
        await HiddenDesktop.ClickAsync(button);
        Assert.True(isClicked, $"The click did not reach {NameOf(button)}.");
    }

    private static MenuItem[] Items() => [.. OpenMenus().SelectMany(m => SmallCard.In<MenuItem>(m)).Where(i => i.IsVisible)];

    private static ContextMenu[] OpenMenus() => [.. PresentationSource.CurrentSources.OfType<PresentationSource>().Select(s => s.RootVisual).OfType<DependencyObject>().SelectMany(SmallCard.In<ContextMenu>).Where(m => m.IsOpen)];

    private static string TextOf(MenuItem item) => item.Header as string ?? SmallCard.In<TextBlock>(item).FirstOrDefault()?.Text ?? string.Empty;

    private async Task<string[]> MenuAsync(int line)
    {
        await HiddenDesktop.RightClickAsync(Lines()[line]);
        return TakeMenu();
    }

    /// <summary>What the open menu says, and closes it: "- Deploy: why not" for what can't be used.</summary>
    private static string[] TakeMenu()
    {
        string[] items = [.. Items().Select(i => i.IsEnabled ? TextOf(i) : $"- {TextOf(i)}: {i.ToolTip as string ?? (i.ToolTip as ToolTip)?.Content}")];
        foreach (ContextMenu menu in OpenMenus())
        {
            menu.IsOpen = false;
        }

        return items;
    }

    /// <summary>Clicks an entry of the open menu.</summary>
    private static async Task ChooseAsync(string text)
    {
        MenuItem? item = Items().SingleOrDefault(i => TextOf(i) == text);
        Assert.True(item is not null, $"{text} is not in the menu: {string.Join(", ", Items().Select(TextOf))}");
        Assert.True(item.IsEnabled, $"{text} is disabled: {item.ToolTip}");
        bool isClicked = false;
        item.AddHandler(MenuItem.ClickEvent, new RoutedEventHandler((_, _) => isClicked = true), handledEventsToo: true);
        await HiddenDesktop.ClickAsync(item);
        Assert.True(isClicked || item.HasItems, $"The click did not reach {text}.");
    }

    private async Task PickAsync(int line, string item, Action? before = null, string? then = null)
    {
        before?.Invoke();
        await HiddenDesktop.RightClickAsync(Lines()[line]);
        await ChooseAsync(item);
        if (then is not null)
        {
            await ChooseInnerAsync(then);
        }
    }

    /// <summary>Clicks an entry of the menu that opened in the menu.</summary>
    private static async Task ChooseInnerAsync(string text)
    {
        MenuItem sub = null!;
        await Eventually.TrueAsync(() => (sub = PresentationSource.CurrentSources.OfType<PresentationSource>().Select(s => s.RootVisual).OfType<DependencyObject>().SelectMany(SmallCard.In<MenuItem>).FirstOrDefault(i => i.IsVisible && TextOf(i) == text)!) is not null);
        await HiddenDesktop.ClickAsync(sub);
    }
}
