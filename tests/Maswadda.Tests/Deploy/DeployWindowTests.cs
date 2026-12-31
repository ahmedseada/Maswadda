using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.Deploy;
using Maswadda.Tests.Elements;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.Deploy;

/// <summary>The two real windows of the Deploy card, on a desktop that nobody sees.</summary>
[Trait("Category", "Integration")]
[Collection(PauseTests.Name)]
public sealed class DeployWindowTests
{
    private const string OwnProcess = "MASWADDA_DEPLOY_WINDOWS";
    private const string Password = "planted-password";

    private static readonly IisPicture Picture = new(
        [new("Default Web Site", IisRunState.Started, [new("http", "*", 80, "")], [new("/", "DefaultAppPool", @"C:\inetpub", false), new("/shop", "shop", @"C:\x", true)], false), new("Portal", IisRunState.Started, [new("http", "*", 8080, "portal.example.com")], [new("/", "DefaultAppPool", @"C:\y", false)], false)],
        [new("DefaultAppPool", IisRunState.Started, IisIdentity.ApplicationPool, "", ["Default Web Site/"], false), new("shop", IisRunState.Started, IisIdentity.ServiceAccount, @"CORP\svc", ["Default Web Site/shop"], true)]);

    /// <summary>They need the app's resources, and a process can have one app only.</summary>
    [Fact]
    public async Task ThePasswordBox_IsEmptyAfterEveryTry_AndAfterClosing()
    {
        if (Environment.GetEnvironmentVariable(OwnProcess) == "1")
        {
            HiddenDesktop.Run(UseAsync);
            return;
        }

        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (string argument in new[] { "test", typeof(DeployWindowTests).Assembly.Location, "--filter", "FullyQualifiedName~" + nameof(ThePasswordBox_IsEmptyAfterEveryTry_AndAfterClosing) })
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
            await PictureAsync(new DeployPlaceWindow(New()), "place-own-site", theme);
            await PictureAsync(new DeployFormWindow(new DeployFormViewModel(DeployFormKind.Site, Picture)), "new-website", theme);
            await PictureAsync(new DeployFormWindow(new DeployFormViewModel(DeployFormKind.Bindings, Picture, Picture.Sites[1])), "addresses", theme);
            await PictureAsync(new DeployFormWindow(new DeployFormViewModel(DeployFormKind.Pool, Picture)), "new-pool", theme);

            await PictureAsync(new DeployPlaceWindow(new DeployPlaceViewModel("Shop API", Picture, null, null, isThere: false) { IsDefaultSite = true, Path = "/" }), "place-replaces", theme);

            var again = new DeployPlaceViewModel("Shop API", Picture, new DeployTarget("Default Web Site", "/shop", 80, "", Picture.Pools[0].Name), null, isThere: true);
            again.Folder = Folder(@"C:\inetpub\wwwroot\shop", @"D:\Apps\shop");
            again.ShowAgain("5 published files were changed there since the deploy and will be as published again: appsettings.json, a.txt, files\\b.txt…", new RelayCommand(() => { }), new RelayCommand(() => { }));
            await PictureAsync(new DeployPlaceWindow(again), "place-again", theme);

            DeployPlaceViewModel question = New();
            question.IsDefaultSite = true;
            question.Path = "/company/shop-api";
            question.Account.Choice = DeployIdentityChoice.All.First(c => c.Identity == IisIdentity.ServiceAccount);
            var window = new DeployPlaceWindow(question);
            window.Show();
            await HiddenDesktop.SettleAsync();
            PasswordBox box = SmallCard.In<PasswordBox>(window).Single();
            box.Password = Password;
            Ok(window);
            Assert.Equal((string.Empty, true, null), (box.Password, window.IsVisible, question.Answer)); // the name of the account is missing
            Assert.Contains("service account", question.Problem, StringComparison.Ordinal);
            await HiddenDesktop.SettleAsync();
            Save(window, "place", theme);
            question.Account.UserName = @"CORP\svc-shop";
            SmallCard.In<DeployFolderTextBox>(window).Single().Text = @"C:\Windows\shop";
            await Eventually.TrueAsync(() => question.Folder!.Problem is not null);
            Ok(window);
            Assert.Equal((true, "Choose another folder, or the usual one."), (window.IsVisible, question.Problem));
            await HiddenDesktop.SettleAsync();
            Save(window, "place-refused", theme);
            await ((AsyncRelayCommand)question.Folder!.UndoCommand).ExecuteAsync(null);
            box.Password = Password;
            Ok(window);
            Assert.Equal((string.Empty, false, Password), (box.Password, window.IsVisible, question.Answer!.Account!.Password));

            await ChooseAWebsiteAsync(theme);
            Task<DeployPlace?> asked = new DeployWindows().AskPlaceAsync(New());
            await HiddenDesktop.SettleAsync();
            System.Windows.Application.Current.Windows.OfType<DeployPlaceWindow>().Single().Close();
            Assert.Null(await asked);
        }
    }

    /// <summary>One list has every website. Its line keeps the keyboard, although the rest of the window follows the choice.</summary>
    private static async Task ChooseAWebsiteAsync(string theme)
    {
        DeployPlaceViewModel question = New();
        var window = new DeployPlaceWindow(question);
        window.Show();
        await HiddenDesktop.SettleAsync();
        ListBox list = SmallCard.In<ListBox>(window).Single(l => l.IsVisible);
        Assert.Equal([("A website of its own", "new"), ("Default Web Site", "localhost"), ("Portal", "portal.example.com:8080")], list.Items.OfType<DeployWhere>().Select(w => (w.Name, w.Address)));
        Assert.Equal("A website of its own", Chosen());
        var line = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(2);
        list.SelectedIndex = 2;
        line.Focus();
        await HiddenDesktop.SettleAsync();
        Assert.Equal((true, "Portal", "http://portal.example.com:8080", "http://portal.example.com:8080/shop-api"), (question.IsOtherSite, question.OtherSite, question.Before, question.Address));
        Assert.Equal(("Portal", true), (Chosen(), ReferenceEquals(line, list.ItemContainerGenerator.ContainerFromIndex(2))));
        question.IsDefaultSite = true;
        await HiddenDesktop.SettleAsync();
        Assert.Equal("Default Web Site", Chosen());
        Save(window, "place-chosen", theme);
        window.Close();

        // The mark is what a reader of the screen and somebody without colors go by.
        string? Chosen() => Enumerable.Range(0, list.Items.Count).Where(i => SmallCard.In<System.Windows.Shapes.Ellipse>(list.ItemContainerGenerator.ContainerFromIndex(i)).Any(e => e is { Name: "Dot", Visibility: Visibility.Visible }))
            .Select(i => ((DeployWhere)list.Items[i]).Name).Single();
    }

    private static DeployPlaceViewModel New() => new("Shop API", Picture, null, null, isThere: false) { Folder = Folder(@"C:\inetpub\Shop API") };

    private static DeployIisFolderBox Folder(string now, string? own = null) => new(own, null, now,
        wish => Task.FromResult<DeployFolderAnswer?>(wish is @"C:\Windows\shop" ? new(wish, "Windows is in this folder. Choose another one.") : new(wish ?? now, null, wish is null ? null : now)),
        () => null, null, _ => { });

    private static void Ok(Window window) =>
        SmallCard.In<Button>(window).Single(b => b.IsDefault).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

    private static async Task PictureAsync(Window window, string name, string theme)
    {
        window.Show();
        await HiddenDesktop.SettleAsync();
        await Task.Delay(200);
        Save(window, name, theme);
        window.Close();
    }

    private static void Save(Window window, string name, string theme) => CardPictures.Save((FrameworkElement)VisualTreeHelper.GetChild(window, 0), $"{name}-{theme}", 1.5);
}
