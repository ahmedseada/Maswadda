using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using Maswadda.App.Actions;
using Maswadda.App.Elements;
using Maswadda.Tests.Elements;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.Deploy;

/// <summary>
/// The look of the Deploy card's pipelines and map, drawn from the app's own templates with made-up apps. It says nothing about what the
/// card does. MASWADDA_TEST_PICTURES names the folder for the pictures; without it nothing is drawn.
/// </summary>
[Trait("Category", "Integration")]
[Collection(PauseTests.Name)]
public sealed class DeployDesign
{
    private const string Violet = "#A98BE0", Amber = "#D9A03F", Grey = "#7D8590";

    public sealed record Stop(string Text, string Detail, DeployTone Tone = DeployTone.None, bool IsNew = false, bool IsOpen = false, string Tip = "", string FullName = "");

    public sealed record Way(string Text, DeployWayState State = DeployWayState.Quiet, string Tip = "", bool IsOnly = false, string FullName = "");

    public sealed record Trouble(DeployPlaceInLine At, string Text, string? Fix, params ActionDescriptor[] Others);

    public sealed record Fact(string Label, string Value, bool CanChange = true, params ActionDescriptor[] Actions);

    public sealed record App(string Name, Stop Source, Way Publish, Stop Published, Way Deploy, Stop Live)
    {
        public DeployTone Tone => Live.Tone;

        public bool HasSource { get; init; } = true;

        public bool IsUp { get; init; } = true;

        public bool IsBusy { get; init; }

        public bool IsPointedAt { get; init; }

        public bool IsSelected { get; init; }

        public string Step { get; init; } = "";

        public string Took { get; init; } = "";

        public string ToggleText => IsUp ? "Stop" : "Start";

        public Trouble? Trouble { get; init; }

        public DeployPlaceInLine OpenStop { get; init; }

        public Fact[]? Facts { get; init; }
    }

    public sealed record Top(string UpdateText, bool HasUpdates, bool IsMap = false, string? ChosenText = null);

    public sealed record Note(string Text, string Act);

    public sealed record Apps(App[] Needing, App[] Calm)
    {
        public App[] Stopped { get; init; } = [];

        public bool HasSearch { get; init; }

        public string Search { get; init; } = "";

        public string? CalmText => Calm.Length == 0 || Needing.Length + Stopped.Length == 0 ? null : $"{Calm.Length} up to date";
    }

    public sealed record UpdateRow(string Name, string Why, bool Publishes, bool Deploys, bool IsWarning = false, bool HasSource = true);

    public sealed record Update(string Title, string DoText, string RestText, bool? PublishesAll, bool? DeploysAll, params UpdateRow[] Rows);

    public sealed record Tile(string Name, string Path, DeployTone Tone, bool IsGhost = false, bool IsLeaving = false);

    public sealed record Pool(string Name, string Account, string Color, params Tile[] Apps);

    public sealed record Site(string Name, string Address, params Pool[] Pools)
    {
        public string StateText { get; init; } = "";

        public string? Hint { get; init; }
    }

    public sealed record Map(Site[] Sites, Tile[] Homeless, string OthersText)
    {
        public string? HomelessText => Homeless.Length == 0 ? null : "Not in IIS yet";
    }

    public sealed record LogLine(string Text, bool IsError = false);

    public sealed record AppLog(App App, params LogLine[] Lines);

    public sealed record Where(string Name, string Address, bool IsChosen = false);

    public sealed record Place(string Title, string Before, string Path, string[] Pools, string Account, string PoolNote, string Ok, params Where[] Places);

    // ---------------------------------------------------------------- made-up apps

    private static ActionDescriptor Act(string label) => new(label, label);

    private static Stop NoChanges(string environment = "Release") => new("No changes", environment);

    private static Stop Changed(int files, string environment = "Release") => new($"{files} changes", environment, IsNew: true);

    private static Way Publish(DeployWayState state = DeployWayState.Quiet) => new(state == DeployWayState.Running ? "Publishing" : "Publish", state);

