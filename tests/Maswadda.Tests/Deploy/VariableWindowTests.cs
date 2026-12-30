using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Maswadda.App.Elements;
using Maswadda.Application.Deploy;
using Maswadda.Tests.Elements;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.Deploy;

/// <summary>The real window of the environment variables, on a desktop that nobody sees.</summary>
[Trait("Category", "Integration")]
[Collection(PauseTests.Name)]
public sealed class VariableWindowTests
{
    private const string OwnProcess = "MASWADDA_VARIABLE_WINDOW";
    private const string Secret = "planted-secret-7";

    /// <summary>It needs the app's resources, and a process can have one app only.</summary>
    [Fact]
    public async Task TheWindow_SetsOneRow_HidesSecrets_AndIsUsedByKeyboard()
    {
        if (Environment.GetEnvironmentVariable(OwnProcess) == "1")
        {
            HiddenDesktop.Run(UseAsync);
            return;
        }

        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (string argument in new[] { "test", typeof(VariableWindowTests).Assembly.Location, "--filter", "FullyQualifiedName~" + nameof(TheWindow_SetsOneRow_HidesSecrets_AndIsUsedByKeyboard) })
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

    private static async Task UseAsync()
    {
        _ = new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown, Resources = ElementScreen.LoadResources("Light") };
        foreach (string theme in new[] { "Light", "Dark" })
        {
            System.Windows.Application.Current.Resources = ElementScreen.LoadResources(theme);
            using VariableBench bench = Sample();
            Guid shop = bench.Projects[0].Id;

            DeployVariablesWindow window = await ShowAsync(new DeployVariablesViewModel(bench, bench.Setter));
            Save(window, "variables", theme);
            var model = (DeployVariablesViewModel)window.DataContext;

            // Enter in a box sets only that row.
            VariableRowViewModel files = model.Rows.Single(r => r.Name == "SHOP_FILES");
            TextBox box = SmallCard.In<TextBox>(window).Single(b => b.DataContext == files && b.IsVisible);
            box.Focus();
            box.Text = @"D:\Shop files";
            await HiddenDesktop.PressAsync(window, Key.Enter);
            for (int i = 0; i < 200 && model.IsBusy; i++)
            {
                await Task.Delay(20);
            }

            await HiddenDesktop.SettleAsync();
            Assert.Equal(["set SHOP_FILES", "set SHOP_FILES"], bench.Iis.Calls); // both apps get a card's value
            Assert.Equal(("Set", false), (model.Rows.Single(r => r.Name == "SHOP_FILES").Said, model.Rows.Single(r => r.Name == "SHOP_FILES").SetCommand.CanExecute(null)));

            // A secret stays behind its dots until the eye is clicked.
            VariableRowViewModel key = model.Rows.Single(r => r.Name == "SHOP_API_KEY");
            PasswordBox dots = SmallCard.In<PasswordBox>(window).Single(b => b.DataContext == key);
            Assert.True(dots.IsVisible);
            Assert.DoesNotContain(SmallCard.In<TextBox>(window), b => b.IsVisible && b.Text == Secret);
            dots.Password = Secret + "x";
            Assert.Equal(Secret + "x", key.Value);
            await key.RevealCommand.ExecuteAsync();
            await HiddenDesktop.SettleAsync();
            Assert.Contains(SmallCard.In<TextBox>(window), b => b.IsVisible && b.Text == Secret + "x");
            Assert.All(SmallCard.In<Button>(window).Where(b => b.DataContext is VariableRowViewModel && Equals(b.Content, "Set")), b => Assert.StartsWith("Set ", System.Windows.Automation.AutomationProperties.GetName(b), StringComparison.Ordinal));
            window.Close();

            window = await ShowAsync(new DeployVariablesViewModel(bench, bench.Setter));
            model = (DeployVariablesViewModel)window.DataContext;
            model.IsForComputer = true;
            await HiddenDesktop.SettleAsync();
            Save(window, "variables-computer", theme);
            window.Close();

            window = await ShowAsync(new DeployVariablesViewModel(bench, bench.Setter, deploying: [shop]));
            Save(window, "variables-before-deploy", theme);
            window.Close();
            Assert.False(((DeployVariablesViewModel)window.DataContext).IsAccepted);
            await ClicksAsync(theme);
            await SecretAndOneRowAsync(theme);
        }
    }

