using System.Windows;
using System.Windows.Media;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.Deploy;
using Maswadda.Application.Elements;
using Maswadda.Tests.Elements;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.Deploy;

/// <summary>A version that IIS has already is deployed again when the user says so, and a deployed project gets another pool.</summary>
public sealed partial class DeployCardTests
{
    [Fact]
    public async Task WhatIsLive_IsDeployedAgain_AfterAQuestion_AndItsBackupStays()
    {
        DeployElementViewModel card = await AddAsync(Project("shop", versions: 1, source: Source("shop")));
        DeployRow row = card.Rows[0];
        await RunAsync(row.DeployCommand);
        await RunAsync(row.PublishAndDeployCommand);
        (string live, string backup) = (row.Live!, row.Installed!.Backup!);
        _iis.Taken();
        _windows.Places.Clear();
        _iis.Changed = new ChangedFiles(true, 5, ["appsettings.json", "a.txt", "b.txt"]);

        Assert.StartsWith("IIS has this version already", row.DeployWay.Tip, StringComparison.Ordinal);
        await RunAsync(row.DeployCommand);
        DeployPlaceViewModel question = Assert.Single(_windows.Places);
        Assert.Equal(("Deploy shop again", "Deploy again", "shop", "8080", "shop", true), (question.Title, question.OkText, question.SiteName, question.Port, question.Pool, question.CanChangeAccount));
        Assert.Equal("5 published files were changed there since the deploy and will be as published again: appsettings.json, a.txt, b.txt…", question.LostText);
        Assert.NotNull(question.VariablesCommand);
        Assert.Equal(["deploy shop shop/"], _iis.Taken());
        Assert.Equal((live, backup), (row.Live, row.Installed!.Backup));

        // The update has it too. It names the files that would be lost, and asks once more before it loses them.
        await card.AskAsync([row], DeployUpdateStart.Deploys);
        Assert.Equal(("Deploy again", true), (card.Update!.DoText, card.Update.Items[0].IsWarning));
        Assert.Contains("will be as published again: appsettings.json", card.Update.Items[0].Why, StringComparison.Ordinal);
        _dialogs.Asked.Clear();
        _dialogs.Accept = false;
        await RunAsync(card.Update.AcceptCommand);
        Assert.Contains("appsettings.json", Assert.Single(_dialogs.Asked), StringComparison.Ordinal);
        Assert.Equal((true, 0), (card.ShowsUpdate, _iis.Taken().Length));
        _dialogs.Accept = true;
        await RunAsync(card.Update.AcceptCommand);
        Assert.Equal(["deploy shop shop/"], _iis.Taken());

        // Never blocked because of the version, also after one that failed. What runs stays.
        _iis.DeployFails = new DeployException("The new files did not start, so the ones from before run again.");
        await RunAsync(row.DeployCommand);
        Assert.Equal(("Deploy failed", live, true), (row.StateText, row.Live, row.DeployCommand.CanExecute(null)));
        _iis.DeployFails = null;

        // An older helper did not note it.
        _iis.Changed = ChangedFiles.NotKnown;
        await RunAsync(row.DeployCommand);
        Assert.StartsWith("Files that somebody changed or added there", _windows.Places[^1].LostText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WhatIsLive_CanGoToAnotherPlaceAndPool_WhenItIsDeployedAgain()
    {
        DeployElementViewModel card = await AddAsync(Project("shop"));
        DeployRow row = card.Rows[0];
        await RunAsync(row.DeployCommand);
        _iis.Taken();
        _windows.Place = w => (w.IsDefaultSite, w.Path, w.Pool) = (true, "/shop", "DefaultAppPool");
        await RunAsync(row.DeployCommand);
        Assert.Equal(["deploy shop Default Web Site/shop"], _iis.Taken());
        Assert.Equal(("/shop", "DefaultAppPool"), (row.Project.Target!.Path, row.Project.Target.Pool));

        // A cancelled question does nothing.
        _windows.Place = null;
        await RunAsync(row.DeployCommand);
        Assert.Empty(_iis.Taken());
    }

    [Fact]
    public async Task DeployAll_TicksWhatIsLiveOnlyWhenAsked_OrWhenThereIsNothingElse()
    {
        DeployElementViewModel card = await AddAsync(Project("shop"), Project("api"), Project("web"));
        await RunAsync(card.Rows[0].DeployCommand);
        await RunAsync(card.Rows[1].DeployCommand);
        _iis.Taken();
        await RunAsync(card.DeployAllCommand);
        DeployUpdate update = card.Update!;
        Assert.Equal([false, false, true], update.Items.Select(i => i.Deploys));
        Assert.Equal((null, "Deploy 1"), (update.DeploysAll, update.DoText));
        update.DeploysAll = true;
        Assert.All(update.Items, i => Assert.True(i.Deploys));
        Assert.Equal("Deploy 3", update.DoText);
        _dialogs.Asked.Clear();
        _iis.Changed = new ChangedFiles(true, 1, ["appsettings.json"]);
        await RunAsync(update.CancelCommand);
        await RunAsync(card.DeployAllCommand);
        update = card.Update!;
        update.DeploysAll = true;
        Assert.Equal([true, true, false], update.Items.Select(i => i.IsWarning));
        await RunAsync(update.AcceptCommand);
        string said = Assert.Single(_dialogs.Asked);
        Assert.Contains("Deploy 2 apps again?", said, StringComparison.Ordinal);
        Assert.Contains("api: 1 published file was changed there since the deploy and will be as published again: appsettings.json", said, StringComparison.Ordinal);
        Assert.Equal(["deploy api api/", "deploy shop shop/", "deploy web web/"], _iis.Taken().Order());

        // All are live: it still opens, with all of them ticked. Nothing is lost, so its button is enough.
        _iis.Changed = new ChangedFiles(true, 0, []);
        await RunAsync(card.DeployAllCommand);
        Assert.Equal((true, "Deploy 3 again"), (card.Update!.DeploysAll, card.Update.DoText));
        _dialogs.Asked.Clear();
        await RunAsync(card.Update.AcceptCommand);
        Assert.Empty(_dialogs.Asked);
        Assert.Equal(3, _iis.Taken().Length);
    }

    [Fact]
    public void PicturesOfDeployingAgain() => HiddenDesktop.Run(async () =>
    {
        foreach ((string theme, double width, FlowDirection direction) in new[] { ("Light", 480.0, FlowDirection.LeftToRight), ("Dark", 480, FlowDirection.LeftToRight), ("Light", 300, FlowDirection.LeftToRight), ("Dark", 300, FlowDirection.RightToLeft) })
        {
            _iis.Reset();
            DeployElementViewModel card = await AddAsync(Project("Shop"), Project("Admin pages"), Project("Reports"));
            await RunAsync(card.RefreshCommand); // it is another computer now
            await RunAsync(card.Rows[0].DeployCommand);
            await RunAsync(card.Rows[1].DeployCommand);
            await RunAsync(card.DeployAllCommand);
            await SaveAsync("1-some-are-live", 330);
            await RunAsync(card.Update!.CancelCommand);
            await RunAsync(card.Rows[2].DeployCommand);
            await RunAsync(card.DeployAllCommand);
            await SaveAsync("2-all-are-live", 330);
            await RunAsync(card.Update!.CancelCommand);
            await RunAsync(card.Rows[0].LiveStopCommand);
            await SaveAsync("3-sheet-with-pool", 380);
            await RemoveCardsAsync();

            async Task SaveAsync(string name, double height)
            {
                card.Title = "Company server";
                card.Direction = direction;
                card.UpdateSizeFromResize(width, height, _h.Clock.UtcNow);
                (Window window, _) = await SmallCard.ShowAsync(card, theme);
                (window.Width, window.Height) = (card.Width + 60, card.Height + 90);
                window.Background = (Brush)window.FindResource("CanvasBackgroundBrush");
                await HiddenDesktop.SettleAsync();
                await Task.Delay(300);
                CardPictures.Save((FrameworkElement)VisualTreeHelper.GetChild(window, 0), $"again-{theme}-{width}-{direction}-{name}", 1.5);
                window.Close();
            }
        }
    });

    /// <summary>The card of an exported app on a server where an earlier copy deployed the same version.</summary>
    [Fact]
    public async Task OnAServer_TheSameVersionIsDeployedAgain_AndItsPoolChanged()
    {
        var target = new DeployTarget("Default Web Site", "/shop", 80, "", "shop");
        DeployProject project = Project("shop") with { Target = target };
        _iis.Pools.Add(new IisPool("shop", IisRunState.Started, IisIdentity.ApplicationPool, "", ["Default Web Site/shop"], true));
        _iis.Install(Installed(project, project.Versions[0], target), new(DeployState.Running, null, project.Versions[0].Id, new Uri("http://localhost/shop")));
        DeployElementViewModel card = await AddAsync(project);
        DeployRow row = card.Rows[0];
        await RunAsync(card.ConnectCommand);
        Assert.Equal((DeployWayState.Quiet, false), (row.DeployWay.State, row.HasSource)); // nothing waits, and it begins at Published
        await RunAsync(row.DeployWay.Command);
        Assert.Equal(("Deploy shop again", true, "/shop"), (Assert.Single(_windows.Places).Title, _windows.Places[0].IsDefaultSite, _windows.Places[0].Path));
        Assert.Equal(["deploy shop Default Web Site/shop"], _iis.Taken());

        _dialogs.Pick = "DefaultAppPool";
        await RunAsync(row.PoolCommand);
        Assert.Equal(["pool of Default Web Site/shop DefaultAppPool"], _iis.Taken());
        Assert.Contains("DefaultAppPool", await StoredAsync(card.Id), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ADeployedProject_GetsAnotherPool_WithoutFiles_AndTheCardRemembersIt()
    {
        DeployElementViewModel card = await AddAsync(Project("shop"));
        DeployRow row = card.Rows[0];
        Assert.Equal((false, "Connect to IIS first"), (row.PoolCommand.CanExecute(null), row.PoolTip));
        await RunAsync(row.DeployCommand);
        _iis.Taken();
        Assert.Equal((true, "shop", "shop"), (row.PoolCommand.CanExecute(null), row.PoolName, row.BuildMenu().Single(a => a.Id == "deploy.pool").ToolTip));

        // One that is there.
        _dialogs.Pick = "DefaultAppPool";
        await RunAsync(row.PoolCommand);
        Assert.Equal(["pool of shop/ DefaultAppPool"], _iis.Taken());
        Assert.Equal(("DefaultAppPool", "DefaultAppPool", "shop, pool DefaultAppPool"), (row.PoolName, row.Project.Target!.Pool, row.PlaceText));

        // A new one, with its account, which the card shows then.
        _dialogs.Pick = "+new";
        _windows.Password = Password;
        _windows.Form = f =>
        {
            f.Name = "fresh";
            f.Account.Choice = DeployIdentityChoice.All.First(c => c.Identity == IisIdentity.ServiceAccount);
            f.Account.UserName = @"CORP\svc";
        };
        await RunAsync(row.PoolCommand);
        Assert.Equal([@"create pool fresh ServiceAccount CORP\svc", "pool of shop/ fresh"], _iis.Taken());
        DeployElementCore stored = DeployElementCore.Load(await StoredAsync(card.Id));
        Assert.Equal(("fresh", @"CORP\svc"), (stored.Data.Projects[0].Target!.Pool, stored.AccountOf("fresh")!.UserName));
        Assert.DoesNotContain(Password, stored.Save(), StringComparison.Ordinal);

        // IIS refuses: the old pool stays, a pool that was made for it goes, and the card says why.
        _iis.PoolFails = new DeployException("Another app in it needs a pool of its own.");
        _windows.Form = f => f.Name = "other";
        await RunAsync(row.PoolCommand);
        Assert.Equal(["create pool other ApplicationPool", "pool of shop/ other", "delete pool other"], _iis.Taken());
        Assert.Equal(("fresh", "fresh", "Another app in it needs a pool of its own."), (row.PoolName, row.Project.Target!.Pool, card.Notice));
        _iis.PoolFails = null;

        // The same one again changes nothing.
        _dialogs.Pick = "fresh";
        await RunAsync(row.PoolCommand);
        Assert.Empty(_iis.Taken());
    }

    [Fact]
    public async Task ThePool_ChangesWithoutFilesOnTheCard_AndInTheWindowOfAMove()
    {
        DeployElementViewModel card = await AddAsync(Project("shop"));
        DeployRow row = card.Rows[0];
        await RunAsync(row.DeployCommand);
        _iis.Taken();

        // Only the pool is another one: nothing is copied.
        _windows.Place = w => w.Pool = "DefaultAppPool";
        await RunAsync(row.PlaceCommand);
        Assert.Equal(["pool of shop/ DefaultAppPool"], _iis.Taken());
        Assert.Equal("DefaultAppPool", row.Project.Target!.Pool);

        // The card has no files any more: the place needs them, the pool does not.
        Directory.Delete(_files.FolderOf(card.Id, row.Project.Id, row.Newest!.Id), recursive: true);
        await RunAsync(card.RefreshCommand);
        Assert.Equal((false, true), (row.PlaceCommand.CanExecute(null), row.PoolCommand.CanExecute(null)));
        Assert.StartsWith("The card has no published files of it on this PC", row.PlaceTip, StringComparison.Ordinal);
        _iis.Pools.Add(new IisPool("spare", IisRunState.Started, IisIdentity.ApplicationPool, "", [], true));
        _dialogs.Pick = "spare";
        await RunAsync(row.PoolCommand);
        Assert.Equal(("spare", "spare"), (row.PoolName, row.Project.Target!.Pool));
    }
}