    private static Way Deploy(DeployWayState state = DeployWayState.Quiet) => new(state switch { DeployWayState.Running => "Deploying", DeployWayState.Next => "✓ then Deploy", _ => "Deploy" }, state);

    private static Stop On(string date) => new(date, "");

    private static Stop Waits(string date) => new(date, "New", IsNew: true);

    private static Stop Running(string address) => new("Running", address, DeployTone.Good);

    private static readonly Stop NotPublished = new("Not published", ""), NotDeployed = new("Not deployed", "Choose a place");

    private static App Healthy(string name, string address, string date) => new(name, NoChanges(), Publish(), On(date), Deploy(), Running(address));

    private static App Failed => new("Shop API", NoChanges(), Publish(), On("28 Dec"), Deploy(), new("Failed to start", "localhost/shop/api", DeployTone.Bad))
    {
        Trouble = new(DeployPlaceInLine.Live, "The account of its pool “shop” can't log on: its password has expired.", "Set the password…", Act("Restore 20 Dec"), Act("Log"), Act("Try again"))
    };

    private static App WithChanges => new("Shop", Changed(12), Publish(DeployWayState.Waiting), On("20 Dec"), Deploy(), Running("localhost/shop"));

    private static App Waiting => new("Reports", NoChanges(), Publish(), Waits("28 Dec"), Deploy(DeployWayState.Waiting), new("Running 20 Dec", "localhost/reports", DeployTone.Good));

    private static App Publishing => new("Customer portal", Changed(3, "production"), Publish(DeployWayState.Running), On("19 Dec"), Deploy(DeployWayState.Next), Running("portal.example.com"))
    {
        IsBusy = true, Step = "Building the pages…", Took = "0:42"
    };

    private static App Fresh => new("Billing", new("Ready", "Release ▾", IsNew: true), Publish(DeployWayState.Waiting), NotPublished, Deploy(DeployWayState.Blocked), NotDeployed) { IsUp = false };

    private static App StoppedOne => new("Old site", NoChanges(), Publish(), On("2 Nov"), Deploy(), new("Stopped", "localhost:8090")) { IsUp = false };

    private static Apps Five => new([Failed, Publishing, WithChanges, Waiting, Fresh], [Healthy("Help pages", "localhost/help", "18 Dec")]) { Stopped = [StoppedOne] };

    private static Apps Twelve => new([Failed, WithChanges, Waiting],
    [
        Healthy("Admin", "localhost/admin", "18 Dec"), Healthy("Customer portal", "portal.example.com", "19 Dec"), Healthy("Files", "localhost/files", "2 Dec") with { IsPointedAt = true }, Healthy("Help pages", "localhost/help", "18 Dec"),
        Healthy("Identity", "login.example.com", "11 Dec"), Healthy("Search", "localhost/search", "18 Dec"), Healthy("Status page", "localhost:8095", "30 Nov"), Healthy("Stock", "localhost/stock", "14 Dec")
    ]) { Stopped = [StoppedOne], HasSearch = true };

    private static App Sent(string name, string date, string address, string size = "24 MB") => new(name, NoChanges(), Publish(), new(date, size, IsNew: true), Deploy(DeployWayState.Waiting), new("Not deployed", address)) { HasSource = false, IsUp = false };