    /// <summary>A click on Set of a secret that is only stored; what other programs can read; and one row for a name of Windows.</summary>
    private static async Task SecretAndOneRowAsync(string theme)
    {
        using var bench = new VariableBench("SERVER01");
        Guid api = bench.App("Vars API", true, "VARS_API_KEY", "VARS_COLOR"), report = bench.App("Vars Report", true, "VARS_COLOR");
        await bench.Setter.SetAsync(bench, [new VariableWish("VARS_COLOR", null, VariableState.Set, "blue", false), new VariableWish("VARS_COLOR", api, VariableState.Set, "red", false), new VariableWish("VARS_COLOR", report, VariableState.Set, "green", false)]);
        await bench.Setter.KeepAsync(bench, [new VariableWish("VARS_API_KEY", null, VariableState.Set, Secret, true)]);
        DeployVariablesWindow window = await ShowAsync(new DeployVariablesViewModel(bench, bench.Setter));
        var model = (DeployVariablesViewModel)window.DataContext;
        List<string> seen = [];
        window.AddHandler(System.Windows.Controls.Primitives.TextBoxBase.TextChangedEvent, new TextChangedEventHandler((s, e) => seen.Add(((TextBox)e.OriginalSource).Text)), handledEventsToo: true);
        window.AddHandler(PasswordBox.PasswordChangedEvent, new RoutedEventHandler((s, e) => seen.Add(((PasswordBox)e.OriginalSource).Password)), handledEventsToo: true);
        await ClickAsync(Key<Button>().Single(b => Equals(b.Content, "Set")));
        await Eventually.TrueAsync(() => !model.IsBusy);
        await HiddenDesktop.SettleAsync();
        Assert.Equal(Secret, bench.Iis.Installed[api]["VARS_API_KEY"].Value);
        Assert.DoesNotContain(Secret, seen);
        Assert.Equal("Show the value of VARS_API_KEY", NameOf(Eye()));

        // What is typed behind the dots is in no text that another program can read, also not in the box that is not shown.
        Key<PasswordBox>().Single().Password = Secret + "2";
        await HiddenDesktop.SettleAsync();
        Assert.DoesNotContain(Readable(), t => t.Contains(Secret, StringComparison.Ordinal));
        await ClickAsync(Eye());
        Assert.Contains(Secret + "2", Readable());
        TextBox open = Key<TextBox>().Single();
        Assert.False(open.IsUndoEnabled);
        await ClickAsync(Eye());
        open.Undo();
        Assert.DoesNotContain(Readable(), t => t.Contains(Secret, StringComparison.Ordinal));
        Assert.Equal(Secret + "2", Key<PasswordBox>().Single().Password);

        Assert.Equal(3, model.Rows.Count(r => r.Name == "VARS_COLOR"));
        Save(window, "one-name-apps", theme);
        await ClickAsync(SmallCard.In<RadioButton>(window).Single(b => Equals(b.Content, "This computer")));
        Assert.Single(SmallCard.In<TextBox>(window), b => b.IsVisible && b.DataContext is VariableRowViewModel { Name: "VARS_COLOR" });
        Save(window, "one-name-computer", theme);
        await ClickAsync(SmallCard.In<RadioButton>(window).Single(b => Equals(b.Content, "These apps")));
        Assert.Equal(["blue", "red", "green"], SmallCard.In<TextBox>(window).Where(b => b.IsVisible && b.DataContext is VariableRowViewModel { Name: "VARS_COLOR" }).Select(b => b.Text));
        window.Close();

        IEnumerable<T> Key<T>()
            where T : FrameworkElement => SmallCard.In<T>(window).Where(b => b.DataContext is VariableRowViewModel { Name: "VARS_API_KEY" });

        Button Eye() => Key<Button>().Single(b => b.Content is System.Windows.Shapes.Path);

        // The raw view of UI Automation: hidden elements too.
        string[] Readable() => [.. SmallCard.In<UIElement>(window).Select(System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement).OfType<System.Windows.Automation.Peers.AutomationPeer>().SelectMany(p => new[]
        {
            p.GetName(), p.GetHelpText(), p is System.Windows.Automation.Peers.PasswordBoxAutomationPeer ? null : (p.GetPattern(System.Windows.Automation.Peers.PatternInterface.Value) as System.Windows.Automation.Provider.IValueProvider)?.Value,
            (p.GetPattern(System.Windows.Automation.Peers.PatternInterface.Text) as System.Windows.Automation.Provider.ITextProvider)?.DocumentRange.GetText(-1)
        }).OfType<string>()];

        async Task ClickAsync(System.Windows.Controls.Primitives.ButtonBase button)
        {
            button.BringIntoView();
            await HiddenDesktop.SettleAsync();
            await HiddenDesktop.ClickAsync(button);
            await HiddenDesktop.SettleAsync();
        }
    }

