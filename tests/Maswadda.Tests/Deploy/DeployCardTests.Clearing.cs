using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Maswadda.App.Actions;
using Maswadda.App.Elements;
using Maswadda.Application.Deploy;
using Maswadda.Domain.Entities;
using Maswadda.Infrastructure.Configuration;
using Maswadda.Infrastructure.Deploy;
using Maswadda.Tests.Elements;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.Deploy;

/// <summary>"Clear published" and "Republish". The Recycle Bin is a pretend.</summary>
public sealed partial class DeployCardTests
{
    private PretendBin Bin => field ??= new PretendBin(Path.Combine(_folder, "bin"));

    [Fact]
    public async Task Republish_BuildsAtOnce_WithWhatTheRowHas()
    {
        _publisher.Choices = _publisher.Choices with { Environments = ["production", "staging"] };
        DeployElementViewModel card = await AddAsync(Project("shop", versions: 0, source: Source("shop")) with { Environment = "staging", Folder = Path.Combine(Out, "shop") }, Project("api", source: Source("api")), Project("site"));
        (DeployRow shop, DeployRow api) = (card.Rows[0], card.Rows[1]);
        Assert.Equal(("Publish", "Publish", "Republish"), (shop.RepublishText, shop.RepublishTip, api.RepublishTip));
        Assert.Equal((false, "It was added published, so there is nothing to build"), (card.Rows[2].RepublishCommand.CanExecute(null), card.Rows[2].RepublishTip));

        _publisher.Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task first = RunAsync(shop.RepublishCommand), second = RunAsync(api.RepublishCommand);
        await Eventually.TrueAsync(() => _publisher.Requests.Count == 2);
        Assert.Equal((false, "It is being published"), (shop.RepublishCommand.CanExecute(null), shop.RepublishTip));
        _publisher.Gate.SetResult();
        await Task.WhenAll(first, second);
        Assert.Equal((false, 0, "staging", 1, 2, "Republish"), (card.HasAsk, _dialogs.Asked.Count, _publisher.Requests.Single(r => r.Source == shop.Project.Source).Environment, shop.Project.Versions.Count, _publisher.Requests.Count, shop.RepublishTip));
        Assert.True(File.Exists(Path.Combine(Out, "shop", "shop.dll")));
        Assert.Empty(_iis.Taken());

        // After a failure it can be clicked again.
        _publisher.Fails = new DeployException("The build failed.");
        await RunAsync(shop.RepublishCommand);
        Assert.Equal(("Publish failed", true), (shop.StateText, shop.RepublishCommand.CanExecute(null)));
        _publisher.Fails = null;
        await RunAsync(shop.RepublishCommand);
        Assert.Equal((4, null), (_publisher.Requests.Count, shop.Reason));
    }

