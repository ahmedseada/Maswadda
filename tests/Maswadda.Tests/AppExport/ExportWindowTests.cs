using System.Windows;
using System.Windows.Controls;
using Maswadda.App.AppWindows;
using Maswadda.App.AppWindows.Export;
using Maswadda.App.Controls;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.Models;
using Maswadda.Application.Deploy;
using Maswadda.Domain.Enums;
using Maswadda.Tests.AppWindows;
using Maswadda.Tests.Elements;
using Maswadda.Tests.TestDoubles;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.AppExport;

/// <summary>"Export as App…" where the user finds it, its dialog, and the window of an exported app.</summary>
public sealed class ExportWindowTests(ITestOutputHelper output)
{
    private void Run(Func<AppWindowRig, Task> test, [System.Runtime.CompilerServices.CallerMemberName] string name = "") => AppWindowRig.Run(output, test, name, typeof(ExportWindowTests));

    [Fact]
    public void TheDialog_ExportsAPad_WithoutHoldingTheWindow() => Run(async rig =>
    {
        await rig.NewAsync(CanvasItemType.Text, "tea", "Shopping");
        await rig.NewAsync(CanvasItemType.Secret, null, "Safe");
        string place = rig.NewFolder("Place");
        ExportAsAppWindow window = null!;
        ExportAsAppViewModel dialog = null!;
        TimeSpan opening = await UiPause.LongestAsync(async () =>
        {
            window = await DialogAsync(rig, AppTarget.Pad(rig.Pad.Id));
            dialog = (ExportAsAppViewModel)window.DataContext;
            await AppWindowRig.UntilAsync(() => dialog.IsReady, "the plan");
        });
        Assert.Equal(("Home", true, true, "Safe"), (dialog.Name, dialog.OffersSmall, dialog.IsSmall, Assert.Single(dialog.LeftOut).Card));
        Assert.Matches(@"^\d+ MB$", dialog.SmallSize);
        Assert.NotEqual(dialog.SmallSize, dialog.CompleteSize);
        dialog.Folder = place;
        dialog.Name = "My Pad";
        TimeSpan writing = await UiPause.LongestAsync(() => dialog.ExportCommand.ExecuteAsync(null));
        Assert.Null(dialog.Problem);
        Assert.Equal((Path.Combine(place, "My Pad"), "Close"), (dialog.MadeFolder, dialog.CancelLabel));
        Assert.True(File.Exists(Path.Combine(place, "My Pad", "My Pad.exe")));
        dialog.ShowCommand.Execute(null);
        output.WriteLine($"longest pause: dialog {opening.TotalMilliseconds:0} ms, export {writing.TotalMilliseconds:0} ms; {dialog.SmallSize}, {dialog.CompleteSize}");
        Assert.True(opening < UiPause.Allowed && writing < UiPause.Allowed);
        window.Close();

        // The same name again, a cancel while it writes, and closing the dialog while it writes.
        window = await DialogAsync(rig, AppTarget.Pad(rig.Pad.Id));
        dialog = (ExportAsAppViewModel)window.DataContext;
        await AppWindowRig.UntilAsync(() => dialog.IsReady, "the plan");
        (dialog.Folder, dialog.Name) = (place, "My Pad");
        await dialog.ExportCommand.ExecuteAsync(null);
        Assert.Contains("already", dialog.Problem, StringComparison.Ordinal);
        dialog.Name = "Other";
        Assert.Null(dialog.Problem);
        Task work = dialog.ExportCommand.ExecuteAsync(null);
        await AppWindowRig.UntilAsync(() => dialog.Progress > 0, "the start");
        dialog.CancelCommand.Execute(null);
        await work;
        Assert.Equal("Cancelled. Nothing was written.", dialog.Problem);
        work = dialog.ExportCommand.ExecuteAsync(null);
        await AppWindowRig.UntilAsync(() => dialog.IsExporting, "the start");
        window.Close();
        await work;
        Assert.Equal([Path.Combine(place, "My Pad")], Directory.EnumerateFileSystemEntries(place));
    });