    /// <summary>With the mouse: the computer and back, my user, another name, and a deploy without them.</summary>
    private static async Task ClicksAsync(string theme)
    {
        using var bench = new VariableBench("SERVER01");
        Guid api = bench.App("Vars_API", true, "VARS_TEST_COLOR", "VARS_API_KEY"), report = bench.App("Vars Report", true, "VARS_TEST_COLOR");
        bench.Change(report, p => p with { PoolMates = ["Vars_API"] });
        bench.Windows.OfComputer["VARS_TEST_COLOR"] = "green";
        await bench.Store.ChangeAsync(bench.Id, _ => new DeployVariables { From = "DEV-PC", Suggested = [new(api, "VARS_API_KEY", "Vars.dll", null, VariableOrigin.Project, true, true)] });
        await bench.Setter.SetAsync(bench, [new VariableWish("VARS_TEST_COLOR", null, VariableState.Set, "blue", false)]);
        DeployVariablesWindow window = await ShowAsync(new DeployVariablesViewModel(bench, bench.Setter));
        var model = (DeployVariablesViewModel)window.DataContext;
        Assert.Single(model.Rows, r => r.Name == "VARS_API_KEY");
        Save(window, "fixed-one-row", theme);
        Assert.Equal("Set VARS_TEST_COLOR", NameOf(Button("VARS_TEST_COLOR", "Set")));
        Assert.Equal("Show the value of VARS_API_KEY", NameOf(Of<Button>("VARS_API_KEY").Single(b => b.Content is System.Windows.Shapes.Path)));
        Assert.Equal("Value of VARS_TEST_COLOR", NameOf(Of<TextBox>("VARS_TEST_COLOR").Single(b => b.IsVisible)));
        Assert.DoesNotContain(Of<Button>("VARS_TEST_COLOR"), b => b.IsVisible && Equals(b.Content, VariableRowViewModel.PutBackText));

        await ClickAsync(SmallCard.In<RadioButton>(window).Single(b => Equals(b.Content, "This computer")));
        TextBox box = Of<TextBox>("VARS_TEST_COLOR").Single(b => b.IsVisible);
        Assert.Equal("green", box.Text);
        box.Text = "red";
        await ClickAsync(Button("VARS_TEST_COLOR", "Set"));
        await IdleAsync();
        Assert.Equal(("red", "red"), (bench.Windows.OfComputer["VARS_TEST_COLOR"], Of<TextBox>("VARS_TEST_COLOR").Single(b => b.IsVisible).Text));
        Assert.Equal("system variable of SERVER01  ·  Vars_API, Vars Report have their own value, which wins", model.Rows.Single(r => r.Name == "VARS_TEST_COLOR").Note);
        Assert.True(Restart().IsVisible);
        Save(window, "fixed-computer", theme);

        Button back = Button("VARS_TEST_COLOR", VariableRowViewModel.PutBackText);
        Assert.Equal("Put Back the Old System Variable, VARS_TEST_COLOR", NameOf(back));
        await ClickAsync(back);
        await IdleAsync();
        Assert.Equal(("green", "green"), (bench.Windows.OfComputer["VARS_TEST_COLOR"], Of<TextBox>("VARS_TEST_COLOR").Single(b => b.IsVisible).Text));
        Assert.False(Restart().IsVisible);
        Assert.DoesNotContain(Of<Button>("VARS_TEST_COLOR"), b => b.IsVisible && Equals(b.Content, VariableRowViewModel.PutBackText));
        Assert.DoesNotContain("restart", bench.Iis.Calls);

        await ClickAsync(SmallCard.In<RadioButton>(window).Single(b => Equals(b.Content, "My user")));
        Of<TextBox>("VARS_TEST_COLOR").Single(b => b.IsVisible).Text = "mine";
        await ClickAsync(Button("VARS_TEST_COLOR", "Set"));
        await IdleAsync();
        Assert.Equal(("mine", "green"), (bench.Windows.OfUser["VARS_TEST_COLOR"], bench.Windows.OfComputer["VARS_TEST_COLOR"]));

        await ClickAsync(SmallCard.In<RadioButton>(window).Single(b => Equals(b.Content, "These apps")));
        ((TextBox)window.FindName("NewName")).Text = "VARS_ADDED";
        await ClickAsync(SmallCard.In<Button>(window).Single(b => Equals(b.Content, "Add")));
        Of<TextBox>("VARS_ADDED").Single(b => b.IsVisible).Text = "1";
        await ClickAsync(Button("VARS_ADDED", "Set"));
        await IdleAsync();
        Assert.Equal(("1", "1"), (bench.Iis.Installed[api]["VARS_ADDED"].Value, bench.Iis.Installed[report]["VARS_ADDED"].Value));
        window.Close();

        int before = bench.Iis.Calls.Count;
        window = await ShowAsync(new DeployVariablesViewModel(bench, bench.Setter, deploying: [api]));
        model = (DeployVariablesViewModel)window.DataContext;
        bool isClosed = false;
        window.Closed += (_, _) => isClosed = true;
        await ClickAsync(SmallCard.In<Button>(window).Single(b => Equals(b.Content, "Deploy Without")));
        await Eventually.TrueAsync(() => isClosed);
        Assert.True(model.IsAccepted);
        Assert.Equal(before, bench.Iis.Calls.Count);
        Assert.Contains("VARS_API_KEY", (await bench.Store.ReadAsync(bench.Id)).Asked[api]); // not asked for again

        IEnumerable<T> Of<T>(string name)
            where T : FrameworkElement => SmallCard.In<T>(window).Where(b => b.DataContext is VariableRowViewModel row && row.Name == name);

        Button Button(string name, string content) => Of<Button>(name).Single(b => b.IsVisible && Equals(b.Content, content));

        Button Restart() => SmallCard.In<Button>(window).Single(b => Equals(b.Content, "Restart IIS Now"));

        async Task IdleAsync()
        {
            await Eventually.TrueAsync(() => !model.IsBusy);
            await HiddenDesktop.SettleAsync();
        }

        async Task ClickAsync(System.Windows.Controls.Primitives.ButtonBase button)
        {
            button.BringIntoView();
            await HiddenDesktop.SettleAsync();
            bool isClicked = false;
            button.Click += (_, _) => isClicked = true;
            await HiddenDesktop.ClickAsync(button);
            Assert.True(isClicked, $"The click did not reach {button.Content}.");
            await HiddenDesktop.SettleAsync();
        }
    }