    [Fact]
    public async Task Clear_FromThePublishFolder_DeletesOnlyWhatMaswaddaPutThere()
    {
        _published.Real = new PublishFolder(new MaswaddaStorageOptions { DataDirectory = Path.Combine(_folder, "data") });
        DeployElementViewModel card = await AddAsync(Project("shop", source: Source("shop")), Project("api", source: Source("api")), Project("web", source: Source("web")));
        Assert.Equal([false, true, true], card.ClearChoices.Select(c => c.IsEnabled));
        Assert.Equal("There is no publish folder", card.ClearChoices[0].ToolTip);
        Directory.CreateDirectory(Out);
        _creation.Folder = Out;
        await RunAsync(Choice(card.PublishFolderChoices, "deploy.folder.choose"));
        await RunAsync(card.Rows[0].RepublishCommand);
        await RunAsync(card.Rows[1].RepublishCommand);
        Directory.CreateDirectory(Path.Combine(Out, "web"));
        await File.WriteAllTextAsync(Path.Combine(Out, "web", "index.html"), "mine");
        await File.WriteAllTextAsync(Path.Combine(Out, "api", "mine.txt"), "mine");
        int versions = card.Rows.Sum(r => r.Project.Versions.Count);

        _dialogs.Accept = false;
        await RunAsync(Choice(card.ClearChoices, "deploy.clear.folder"));
        string asked = Assert.Single(_dialogs.Asked);
        Assert.All(["Delete 1 publish folder?", Path.Combine(Out, "shop"), "api: “mine.txt”", "web: ", "Maswadda did not put there", "can't be undone"], t => Assert.Contains(t, asked, StringComparison.Ordinal));
        Assert.True(Directory.Exists(Path.Combine(Out, "shop")));
        Assert.Null(card.Notice);

        _dialogs.Accept = true;
        await RunAsync(Choice(card.ClearChoices, "deploy.clear.folder"));
        Assert.Equal((false, true, true), (Directory.Exists(Path.Combine(Out, "shop")), File.Exists(Path.Combine(Out, "api", "mine.txt")), File.Exists(Path.Combine(Out, "web", "index.html"))));
        Assert.StartsWith("Cleared 1 publish folder, ", card.Notice, StringComparison.Ordinal);
        Assert.Contains("Stays:\napi: “mine.txt”", card.Notice, StringComparison.Ordinal);
        Assert.Equal(versions, card.Rows.Sum(r => r.Project.Versions.Count));
        Assert.Empty(_iis.Taken());

        // One project, from the menu of its row; there is nothing any more.
        _dialogs.Asked.Clear();
        ActionDescriptor own = card.Rows[0].BuildMenu().Single(a => a.Id == "deploy.clear");
        await RunAsync(Choice([.. own.LazyChildren!()], "deploy.clear.folder"));
        Assert.Equal(("Nothing of these projects is in the publish folder.", 0), (card.Notice, _dialogs.Asked.Count));
    }