    /// <summary>A visible window waits for the drawing each time it changes its size.</summary>
    [Fact]
    public void TheDialog_OpensAtItsSize_AndWithASkeletonWhenTheReadingIsSlow() => Run(async rig =>
    {
        await rig.NewAsync(CanvasItemType.Secret, null, "Safe");
        ExportPlan plan = await ActivatorUtilities.CreateInstance<AppExporter>(rig.AppServices).PlanAsync(AppTarget.Pad(rig.Pad.Id));

        (ExportAsAppWindow window, ExportAsAppViewModel dialog, List<double> heights) = New(_ => Task.FromResult(plan));
        await window.OpenAsync();
        await Task.Delay(300);
        Assert.True(window.IsVisible && dialog.IsReady);
        Assert.Single(heights.Distinct());
        double filled = window.ActualHeight;
        Assert.Equal([true, false], Choices());
        window.Close();

        var reading = new TaskCompletionSource<ExportPlan>();
        (window, dialog, heights) = New(_ => reading.Task);
        await window.OpenAsync();
        await Task.Delay(300);
        Assert.True(window.IsVisible && dialog.IsLoading && Assert.Single(AppWindowRig.In<Skeleton>(window)).IsVisible);
        Assert.Single(heights.Distinct());
        TimeSpan filling = await UiPause.LongestAsync(async () =>
        {
            reading.SetResult(plan);
            await AppWindowRig.UntilAsync(() => dialog.IsReady, "the plan");
        });
        output.WriteLine($"longest pause: filling after slow reading {filling.TotalMilliseconds:0} ms");
        Assert.True(filling < UiPause.Allowed);
        Assert.Equal(filled, window.ActualHeight, 1.0);
        Assert.Equal([true, false], Choices());
        window.Close();

        // A closed dialog, whose buttons may still be there, does not change the choice of the next one.
        for (int i = 0; i < 3; i++)
        {
            (window, dialog, _) = New(_ => Task.FromResult(plan));
            await window.OpenAsync();
            Assert.Equal([true, false], Choices());
            dialog.IsComplete = i == 1;
            Assert.Equal([i != 1, i == 1], Choices());
            window.Close();
        }

        // Closed before it is shown: it does not come up.
        foreach (int after in (int[])[0, 80])
        {
            (window, _, _) = New(async ct =>
            {
                await Task.Delay(Timeout.Infinite, ct);
                return plan;
            });
            Task opening = window.OpenAsync();
            await Task.Delay(after);
            window.Close();
            await opening;
            Assert.False(window.IsVisible);
        }

        bool?[] Choices() => [.. AppWindowRig.In<RadioButton>(window).Select(b => b.IsChecked)];

        (ExportAsAppWindow, ExportAsAppViewModel, List<double>) New(Func<CancellationToken, Task<ExportPlan>> read)
        {
            var model = new ExportAsAppViewModel("Home", false, new ExportServices(read, (_, _, _, _) => Task.FromResult(new MadeApp(string.Empty, 0, 0, [])), rig.NewFolder("Place"), () => null, _ => { }, ex => Assert.Fail(ex.ToString())));
            var made = new ExportAsAppWindow(model);
            var seen = new List<double>();
            made.SizeChanged += (_, e) => seen.Add(e.NewSize.Height);
            return (made, model, seen);
        }
    });

    [Fact]
    public void TheMenus_OfferIt_AndSayWhyNot() => Run(async rig =>
    {
        CanvasItemViewModel note = await rig.NewAsync(CanvasItemType.Text, "tea", "Shopping");
        CanvasItemViewModel safe = await rig.NewAsync(CanvasItemType.Secret, null, "Safe");
        App.Actions.ActionDescriptor Export(CanvasItemViewModel card) => card.GetActions(rig.H.Board.CreateActionContext()).Single(a => a.Id == "asApp").ResolveChildren().Single(a => a.Id == "asApp.exportCard");
        Assert.True(Export(note).IsEnabled);
        Assert.False(Export(safe).IsEnabled);
        Assert.Equal("This card cannot be exported: it holds a secret.", Export(safe).ToolTip);

        AppWindow window = await rig.OpenAsync(note);
        Assert.True(AppWindowRig.Entry(window.ViewModel.Menu(), "Export as App…").IsEnabled);
        await AppWindowRig.CloseAsync(window);
        window = await rig.OpenAsync(safe);
        Assert.False(AppWindowRig.Entry(window.ViewModel.Menu(), "Export as App: not for this card, it holds a secret").IsEnabled);
        await AppWindowRig.CloseAsync(window);
        rig.H.Main.ExportPadAsApp!(rig.Pad.Id);
        await AppWindowRig.UntilAsync(() => Dialogs().Any(d => d.IsVisible), "the dialog");
        rig.H.Main.ExportPadAsApp(rig.Pad.Id);
        await Task.Delay(300);
        Assert.Single(Dialogs()).Close();
    });