    private static Map Server(bool isDragging = false) => new(
    [
        new("Default Web Site", ":80",
            new Pool("shop", @"CORP\svc-shop", Violet, new("Shop", "/shop", DeployTone.Good), new("Shop API", "/shop/api", DeployTone.Bad)),
            new Pool("reports", "", Amber, isDragging ? [new("Reports", "/reports", DeployTone.Good, IsLeaving: true), new("Stock", "/stock", DeployTone.Good)] : [new("Reports", "/reports", DeployTone.Good), new("Stock", "/stock", DeployTone.Good)])),
        isDragging
            ? new("portal.example.com", ":80", new Pool("portal", "", Grey, new("Customer portal", "/", DeployTone.Good), new("Reports", "/reports", DeployTone.Good, IsGhost: true))) { Hint = "Drop: Reports moves to portal.example.com/reports" }
            : new("portal.example.com", ":80", new Pool("portal", "", Grey, new Tile("Customer portal", "/", DeployTone.Good))),
        new("Old site", ":8090", new Pool("old", "", Grey, new Tile("Old site", "/", DeployTone.None))) { StateText = "Stopped" },
        new("Status", ":8095", new Pool("shop", @"CORP\svc-shop", Violet, new Tile("Status page", "/", DeployTone.Good)))
    ], [new("Billing", "drag it onto a website", DeployTone.None)], "Also on this server: 3 websites of others");

    private static readonly LogLine[] Lines =
    [
        new("14:21:03  Copying the files…"), new("14:21:07  Starting the application pool shop"), new("14:21:08  Windows  The identity of application pool shop is invalid.", true),
        new("14:21:08  Windows  The user name or password may be incorrect,", true), new("14:21:08  Windows  or the user may not have batch logon rights.", true), new("14:21:09  Application pool shop has been disabled.", true)
    ];

    private static readonly Fact[] LiveFacts =
    [
        new("Place", "Default Web Site/reports"), new("Pool", "reports", true, Act("Restart")), new("Runs as", "The pool's own account", true),
        new("Variables", "4 set, 1 without a value", true), new("Backup", "12 Dec", false, Act("Restore"), Act("Delete…")), new("Folder", "Its files in IIS", false, Act("Open"), Act("Remove from IIS…"))
    ];

    private static App[] Others() =>
        [Healthy("Admin", "localhost/admin", "18 Dec"), Healthy("Files", "localhost/files", "2 Dec"), Healthy("Help pages", "localhost/help", "18 Dec"), Healthy("Search", "localhost/search", "9 Dec"), Healthy("Stock", "localhost/stock", "14 Dec")];

    // ---------------------------------------------------------------- the pictures