    /// <summary>What a screen reader says.</summary>
    private static string NameOf(UIElement element) => System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(element).GetName();

    /// <summary>A card from another computer: a missing value, one to check, secrets and ordinary ones.</summary>
    private static VariableBench Sample()
    {
        var bench = new VariableBench("SERVER01");
        Guid shop = bench.App("Shop API", true, "SHOP_DATABASE", "SHOP_API_KEY", "SHOP_FILES", "SMTP_HOST");
        Guid admin = bench.App("Admin", true, "SHOP_DATABASE", "SMTP_HOST", "ADMIN_THEME");
        bench.Windows.OfComputer["SMTP_HOST"] = "mail.example.com";
        bench.Store.ChangeAsync(bench.Id, _ => new DeployVariables
        {
            From = "DEV-PC",
            Suggested =
            [
                new(shop, "SHOP_DATABASE", "Shop.dll", @"Server=localhost;Database=Shop", VariableOrigin.UserVariable, false), new(admin, "SHOP_DATABASE", "Admin.dll", @"Server=localhost;Database=Shop", VariableOrigin.UserVariable, false),
                new(shop, "SHOP_API_KEY", "Shop.dll", null, VariableOrigin.UserVariable, true, true), new(admin, "ADMIN_THEME", "Admin.dll", "blue", VariableOrigin.LaunchSettings, false)
            ]
        }).GetAwaiter().GetResult();
        return bench;
    }

    private static async Task<DeployVariablesWindow> ShowAsync(DeployVariablesViewModel model)
    {
        var window = new DeployVariablesWindow(model);
        window.Show();
        for (int i = 0; i < 200 && model.IsLoading; i++)
        {
            await Task.Delay(20);
        }

        Assert.False(model.IsLoading);
        await HiddenDesktop.SettleAsync();
        await Task.Delay(200);
        return window;
    }

    private static void Save(Window window, string name, string theme) => CardPictures.Save((FrameworkElement)VisualTreeHelper.GetChild(window, 0), $"{name}-{theme}", 1.5);
}