    [Fact]
    public void AnExportedApp_HasNoWayOut() => Run(async rig =>
    {
        CanvasItemViewModel timer = await rig.NewAsync(CanvasItemType.Timer, null, "Tea");
        using var host = new AppWindowsHost(rig.AppServices, rig.H.Main, new AppShortcutFolders(rig.Desktop, rig.Startup, rig.Program), isExported: true);
        host.Attach(rig.Full);
        Assert.True(await host.OpenAsync(AppTarget.Card(timer.Id)));
        AppWindowViewModel window = Assert.Single(host.Windows).ViewModel;
        await HiddenDesktop.SettleAsync();
        string[] menu = [.. window.Menu().Where(m => !m.IsSeparator).Select(m => m.Label)];
        Assert.Equal(["Name…", "Icon", "Always on Top", "See-through", "Remember Size and Place", "Close"], menu);
        Assert.DoesNotContain(window.Card!.GetActions(window.Board.CreateActionContext()), a => a.Id is "card.delete" or "card.duplicate" || a.Id.StartsWith("asApp", StringComparison.Ordinal));

        Assert.True(await host.OpenAsync(AppTarget.Pad(rig.Pad.Id)));
        AppWindowViewModel pad = host.Windows.Last().ViewModel;
        ElementDefinition[] offered = [.. pad.ElementsToolbarEntries.Cast<ElementDefinition>()];
        Assert.Contains(offered, e => e.Type == CanvasItemType.Text);
        Assert.DoesNotContain(offered, e => e.Type is CanvasItemType.Secret or CanvasItemType.Command or CanvasItemType.Chat or CanvasItemType.Terminal or CanvasItemType.RequestChain or CanvasItemType.TestServer or CanvasItemType.Ssh or CanvasItemType.TeamsChat or CanvasItemType.FolderShortcut);

        // What asks for the full window is closed again and said.
        rig.Full.IsOpen = false;
        rig.H.Main.Settings.IsOpen = true;
        await AppWindowRig.UntilAsync(() => !rig.H.Main.Settings.IsOpen, "the settings close");
        Assert.Contains(rig.Notifications.Notifications, n => n.Title == "Not in this app");
        rig.Full.IsOpen = false; // the rig's own host, an ordinary one, opened it
        foreach (AppWindow open in host.Windows.ToList())
        {
            await AppWindowRig.CloseAsync(open);
        }

        await AppWindowRig.UntilAsync(() => rig.Full.Ended == 1, "the end");
    });

    [Fact]
    public void Pictures() => Run(async rig =>
    {
        await rig.NewAsync(CanvasItemType.Text, "tea, see C:\\Temp\\list.txt", "Shopping");
        await rig.NewAsync(CanvasItemType.Secret, null, "Safe");
        await rig.NewAsync(CanvasItemType.Terminal, null, "Shell");
        await rig.NewAsync(CanvasItemType.Command, null, "تشغيل الاختبارات");
        await rig.NewAsync(CanvasItemType.Chat, null, "Ideas");
        await rig.NewAsync(CanvasItemType.Repository, null, "مستودع الموقع");
        foreach ((string theme, string name, string file) in (ValueTuple<string, string, string>[])[("Light", "Weekly Plan", "light"), ("Dark", "Weekly Plan", "dark"), ("Light", "خطة الأسبوع", "arabic")])
        {
            rig.Theme = theme;
            ExportAsAppWindow window = await DialogAsync(rig, AppTarget.Pad(rig.Pad.Id));
            var dialog = (ExportAsAppViewModel)window.DataContext;
            await AppWindowRig.UntilAsync(() => dialog.IsReady, "the plan");
            (dialog.Name, dialog.Folder) = (name, @"D:\Apps");
            await Task.Delay(200);
            await HiddenDesktop.SettleAsync();
            CardPictures.Save((FrameworkElement)window.Content, "export-" + file, 1.5);
            if (file == "dark")
            {
                (dialog.Folder, dialog.IsComplete) = (rig.NewFolder("Place"), true);
                Task work = dialog.ExportCommand.ExecuteAsync(null);
                await AppWindowRig.UntilAsync(() => dialog.Progress > 0.4 || dialog.IsDone, "the middle");
                await HiddenDesktop.SettleAsync();
                CardPictures.Save((FrameworkElement)window.Content, "export-running", 1.5);
                await work;
                await HiddenDesktop.SettleAsync();
                CardPictures.Save((FrameworkElement)window.Content, "export-done", 1.5);
            }

            window.Close();
        }
    });