    [Fact]
    public void Draw() => HiddenDesktop.Run(async () =>
    {
        if (Environment.GetEnvironmentVariable("MASWADDA_TEST_PICTURES") is not { Length: > 0 })
        {
            return;
        }

        var waits = new Top("Update 4", true);
        var rest = new Top("Everything is up to date", false);
        foreach (string theme in new[] { "Dark", "Light" })
        {
            foreach ((int width, int height) in new[] { (320, 900), (480, 900), (900, 620) })
            {
                await SheetAsync($"1-apps-{width}", theme, Card(width, height, "5 of 7 running", waits, "DeployAppsTemplate", Five));
            }

            await SheetAsync("2-many-480", theme, Card(480, 840, "10 of 12 running", new Top("Update 2", true), "DeployAppsTemplate", Twelve));
            await SheetAsync("2-many-900", theme, Card(900, 470, "10 of 12 running", new Top("Update 2", true), "DeployAppsTemplate", Twelve));
            await SheetAsync("3-map-480", theme, Card(480, 520, "6 of 8 running", waits with { IsMap = true }, "DeployMapTemplate", Server()));
            await SheetAsync("3-map-320", theme, Card(320, 900, "6 of 8 running", waits with { IsMap = true }, "DeployMapTemplate", Server()));
            await SheetAsync("3-map-900", theme, Card(900, 420, "6 of 8 running", waits with { IsMap = true }, "DeployMapTemplate", Server()));
            await SheetAsync("4-exported-480", theme, Card(480, 520, "", new Top("Deploy 3", true), "DeployAppsTemplate",
                new Apps([Sent("Shop", "28 Dec", "→ localhost/shop"), Sent("Shop API", "28 Dec", "→ localhost/shop/api", "31 MB"), Sent("Customer portal", "19 Dec", "Choose a place", "8 MB")], []),
                new Note("This server has no .NET Hosting Bundle. Shop and Shop API need it.", "Get it")));
        }

        // Each task, step by step.
        App added = Fresh with { Publish = Publish(DeployWayState.Waiting) with { IsOnly = true } };
        App first = added with { Publish = Publish(DeployWayState.Running), Deploy = Deploy(DeployWayState.Next), IsBusy = true, Step = "Restoring the packages…", Took = "0:08" };
        App done = new("Billing", NoChanges(), Publish(), Waits("Today, 15:04"), Deploy(DeployWayState.Waiting), NotDeployed) { IsUp = false };
        App live = Healthy("Billing", "localhost/billing", "Today, 15:04");
        var place = new Place("Where does Billing go?", "http://localhost/", "billing", ["Billing (new)", "shop, with Shop and Shop API", "reports, with Reports"], "Own account ▾", "A pool of its own: what happens to other apps doesn't touch it.", "Deploy",
            new Where("A website of its own", "http://localhost:8081"), new Where("Default Web Site", "http://localhost/…", true), new Where("portal.example.com", "http://portal.example.com/…"));
        await SheetAsync("task-1-new-app", "Dark",
            Step("1  An empty card shows what it does", Card(400, 320, "", null, "DeployEmptyTemplate", new App("", new("Source", ""), Publish(), new("Published", ""), Deploy(), new("Live", "")))),
            Step("2  Added. Release is a choice; the one thing to do is Publish", Card(400, 320, "", new Top("", false), "DeployAppsTemplate", new Apps([added], []))),
            Step("3  It builds. A click on Deploy lets it follow by itself", Card(400, 320, "", new Top("", false), "DeployAppsTemplate", new Apps([first], []))),
            Step("4  The first time it asks where", Window(440, "DeployWhereTemplate", place)),
            Step("5  Live. It stays open until you leave the card", Card(400, 320, "1 of 1 running", rest, "DeployAppsTemplate", new Apps([live], []))));

        var update = new Update("Update 4 apps", "Publish 2, then deploy 4", "Also show 5 up to date", true, true,
            new UpdateRow("Shop", "12 changes", true, true), new UpdateRow("Customer portal", "3 changes", true, true), new UpdateRow("Reports", "28 Dec is ready", false, true),
            new UpdateRow("Shop API", "2 files were changed on the server and would be lost: appsettings.json, web.config", false, true, IsWarning: true));
        App going = Waiting with { Name = "Reports", Deploy = Deploy(DeployWayState.Running), IsBusy = true, Step = "Copying the files…", Took = "0:05" };
        App queued = WithChanges with { Publish = new("Publish next", DeployWayState.Next), Deploy = Deploy(DeployWayState.Next), IsBusy = true, Step = "Waits for Customer portal", Took = "" };
        await SheetAsync("task-2-new-versions", "Dark",
            Step("1  The card says what waits", Card(440, 690, "9 of 9 running", waits, "DeployAppsTemplate", new Apps([WithChanges, Publishing with { Publish = Publish(DeployWayState.Waiting), Deploy = Deploy(), IsBusy = false }, Waiting, Waiting with { Name = "Shop API", Live = new("Running 20 Dec", "localhost/shop/api", DeployTone.Good) }], Others()))),
            Step("2  Update shows what it would do; a tick can go, or a whole column", Card(440, 690, "9 of 9 running", new Top("", false), "DeployUpdateTemplate", update)),
            Step("3  It runs, app after app", Card(440, 690, "9 of 9 running", new Top("Updating 3 of 4", false), "DeployAppsTemplate", new Apps([Publishing, queued, going], [.. Others(), Healthy("Shop API", "localhost/shop/api", "Today, 15:09")]))),
            Step("4  Quiet again", Card(440, 690, "9 of 9 running", rest, "DeployAppsTemplate", new Apps([], [.. Others(), Healthy("Customer portal", "portal.example.com", "Today, 15:10"), Healthy("Reports", "localhost/reports", "Today, 15:09"), Healthy("Shop", "localhost/shop", "Today, 15:12"), Healthy("Shop API", "localhost/shop/api", "Today, 15:09")]))));

        App restoring = Failed with { IsBusy = true, Step = "Restoring the version of 20 Dec…", Took = "0:03", Trouble = null, Live = new("Restoring", "localhost/shop/api", DeployTone.Busy) };
        App restored = new("Shop API", NoChanges(), Publish(), Waits("28 Dec"), Deploy(DeployWayState.Waiting), new("Running 20 Dec", "localhost/shop/api", DeployTone.Good));
        await SheetAsync("task-3-something-is-down", "Dark",
            Step("1  First on the card, with the reason and what helps", Card(440, 470, "4 of 5 running", new Top("Update 1", true), "DeployAppsTemplate", new Apps([Failed, WithChanges], [Healthy("Help pages", "localhost/help", "18 Dec")]))),
            Step("2  The log stands under its own pipeline", Card(440, 470, "4 of 5 running", null, "DeployAppLogTemplate", new AppLog(Failed, Lines))),
            Step("3  Or back to the version that worked", Card(440, 470, "4 of 5 running", new Top("Update 1", true), "DeployAppsTemplate", new Apps([restoring, WithChanges], [Healthy("Help pages", "localhost/help", "18 Dec")]))),
            Step("4  It runs, and the newer version waits", Card(440, 470, "5 of 5 running", new Top("Update 2", true), "DeployAppsTemplate", new Apps([restored, WithChanges], [Healthy("Help pages", "localhost/help", "18 Dec")]))));

        App open = Healthy("Reports", "localhost/reports", "28 Dec") with { OpenStop = DeployPlaceInLine.Live, Facts = LiveFacts, IsPointedAt = true };
        await SheetAsync("task-4-move-pool-account", "Dark",
            Step("1  A click on Live opens what belongs to it", Card(440, 520, "8 of 8 running", rest, "DeployAppsTemplate", new Apps([open with { Live = open.Live with { IsOpen = true } }], [Healthy("Help pages", "localhost/help", "18 Dec")]))),
            Step("2  A value is its own menu", WithMenu(Card(440, 520, "8 of 8 running", rest, "DeployAppsTemplate", new Apps([open with { Live = open.Live with { IsOpen = true } }], [Healthy("Help pages", "localhost/help", "18 Dec")])), 118, 262, "✓ reports", "shop, with 3 apps", "portal, with 1 app", "New pool…")),
            Step("3  Or drag it on the map; then today's question comes", Card(560, 520, "8 of 8 running", rest with { IsMap = true }, "DeployMapTemplate", Server(isDragging: true))));

        await SheetAsync("task-5-several", "Dark",
            Step("Ctrl or Shift and a click: the top line is about the chosen ones", Card(480, 400, "10 of 12 running", new Top("", true, ChosenText: "3 selected"), "DeployAppsTemplate",
                new Apps([WithChanges with { IsSelected = true }], [Healthy("Admin", "localhost/admin", "18 Dec") with { IsSelected = true }, Healthy("Customer portal", "portal.example.com", "19 Dec"), Healthy("Files", "localhost/files", "2 Dec") with { IsSelected = true }, Healthy("Help pages", "localhost/help", "18 Dec")]))));

        await SheetAsync("5-stops", "Dark",
            Step("Source", Card(440, 330, "", rest, "DeployAppsTemplate", new Apps([Healthy("Shop", "localhost/shop", "28 Dec") with
            {
                OpenStop = DeployPlaceInLine.Source, Source = NoChanges() with { IsOpen = true },
                Facts = [new("Environment", "Release"), new("Folder", @"D:\Code\Shop\src\Shop.Web", true, Act("Open"))]
            }], []))),
            Step("Published", Card(440, 330, "", rest, "DeployAppsTemplate", new Apps([Healthy("Shop", "localhost/shop", "28 Dec") with
            {
                OpenStop = DeployPlaceInLine.Published, Published = On("28 Dec") with { IsOpen = true },
                Facts = [new("Version", "Release, 24 MB, 312 files", false, Act("Clear ▾")), new("Copied to", @"D:\Publish\Shop", true, Act("Open"))]
            }], []))),
            Step("Another card's app at the same place", Card(440, 330, "", new Top("Update 1", true), "DeployAppsTemplate", new Apps([Waiting with
            {
                Name = "Shop", Live = new("In IIS from another card", "localhost/shop"),
                Trouble = new(DeployPlaceInLine.Live, "IIS has “Shop” there already, from another card.", "Use this one…", Act("Choose another place"))
            }], []))));

        App broken = WithChanges with
        {
            Publish = new("Publish failed", DeployWayState.Failed),
            Trouble = new(DeployPlaceInLine.Publish, "The build stopped at Cart.cs, line 41: ; expected. What was published on 20 Dec stays, and goes on running.", null, Act("Log"), Act("Publish again"))
        };
        App warned = Healthy("Customer portal", "portal.example.com", "Today, 15:10") with
        {
            Trouble = new(DeployPlaceInLine.Live, "It runs. Its web.config leads “Angular” pages to /, which is the website above it and not this app.", null, Act("Its folder in IIS"), Act("OK"))
        };
        await SheetAsync("8-more-states", "Dark",
            Step("A failed publish stands on its way; the old version goes on", Card(440, 330, "1 of 1 running", new Top("", false), "DeployAppsTemplate", new Apps([broken], []))),
            Step("A warning after a deploy", Card(440, 330, "1 of 1 running", new Top("", false), "DeployAppsTemplate", new Apps([warned], []))),
            Step("“…” of the card: what is for all apps, and seldom", WithMenu(Card(440, 330, "9 of 9 running", rest, "DeployAppsTemplate", Twelve with { Needing = [], Stopped = [], HasSearch = false }), 205, 122,
                "Publish or deploy again…", "Start all", "Stop all", "Environment variables…", "Publish folder ▸", "Clear published ▸", "Refresh")),
            Step("“+”", WithMenu(Card(440, 330, "9 of 9 running", rest, "DeployAppsTemplate", Twelve with { Needing = [], Stopped = [], HasSearch = false }), 215, 122, "Folder…", "Project file…", "Paste", "From an Environment card ▸")));

        await SheetAsync("6-arabic-480", "Dark", Card(480, 640, "5 of 7 running", waits, "DeployAppsTemplate", new Apps([Failed, Publishing, WithChanges], [Healthy("Help pages", "localhost/help", "18 Dec")]), isArabic: true));
        await SheetAsync("7-not-connected", "Dark", Card(480, 400, "", new Top("Update 1", true), "DeployAppsTemplate",
            new Apps([WithChanges with { Live = new("Not checked", "localhost/shop") }, Waiting with { Deploy = Deploy(), Published = On("28 Dec"), Live = new("Not checked", "localhost/reports") }], []), new Note("Connect to IIS to see what runs.", "Connect")));
    });