    [Fact]
    public async Task Clear_FromTheSource_PutsTheBuildOutputIntoTheBin()
    {
        string shop = Source("shop"), ready = Path.Combine(Source("shop", "bin", "Release", "net10.0", "publish"), "shop.dll");
        await File.WriteAllTextAsync(Path.Combine(shop, "shop.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />");
        await File.WriteAllTextAsync(ready, "program");
        DeployElementViewModel card = await AddAsync(Project("shop", source: shop), Project("again", source: shop), Project("gone", source: Path.Combine(_folder, "work", "gone")), Project("site"));
        await RunAsync(Choice(card.ClearChoices, "deploy.clear.source"));
        Assert.Contains("Put 1 build folder into the Recycle Bin?", Assert.Single(_dialogs.Asked), StringComparison.Ordinal);
        Assert.Equal([Path.GetDirectoryName(ready)!], Bin.Taken);
        Assert.True(File.Exists(Path.Combine(shop, "shop.csproj")));
        Assert.Contains("into the Recycle Bin.", card.Notice, StringComparison.Ordinal);
        Assert.Contains("gone: Not found", card.Notice, StringComparison.Ordinal);
        Assert.Single(card.Rows[0].Project.Versions);
        await RunAsync(Choice(card.ClearChoices, "deploy.clear.source"));
        Assert.StartsWith("There is no build output in the source folders.", card.Notice, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Clear_FromTheCard_KeepsTheLiveVersion_AndLeavesIisAlone()
    {
        DeployElementViewModel card = await AddAsync(Project("shop", versions: 2), Project("api", versions: 2, source: Source("api")));
        (DeployRow shop, DeployRow api) = (card.Rows[0], card.Rows[1]);
        await RunAsync(shop.DeployCommand);
        string live = shop.Live!;
        string old = _files.FolderOf(card.Id, shop.Project.Id, shop.Project.Versions.Single(v => v.Id != live).Id);
        _iis.Taken();
        await RunAsync(Choice(card.ClearChoices, "deploy.clear.card"));
        Assert.Contains("Delete 3 versions from this card?", Assert.Single(_dialogs.Asked), StringComparison.Ordinal);
        Assert.Equal((live, "Running", 0, "Not published"), (Assert.Single(shop.Project.Versions).Id, shop.StateText, api.Project.Versions.Count, api.StateText));
        Assert.Equal((false, true), (Directory.Exists(old), Directory.Exists(_files.FolderOf(card.Id, shop.Project.Id, live))));
        Assert.Contains("shop: The live version stays", card.Notice, StringComparison.Ordinal);
        Assert.Empty(_iis.Taken());
        Assert.Equal((false, "The live version stays"), (Entry().IsEnabled, Entry().ToolTip));

        // Which one is live is not known without IIS.
        _iis.Readiness = _iis.Readiness with { Connected = false };
        await RunAsync(card.RefreshCommand);
        Assert.Contains("Connect first", Entry().ToolTip, StringComparison.Ordinal);

        ActionDescriptor Entry() => card.ClearChoices.Single(c => c.Id == "deploy.clear.card");
    }

    [Fact]
    public async Task Clear_WaitsForNoPublish_CanBeStopped_AndSaysWhyItIsOff()
    {
        DeployElementViewModel empty = await AddAsync();
        Assert.Equal((false, "There is no project in this list"), (empty.CanClearPublished, empty.ClearTip));
        DeployElementViewModel fresh = await AddAsync(Project("site", versions: 0));
        Assert.Equal((false, "Nothing is published from here"), (fresh.CanClearPublished, fresh.ClearTip));

        DeployElementViewModel card = await AddAsync(Project("shop", source: Source("shop")), Project("api", source: Source("api")), Project("web", source: Source("web")));
        _creation.Folder = Out;
        await RunAsync(Choice(card.PublishFolderChoices, "deploy.folder.choose"));
        await RunAsync(card.PublishAllCommand);

        // One is being published: it is left out and named.
        _publisher.Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task publish = RunAsync(card.Rows[0].RepublishCommand);
        await Eventually.TrueAsync(() => card.Rows[0].IsBusy);
        Assert.False(card.Rows[0].BuildMenu().Single(a => a.Id == "deploy.clear").IsEnabled);
        _published.RemoveGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task clear = RunAsync(Choice(card.ClearChoices, "deploy.clear.folder"));
        await Eventually.TrueAsync(() => card.Rows[1].IsBusy);
        Assert.Contains("shop: It is being published", Assert.Single(_dialogs.Asked), StringComparison.Ordinal);
        Assert.Equal(("Clearing", "Its published files are being cleared", (DeployState?)null), (card.Rows[1].StateText, card.Rows[1].RepublishTip, DeployStates.Of(card.Rows[1].Project.Id)));
        Assert.True(card.CanClearPublished);
        await RunAsync(Assert.Single(card.ClearChoices).Command!);
        await clear;
        Assert.All(["api", "web"], n => Assert.True(Directory.Exists(Path.Combine(Out, n))));
        Assert.StartsWith("Nothing was cleared. It was stopped", card.Notice, StringComparison.Ordinal);
        Assert.Equal((false, false), (card.Rows[1].IsBusy, card.Rows[2].IsBusy));
        _publisher.Gate.SetResult();
        await publish;

        // The row's own "Cancel" stops only its project; a folder in use is named.
        _published.RemoveGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        clear = RunAsync(Choice(card.ClearChoices, "deploy.clear.folder"));
        await Eventually.TrueAsync(() => card.Rows[0].IsBusy);
        await RunAsync(card.Rows[0].CancelCommand);
        await Eventually.TrueAsync(() => card.Rows[1].IsBusy);
        _published.RemoveFails = new DeployException("Another program uses “shop.dll”.");
        _published.RemoveGate.SetResult();
        await clear;
        Assert.Equal("Nothing was cleared.\nStays:\nshop: It was stopped\napi: Another program uses “shop.dll”.\nweb: Another program uses “shop.dll”.", card.Notice);
    }

    /// <summary>The user could read it before and after, but not while it ran.</summary>
    [Fact]
    public Task Clicks_OnTheLog_WhileItIsPublished() => InOwnProcessAsync(nameof(Clicks_OnTheLog_WhileItIsPublished), async () =>
    {
        DeployElementViewModel card = await ShowPadAsync(Project("shop", source: Source("shop")), Project("api", source: Source("api")));
        await RunAsync(card.Rows[0].DeployCommand); // connected, and IIS takes long to answer
        _iis.LogGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _publisher.Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        foreach (double width in new[] { 300.0, 480 })
        {
            card.UpdateSizeFromResize(width, 420, _h.Clock.UtcNow);
            await HiddenDesktop.SettleAsync();
            if (!card.Rows[0].IsBusy)
            {
                await PickAsync(0, "Publish");
                await Eventually.TrueAsync(() => card.Rows[0].IsBusy && _publisher.Output is not null);
                await HiddenDesktop.SettleAsync();
            }

            await HiddenDesktop.HoverAsync(Lines()[1]); // the button needs no mouse over its own row
            Assert.True(SmallCard.In<Button>(Lines()[0]).Single(b => b.IsVisible && NameOf(b) == "Log").IsHitTestVisible);
            Assert.True(NameOf(0).ActualWidth >= 60, $"{NameOf(0).ActualWidth}");
            CardPictures.Save((FrameworkElement)VisualTreeHelper.GetChild(_window, 0), $"publishing-{width}", 1.5);
            await ClickAsync(0, "Log");
            Assert.True(card.ShowsLog);
            await Eventually.TrueAsync(() => card.Log!.Lines.Any(l => l.Text.EndsWith("Building…", StringComparison.Ordinal)));
            _publisher.Output!.Report($"Shop.dll for {width}");
            await Eventually.TrueAsync(() => card.Log!.Lines.Any(l => l.Text.EndsWith($"Shop.dll for {width}", StringComparison.Ordinal)));
            Assert.Equal((true, "Publishing"), (card.Rows[0].IsBusy, card.Rows[0].StateText));
            await HiddenDesktop.SettleAsync();
            CardPictures.Save((FrameworkElement)VisualTreeHelper.GetChild(_window, 0), $"publishing-log-{width}", 1.5);
            await ClickInCardAsync("‹ Back");
        }

        _publisher.Gate.SetResult();
        await Eventually.TrueAsync(() => !card.Rows[0].IsBusy);
        await ClickAsync(0, "Log");
        _iis.LogGate.SetResult([new(DateTimeOffset.Now, DeployLogSource.Windows, false, "started")]);
        await Eventually.TrueAsync(() => card.Log!.Lines.Any(l => l.Text.EndsWith("Windows  started", StringComparison.Ordinal)) && card.Log.Lines.Any(l => l.Text.EndsWith("Building…", StringComparison.Ordinal)));
    });

    [Fact]
    public Task Clicks_ToRepublishAndToClear() => InOwnProcessAsync(nameof(Clicks_ToRepublishAndToClear), async () =>
    {
        DeployElementViewModel card = await ShowPadAsync(Project("shop", versions: 0, source: Source("shop")), Project("site", versions: 2));
        DeployRow shop = card.Rows[0];
        Assert.Equal("Publish", (await ButtonsAsync(0))[1].Tip);
        Assert.DoesNotContain(await ButtonsAsync(1), b => b.Name is "Publish" or "Republish");
        await ClickAsync(0, "Publish");
        await Eventually.TrueAsync(() => shop.Project.Versions.Count == 1 && !shop.IsBusy);
        await ClickAsync(0, "Republish");
        await Eventually.TrueAsync(() => _publisher.Requests.Count == 2 && !shop.IsBusy);
        Assert.Equal((false, 0), (card.HasAsk, _dialogs.Asked.Count));

        // One project from its row, then all from the button of the card.
        await PickAsync(1, "Clear Published", then: "From This Card…");
        await Eventually.TrueAsync(() => card.Rows[1].Project.Versions.Count == 0 && !card.Rows[1].IsBusy);
        Assert.Equal((1, "Not published"), (shop.Project.Versions.Count, card.Rows[1].StateText));
        await ClickInCardAsync("Clear published");
        await ChooseAsync("From This Card…");
        await Eventually.TrueAsync(() => shop.Project.Versions.Count == 0 && !shop.IsBusy && card.Notice is not null);
        Assert.Equal((2, "Not published"), (_dialogs.Asked.Count, shop.StateText));
        Assert.Empty(_iis.Taken());

        // Narrow, it is a sign, and it opens the same menu. Nothing covers anything else.
        _creation.Folder = Out;
        await RunAsync(Choice(card.PublishFolderChoices, "deploy.folder.choose"));
        foreach ((double width, FlowDirection direction) in new[] { (480.0, FlowDirection.LeftToRight), (400, FlowDirection.LeftToRight), (300, FlowDirection.LeftToRight), (300, FlowDirection.RightToLeft) })
        {
            card.Direction = direction;
            card.UpdateSizeFromResize(width, 420, _h.Clock.UtcNow);
            await HiddenDesktop.SettleAsync();
            Button[] bottom = [.. new[] { "+ Add project", "Scan variables", "Clear published", "Publish folder" }.Select(n => SmallCard.In<Button>(_padControl).Single(b => b.IsVisible && b.DataContext == card && NameOf(b) == n))];
            Rect[] places = [.. bottom.Select(b => b.TransformToAncestor(_padControl).TransformBounds(new Rect(b.RenderSize)))];
            Rect whole = SmallCard.In<DeployPanel>(_padControl).Single() is var panel ? panel.TransformToAncestor(_padControl).TransformBounds(new Rect(panel.RenderSize)) : default;
            Assert.All(places, (p, i) => Assert.True(p.Width > 14 && whole.Contains(p) && places.Skip(i + 1).All(o => Rect.Intersect(p, o) is { Width: < 1 } or { IsEmpty: true }), $"{NameOf(bottom[i])} at {width}: {p} in {whole}"));
            Assert.All(new[] { 0, 1 }, i => Assert.True(NameOf(i).ActualWidth >= 60, $"{width}: {NameOf(i).ActualWidth}"));
            await ClickAsync(bottom[2]);
            Assert.Equal(["From the Publish Folder…", "From the Source Folders…", "- From This Card…: There are no published files on this card"], TakeMenu());
            CardPictures.Save((FrameworkElement)VisualTreeHelper.GetChild(_window, 0), $"clear-{width}-{direction}", 1.5);
        }
    });

    [Fact]
    public void PicturesOfClearing() => HiddenDesktop.Run(async () =>
    {
        foreach (string theme in new[] { "Light", "Dark" })
        {
            DeployElementViewModel card = await AddAsync(Project("Shop", versions: 2, source: Source("Shop")), Project("Shop API", source: Source("Shop API")), Project("Reports", source: Source("Reports")));
            card.Title = "Company server";
            _published.Real = new PublishFolder(new MaswaddaStorageOptions { DataDirectory = Path.Combine(_folder, "data") });
            _creation.Folder = Path.Combine(_folder, theme);
            await RunAsync(Choice(card.PublishFolderChoices, "deploy.folder.choose"));
            await RunAsync(card.PublishAllCommand);
            card.UpdateSizeFromResize(480, 300, _h.Clock.UtcNow);
            await SaveAsync("clear-card");
            await File.WriteAllTextAsync(Path.Combine(_folder, theme, "Reports", "mine.txt"), "mine");
            await RunAsync(Choice(card.ClearChoices, "deploy.clear.folder"));
            await SaveAsync("clear-done");
            card.Direction = FlowDirection.RightToLeft;
            await SaveAsync("clear-rtl");
            card.Direction = FlowDirection.LeftToRight;
            card.UpdateSizeFromResize(300, 340, _h.Clock.UtcNow);
            await SaveAsync("clear-narrow");
            await RemoveCardsAsync();

            async Task SaveAsync(string name)
            {
                (Window window, _) = await SmallCard.ShowAsync(card, theme);
                (window.Width, window.Height) = (card.Width + 60, card.Height + 90);
                window.Background = (Brush)window.FindResource("CanvasBackgroundBrush");
                await HiddenDesktop.SettleAsync();
                foreach (StackPanel buttons in SmallCard.In<StackPanel>(window).Where(p => p.Name == "Buttons").Take(1))
                {
                    buttons.Opacity = 1; // as under the mouse
                }

                await Task.Delay(300);
                CardPictures.Save((FrameworkElement)VisualTreeHelper.GetChild(window, 0), $"{name}-{theme}", 1.5);
                window.Close();
            }
        }
    });
}