    /// <summary>What the dialog says about the environment variables of a Deploy card.</summary>
    [Fact]
    public void Pictures_OfTheVariables() => Run(async rig =>
    {
        await rig.NewAsync(CanvasItemType.Text, "tea", "Shopping");
        ExportPlan plan = await ActivatorUtilities.CreateInstance<AppExporter>(rig.AppServices).PlanAsync(AppTarget.Pad(rig.Pad.Id));
        plan = plan with { Variables = new ExportedVariables([], ["SHOP_COLOR", "SHOP_DATABASE", "SMTP_HOST"], ["SHOP_API_KEY"]) };
        foreach (string theme in (string[])["Light", "Dark"])
        {
            rig.Theme = theme;
            var dialog = new ExportAsAppViewModel("Company server", false, new ExportServices(_ => Task.FromResult(plan), (_, _, _, _) => Task.FromResult(new MadeApp(string.Empty, 0, 0, [])), @"D:\Apps", () => null, _ => { }, ex => Assert.Fail(ex.ToString())));
            var window = new ExportAsAppWindow(dialog);
            await window.OpenAsync();
            await AppWindowRig.UntilAsync(() => dialog.IsReady, "the plan");
            Assert.True(dialog.HasSecretVariables);
            Assert.False(dialog.WithSecretValues);
            await Task.Delay(200);
            await HiddenDesktop.SettleAsync();
            CardPictures.Save((FrameworkElement)window.Content, $"wired-export-{theme}", 2);
            window.Close();
        }
    });

    /// <summary>What the dialog says about the published files of a Deploy card, before and after packing them.</summary>
    [Fact]
    public void Pictures_OfThePublishedFiles() => Run(async rig =>
    {
        await rig.NewAsync(CanvasItemType.Text, "tea", "Shopping");
        ExportPlan plan = await ActivatorUtilities.CreateInstance<AppExporter>(rig.AppServices).PlanAsync(AppTarget.Pad(rig.Pad.Id));
        DeployedVersion Published(string name, long bytes, int files, PackedFiles? packed) => new(Guid.NewGuid(), Guid.NewGuid(), name, true, new DeployVersion("v", default, "", bytes, files, packed), "", "");
        ExportPlan open = plan with { Deployed = new DeployedFiles([Published("Shop", 90_000_000, 4_200, null), Published("Admin", 31_000_000, 812, null)], ["appsettings.json › ConnectionStrings:Shop"]) };
        ExportPlan packed = plan with { Deployed = new DeployedFiles([Published("Shop", 90_000_000, 4_200, new PackedFiles("", 50_000_000))], []) };
        foreach (string theme in (string[])["Light", "Dark"])
        {
            rig.Theme = theme;
            (ExportAsAppWindow window, ExportAsAppViewModel dialog) = await ShowAsync(open, new MadeApp(@"D:\Apps\Company server", 290_000_000, 68_000_000, [@"config\mail.json"]));
            Assert.StartsWith("up to ", dialog.SmallSize, StringComparison.Ordinal);
            Assert.StartsWith("The published files go along as one zip file for each deployed app: 5,012 files, ", dialog.DeployedText, StringComparison.Ordinal);
            Assert.Null(dialog.PackedText);
            CardPictures.Save((FrameworkElement)window.Content, $"zip-export-{theme}", 2);
            await dialog.ExportCommand.ExecuteAsync(null);
            Assert.Contains("The 5,012 published files are in 2 zip files, ", dialog.PackedText, StringComparison.Ordinal);
            Assert.Contains(@"config\mail.json", dialog.FoundText, StringComparison.Ordinal);
            await HiddenDesktop.SettleAsync();
            CardPictures.Save((FrameworkElement)window.Content, $"zip-export-done-{theme}", 2);
            window.Close();
        }

        (ExportAsAppWindow last, ExportAsAppViewModel again) = await ShowAsync(packed, new MadeApp("", 0, 50_000_000, []));
        Assert.DoesNotContain("up to", again.SmallSize, StringComparison.Ordinal);
        Assert.Null(again.FoundText);
        last.Close();

        async Task<(ExportAsAppWindow, ExportAsAppViewModel)> ShowAsync(ExportPlan what, MadeApp made)
        {
            var dialog = new ExportAsAppViewModel("Company server", true, new ExportServices(_ => Task.FromResult(what), (_, _, _, _) => Task.FromResult(made), @"D:\Apps", () => null, _ => { }, ex => Assert.Fail(ex.ToString())));
            var window = new ExportAsAppWindow(dialog);
            await window.OpenAsync();
            await AppWindowRig.UntilAsync(() => dialog.IsReady, "the plan");
            await Task.Delay(200);
            await HiddenDesktop.SettleAsync();
            return (window, dialog);
        }
    });

    private static IEnumerable<ExportAsAppWindow> Dialogs() => System.Windows.Application.Current.Windows.OfType<ExportAsAppWindow>();

    private static async Task<ExportAsAppWindow> DialogAsync(AppWindowRig rig, AppTarget target)
    {
        await rig.Host.ExportAsync(target);
        return Assert.Single(Dialogs());
    }
}