    private static FrameworkElement Step(string text, FrameworkElement what) => new StackPanel
    {
        Children = { new TextBlock { Text = text, FontSize = 13, Margin = new Thickness(4, 0, 0, 8), Tag = "caption" }, what }
    };

    /// <summary>The frame of a card, as the pad draws it.</summary>
    private static FrameworkElement Card(int width, int height, string count, Top? top, string template, object content, Note? note = null, bool isArabic = false)
    {
        var frame = (Border)XamlReader.Parse("""
            <Border xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" CornerRadius="10" BorderThickness="1" BorderBrush="{DynamicResource BorderStrongBrush}"
                    Background="{DynamicResource SurfaceBrush}" TextElement.Foreground="{DynamicResource TextPrimaryBrush}" Padding="10,8,10,10" VerticalAlignment="Top">
                <DockPanel>
                    <DockPanel DockPanel.Dock="Top" Margin="0,0,0,8">
                        <Border Background="#0369A1" CornerRadius="4" Padding="6,1"><TextBlock Text="DEPLOY" FontSize="9.5" FontWeight="Bold" Foreground="White"/></Border>
                        <TextBlock x:Name="Count" DockPanel.Dock="Right" FontSize="12" Opacity="0.85" VerticalAlignment="Center"/>
                        <TextBlock DockPanel.Dock="Right" Text="Customer A ▾" FontSize="12.5" FontWeight="SemiBold" Margin="0,0,8,0" VerticalAlignment="Center"/>
                        <TextBlock x:Name="Title" Text="Company server" FontSize="13" FontWeight="SemiBold" Margin="8,0" TextTrimming="CharacterEllipsis"/>
                    </DockPanel>
                    <Border Style="{DynamicResource ElementInsetPanelStyle}">
                        <DockPanel x:Name="Body"/>
                    </Border>
                </DockPanel>
            </Border>
            """);
        (frame.Width, frame.Height) = (width, height);
        ((TextBlock)frame.FindName("Count")).Text = count;
        var body = (DockPanel)frame.FindName("Body");
        if (top is not null)
        {
            Add(top, "DeployTopTemplate", Dock.Top);
        }

        if (note is not null)
        {
            Add(note, "DeployNoteTemplate", Dock.Top);
        }

        Add(content, template, Dock.Top);
        if (isArabic)
        {
            frame.FlowDirection = FlowDirection.RightToLeft;
            ((TextBlock)frame.FindName("Title")).Text = "خادم الشركة";
        }

        return ElementScreen.Host(frame);

        void Add(object part, string key, Dock dock)
        {
            var presenter = new ContentControl { Content = part, Focusable = false, HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
            presenter.SetResourceReference(ContentControl.ContentTemplateProperty, key);
            DockPanel.SetDock(presenter, dock);
            body.Children.Add(presenter);
        }
    }

    private static FrameworkElement Window(int width, string template, object content)
    {
        var presenter = new ContentControl { Content = content, Focusable = false };
        presenter.SetResourceReference(ContentControl.ContentTemplateProperty, template);
        var frame = new Border { Width = width, BorderThickness = new Thickness(1), Child = presenter, VerticalAlignment = VerticalAlignment.Top };
        frame.SetResourceReference(Border.BorderBrushProperty, "BorderStrongBrush");
        return frame;
    }

    /// <summary>A menu as it opens over the card.</summary>
    private static FrameworkElement WithMenu(FrameworkElement card, double left, double top, params string[] items)
    {
        var lines = new StackPanel();
        foreach (string item in items)
        {
            var line = new TextBlock { Text = item, FontSize = 12.5, Padding = new Thickness(12, 5, 18, 5) };
            line.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
            lines.Children.Add(line);
        }

        var menu = new Border { Child = lines, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Padding = new Thickness(0, 4, 0, 4), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(left, top, 0, 0) };
        menu.SetResourceReference(Border.BackgroundProperty, "SurfaceElevatedBrush");
        menu.SetResourceReference(Border.BorderBrushProperty, "BorderStrongBrush");
        return new Grid { Children = { card, menu } };
    }

    private static async Task SheetAsync(string name, string theme, params FrameworkElement[] parts)
    {
        ResourceDictionary resources = ElementScreen.LoadResources(theme);
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (FrameworkElement part in parts)
        {
            row.Children.Add(new Border { Child = part, Margin = new Thickness(14) });
        }

        var stage = new Border { Child = row, Resources = resources, Background = (Brush)resources["CanvasBackgroundBrush"] };
        System.Windows.Documents.TextElement.SetForeground(stage, (Brush)resources["TextPrimaryBrush"]);
        System.Windows.Documents.TextElement.SetFontFamily(stage, (FontFamily)resources["AppFontFamily"]);
        stage.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        await ElementScreen.ShowAsync(stage, stage.DesiredSize);
        await HiddenDesktop.SettleAsync();
        CardPictures.Save(stage, $"{name}-{theme}", scale: parts.Length > 1 ? 1.25 : 1.5);
    }
}
