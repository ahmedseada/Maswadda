using Maswadda.App.Elements;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Deploy;
using Maswadda.Application.Elements;
using Maswadda.Application.Launcher;
using Maswadda.Application.Ports;
using Maswadda.Application.Sharing;
using Maswadda.Domain.Entities;
using Maswadda.Infrastructure.Configuration;
using Maswadda.Infrastructure.Deploy;
using Maswadda.Tests.Launcher;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.Deploy;

/// <summary>The question before anything is built, the publish folder, names, lists, and how projects come onto the card.</summary>
public sealed partial class DeployCardTests
{
    private string Out => Path.Combine(_folder, "out");

    private static bool HasPublishFolder(DeployElementViewModel card) => card.PublishFolderChoices.Single(a => a.Id == "deploy.folder.none").IsChecked != true;

    [Fact]
    public async Task Adding_PutsThemOnTheCard_AndAsksAndBuildsNothing()
    {
        DeployElementViewModel card = await AddAsync();
        await RunAsync(card.DropCommand, new[] { Source("shop") });
        Assert.Equal((false, "shop", "Not published"), (card.ShowsUpdate, Assert.Single(card.Rows).Name, card.Rows[0].StateText));

        // What is there already is not added again, and what is no project is said.
        await RunAsync(card.DropCommand, new[] { Source("store"), Source("shop"), Path.Combine(_folder, "nothing") });
        Assert.Equal((false, "shop store"), (card.ShowsUpdate, string.Join(' ', card.Rows.Select(r => r.Name))));
        Assert.Contains("Already here: shop", card.Notice, StringComparison.Ordinal);
        Assert.Empty(_publisher.Requests);
        Assert.Empty(_iis.Taken());

        // One button for the first publish and every later one, and it never asks.
        await RunAsync(card.Rows[0].PublishCommand);
        Assert.Equal((false, 1), (card.ShowsUpdate, _publisher.Requests.Count));
        await RunAsync(card.Rows[0].PublishCommand);
        Assert.Equal((false, 2), (card.ShowsUpdate, _publisher.Requests.Count));
    }

    [Fact]
    public async Task PublishAll_BeginsAllAtOnce_SaysWhatOneWaitsFor_AndAFailureOrACancelStopsOnlyThatOne()
    {
        DeployElementViewModel card = await AddAsync();
        Assert.Equal((false, false), (card.HasSources, card.PublishAllCommand.CanExecute(null)));
        await RunAsync(card.DropCommand, new[] { Source("a"), Source("b"), Source("c") });
        Assert.Equal((true, true), (card.HasSources, card.PublishAllCommand.CanExecute(null)));
        _publisher.Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _publisher.Waits = r => Path.GetFileName(r.Source) == "c" ? "Waiting for a: both build Common" : null;
        Task all = RunAsync(card.PublishAllCommand);
        await Eventually.TrueAsync(() => _publisher.Requests.Count == 3 && card.Rows[2].StateText == "Waiting");
        Assert.Equal(("Waiting for a: both build Common", "Publishing", "Publishing"), (card.Rows[2].StateHint, card.Rows[0].StateText, card.Rows[1].StateText));
        Assert.Equal((DeployWayState.Next, "Waiting for a: both build Common"), (card.Rows[2].PublishWay.State, card.Rows[2].Step));
        Assert.False(card.ShowsUpdate);

        // One can be stopped, one that waited goes on, and one more can join.
        await RunAsync(card.Rows[1].CancelCommand);
        await Eventually.TrueAsync(() => !card.Rows[1].IsBusy);
        _publisher.Turn.SetResult();
        await Eventually.TrueAsync(() => card.Rows[2].StateText == "Publishing");
        await RunAsync(card.DropCommand, new[] { Source("d") });
        Task more = RunAsync(card.PublishAllCommand);
        await Eventually.TrueAsync(() => _publisher.Requests.Count == 5);
        _publisher.Gate.SetResult();
        await Task.WhenAll(all, more);
        Assert.Equal(["a", "b", "b", "c", "d"], _publisher.Requests.Select(r => Path.GetFileName(r.Source)).Order());
        Assert.All(card.Rows, r => Assert.Equal((false, 1), (r.IsBusy, r.Project.Versions.Count)));

        // A build that fails is said on its row, and the others are built all the same.
        _publisher.Gate = null;
        _publisher.Fails = new DeployException("It does not build.");
        await RunAsync(card.PublishAllCommand);
        Assert.Equal(9, _publisher.Requests.Count);
        Assert.All(card.Rows, r => Assert.Equal("It does not build.", r.Reason));
        Assert.Empty(_iis.Taken());
    }

    [Fact]
    public async Task DeployAll_GoesOnWithTheOthers_WhenOneFails()
    {
        DeployElementViewModel card = await AddAsync(Project("bad"), Project("good one"), Project("good two"));
        _iis.DeployFails = new DeployException("It did not start.");
        await DeployAllAsync(card);
        Assert.Equal(["It did not start.", null, null], card.Rows.Select(r => r.Reason));
        Assert.Equal(3, _iis.Taken().Count(c => c.StartsWith("deploy", StringComparison.Ordinal)));

        // One that needs what the failed one was going to make does not go alone.
        DeployElementViewModel shared = await AddAsync(Of("bad", "/"), Of("good api", "/api"));
        await DeployAllAsync(shared);
        Assert.Equal(["deploy bad fresh/"], _iis.Taken());
        Assert.StartsWith("good api was not deployed: bad did not get into IIS", shared.Notice, StringComparison.Ordinal);

        DeployProject Of(string name, string path) => Project(name) with { Target = new("fresh", path, 8099, "", "fresh") };
    }

    [Fact]
    public async Task AnUpdate_PublishesAndDeploysWhatIsTicked_AndAFailureStopsOnlyItsOwnApp()
    {
        DeployElementViewModel card = await AddAsync();
        await RunAsync(card.DropCommand, new[] { Source("shop"), Source("store"), Source("api") });
        await RunAsync(card.UpdateCommand);
        Assert.Equal(("Update 3 apps", "Publish 3, then deploy 3", null), (card.Update!.Title, card.Update.DoText, card.Update.RestText));
        Assert.Equal("Not published yet, asks where it goes", card.Update.Items[0].Why);
        Assert.Empty(_publisher.Requests);
        card.Update.Items[2].Publishes = false;
        Assert.False(card.Update.Items[2].Deploys); // there would be nothing to deploy
        _dialogs.Asked.Clear();
        await RunAsync(card.Update.AcceptCommand);
        Assert.Equal(["deploy shop shop/", "deploy store store/"], _iis.Taken().Order());
        Assert.Equal((0, 2, false), (_dialogs.Asked.Count, _publisher.Requests.Count, card.ShowsUpdate)); // it was the question itself

        // Only what waits is listed; the rest comes when it is asked for.
        await RunAsync(card.UpdateCommand);
        Assert.Equal(("Update work api", "Publish and deploy", "Also show 2 others"), (card.Update!.Title, card.Update.DoText, card.Update.RestText));
        card.Update.ShowRestCommand.Execute(null);
        Assert.Equal((3, null, "Publish 1, then deploy 1"), (card.Update.Items.Count(i => i.IsShown), card.Update.RestText, card.Update.DoText));

        // A build that fails leaves its own app as it is, and the others go on.
        card.Update.PublishesAll = true;
        card.Update.DeploysAll = true;
        _publisher.FailsFor = "store";
        await RunAsync(card.Update.AcceptCommand);
        Assert.Equal(["deploy shop shop/", "deploy work api work api/"], _iis.Taken().Order());
        Assert.Equal(["Running", "Publish failed", "Running"], card.Rows.Select(r => r.StateText));
        Assert.All(card.Rows, r => Assert.Null(r.Then));

        // Nothing ticked does nothing, and a place that is not chosen stops it before anything starts.
        await RunAsync(card.AskAllCommand);
        card.Update!.PublishesAll = false;
        card.Update.DeploysAll = false;
        Assert.Equal((false, "Nothing is ticked"), (card.Update.AcceptCommand.CanExecute(null), card.Update.DoText));
        await RunAsync(card.Update.CancelCommand);
        await RunAsync(card.DropCommand, new[] { Source("last") });
        _windows.Place = null;
        int built = _publisher.Requests.Count;
        await card.AskAsync([card.Rows[3]]);
        await RunAsync(card.Update!.AcceptCommand);
        Assert.Equal((true, built, 0), (card.ShowsUpdate, _publisher.Requests.Count, _iis.Taken().Length));
    }

    [Fact]
    public async Task TheRealPublishFolder_IsFilledReplacedAndRenamed_AndNeverLosesWhatTheUserChanged()
    {
        _published.Real = new PublishFolder(new MaswaddaStorageOptions { DataDirectory = Path.Combine(_folder, "data") });
        DeployElementViewModel card = await AddAsync();
        await RunAsync(card.DropCommand, new[] { Source("shop") });
        _creation.Folder = Out;
        await RunAsync(Choice(card.PublishFolderChoices, "deploy.folder.choose"));
        await RunAsync(card.PublishAllCommand);
        DeployRow row = Assert.Single(card.Rows);
        string there = Path.Combine(Out, "shop");
        Assert.Equal((null, true), (row.Warnings, File.Exists(Path.Combine(there, "shop.dll"))));

        await RunAsync(row.PublishCommand);
        Assert.Equal((null, 2), (row.Warnings, _publisher.Requests.Count));

        await RunAsync(row.CommitNameCommand, "Web shop");
        Assert.Equal(("Web shop", null), (row.Name, card.Notice));
        Assert.Equal((false, true), (Directory.Exists(there), File.Exists(Path.Combine(Out, "Web shop", "shop.dll"))));
        await RunAsync(row.PublishCommand);
        Assert.Null(row.Warnings);

        // The user worked in the folder: it stays, the version is on the card, and the row says why.
        string mine = Path.Combine(Out, "Web shop", "mine.txt");
        await File.WriteAllTextAsync(mine, "mine");
        await RunAsync(row.PublishCommand);
        Assert.Contains("The version is on the card, but not in", row.Warnings, StringComparison.Ordinal);
        Assert.Equal("mine", await File.ReadAllTextAsync(mine));
    }

    [Fact]
    public async Task ThePublishFolder_GetsACopyOfEveryPublish_AndTheCardKeepsItsOwn()
    {
        DeployElementViewModel card = await AddAsync();
        await RunAsync(card.DropCommand, new[] { Source("shop"), Source("store") });
        Assert.False(HasPublishFolder(card));
        _creation.Folder = Out;
        await RunAsync(Choice(card.PublishFolderChoices, "deploy.folder.choose"));
        Assert.True(HasPublishFolder(card));
        Assert.Equal([Path.Combine(Out, "shop"), Path.Combine(Out, "store")], card.Rows.Select(r => r.FolderPath));
        await RunAsync(card.PublishAllCommand);
        Assert.All(card.Rows, r => Assert.True(File.Exists(Path.Combine(Out, r.Name, "shop.dll")) && File.Exists(Path.Combine(_files.FolderOf(card.Id, r.Project.Id, r.Newest!.Id), "shop.dll"))));

        // One project with a folder of its own, and one without any.
        _creation.Folder = Path.Combine(_folder, "elsewhere", "Live site");
        await RunAsync(Choice(card.Rows[0].FolderChoices, "deploy.own.choose"));
        await RunAsync(Choice(card.Rows[1].FolderChoices, "deploy.own.card"));
        Assert.Equal((_creation.Folder, "Only in this card"), (card.Rows[0].FolderText, card.Rows[1].FolderText));
        Directory.Delete(Out, recursive: true);
        await RunAsync(card.Rows[0].PublishCommand);
        await RunAsync(card.Rows[1].PublishCommand);
        Assert.True(File.Exists(Path.Combine(_creation.Folder, "shop.dll")));
        Assert.False(Directory.Exists(Out));

        // What is on the card already goes there without a build.
        await RunAsync(Choice(card.Rows[1].FolderChoices, "deploy.own.list"));
        int built = _publisher.Requests.Count;
        await RunAsync(Choice(card.Rows[1].FolderChoices, "deploy.own.copy"));
        Assert.Equal((true, built), (File.Exists(Path.Combine(Out, "store", "shop.dll")), _publisher.Requests.Count));

        // No export, copy, guest, model or search gets the folders.
        CanvasItem item = (await _h.Items.GetByIdAsync(card.Id))!;
        Assert.Contains("elsewhere", item.TextContent, StringComparison.Ordinal);
        foreach (string? text in new[] { DeployElementCore.TextForExport(item.TextContent), DeployElementCore.TextOfCopy(card.Id, item.TextContent), DefaultCardPlainTextProvider.Readable(item) ?? "", System.Text.Json.JsonSerializer.Serialize(SharedCards.From(item, new HashSet<Guid>(), null)) })
        {
            Assert.DoesNotContain("elsewhere", text, StringComparison.Ordinal);
            Assert.DoesNotContain("out", text, StringComparison.Ordinal);
        }

        await RunAsync(Choice(card.PublishFolderChoices, "deploy.folder.none"));
        Assert.False(HasPublishFolder(card));
        Assert.True(File.Exists(Path.Combine(Out, "store", "shop.dll")));
    }

    [Fact]
    public async Task WhenTheCopyFails_OrIsCancelled_TheVersionIsStillOnTheCard()
    {
        DeployElementViewModel card = await AddAsync(Project("shop", source: Source("shop")));
        DeployRow row = card.Rows[0];
        _creation.Folder = Out;
        await RunAsync(Choice(card.PublishFolderChoices, "deploy.folder.choose"));
        _published.Fails = new DeployException("shop.dll is in use by another program.");
        await RunAsync(row.PublishCommand);
        Assert.Equal((1, 1, (string?)null), (_publisher.Requests.Count, row.Project.Versions.Count, row.Reason));
        Assert.Equal($"The version is on the card, but not in {Path.Combine(Out, "shop")}. shop.dll is in use by another program.", row.Warnings);

        // Deploying after it does not hide that.
        await RunAsync(row.PublishAndDeployCommand);
        Assert.Equal(("Running", 2), (row.StateText, _publisher.Requests.Count));
        Assert.Contains("in use", row.Warnings, StringComparison.Ordinal);
        await RunAsync(row.CopyToFolderCommand);
        Assert.Contains("in use", row.Reason, StringComparison.Ordinal);

        _published.Fails = null;
        _published.Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task publish = RunAsync(row.PublishAndDeployCommand);
        await Eventually.TrueAsync(() => row.IsBusy && row.Step == "Copying…");
        string live = row.Live!;
        await RunAsync(row.CancelCommand);
        await publish;
        Assert.Equal((false, false, live), (row.IsBusy, Directory.Exists(Path.Combine(Out, "shop")), row.Live));
        Assert.True(row.HasNew);
        _published.Gate = null;
        await RunAsync(row.CopyToFolderCommand);
        Assert.True(File.Exists(Path.Combine(Out, "shop", "shop.dll")));
        Assert.Null(row.Reason);
    }

    [Fact]
    public async Task AFolderThatCantBeUsed_IsSaidWhenItIsChosen_AndNothingIsBuilt()
    {
        DeployElementViewModel card = await AddAsync();
        await RunAsync(card.DropCommand, new[] { Source("shop") });
        _creation.Folder = Out;
        _published.Problem = "Other files are in this folder.";
        await RunAsync(Choice(card.Rows[0].FolderChoices, "deploy.own.choose"));
        Assert.Equal(("Other files are in this folder.", string.Empty, 0), (card.Notice, card.Rows[0].FolderPath, _publisher.Requests.Count));
        await RunAsync(Choice(card.PublishFolderChoices, "deploy.folder.choose"));
        Assert.Equal((false, "Other files are in this folder."), (HasPublishFolder(card), card.Notice));
    }

    [Fact]
    public async Task ProjectsThatAreAllCalledHost_GetNamesFromTheirFolders_AndNeverTheSameFolder()
    {
        DeployElementViewModel card = await AddAsync();
        await RunAsync(card.DropCommand, new[] { Source("Dalil", "src", "Host"), Source("Khtat", "src", "Host"), Source("Khtat", "src", "Api") });
        Assert.Equal(["Dalil Host", "Khtat Host", "Khtat Api"], card.Rows.Select(r => r.Name));
        _creation.Folder = Out;
        await RunAsync(Choice(card.PublishFolderChoices, "deploy.folder.choose"));
        await NameAsync(card.Rows[1], "dalil host");
        Assert.Equal("Khtat Host", card.Rows[1].Name);
        Assert.Contains("already", card.Notice, StringComparison.Ordinal);
        await NameAsync(card.Rows[1], " ");
        Assert.Equal("Khtat Host", card.Rows[1].Name);
        Assert.Empty(_publisher.Requests);
        await RunAsync(card.PublishAllCommand);
        Assert.Equal(["Dalil Host", "Khtat Api", "Khtat Host"], Directory.GetDirectories(Out).Select(Path.GetFileName).Order());

        // The place window offers the card's name.
        await RunAsync(card.Rows[0].DeployCommand);
        Assert.Equal("deploy Dalil Host Dalil Host/", _iis.Taken()[^1]);
    }

    [Fact]
    public async Task Renaming_RenamesTheFolderThatMaswaddaFilled_AndNeverAnother()
    {
        DeployElementViewModel card = await AddAsync(Project("shop", source: Source("shop")), Project("api", source: Source("api")));
        _creation.Folder = Out;
        await RunAsync(Choice(card.PublishFolderChoices, "deploy.folder.choose"));
        await RunAsync(card.Rows[0].PublishCommand);
        await RunAsync(card.Rows[0].DeployCommand);
        _iis.Taken();
        await NameAsync(card.Rows[0], " Web shop ");
        Assert.Equal(("Web shop", null), (card.Rows[0].Name, card.Notice));
        Assert.Equal(["Web shop"], Directory.GetDirectories(Out).Select(Path.GetFileName));
        Assert.Empty(_iis.Taken());
        Assert.Equal("shop", card.Rows[0].Installed!.Target.Site);

        await NameAsync(card.Rows[1], "WEB SHOP");
        Assert.Equal("api", card.Rows[1].Name);
        Assert.Contains("already", card.Notice, StringComparison.Ordinal);

        // A folder that somebody else made keeps its name.
        Directory.CreateDirectory(Path.Combine(Out, "api"));
        await NameAsync(card.Rows[1], "service");
        Assert.Equal("service", card.Rows[1].Name);
        Assert.Contains("keeps its name", card.Notice, StringComparison.Ordinal);
        Assert.True(Directory.Exists(Path.Combine(Out, "api")));

        // Nor is a folder of its own renamed.
        _creation.Folder = Path.Combine(_folder, "own");
        await RunAsync(Choice(card.Rows[1].FolderChoices, "deploy.own.choose"));
        await RunAsync(card.Rows[1].PublishCommand);
        await NameAsync(card.Rows[1], "other");
        Assert.Equal((_creation.Folder, null), (card.Rows[1].FolderText, card.Notice));
        Assert.True(File.Exists(Path.Combine(_creation.Folder, "shop.dll")));
    }

    [Fact]
    public async Task Lists_HaveTheirOwnProjectsPlacesAndFolder_AndAnOldCardHasOne()
    {
        DeployElementViewModel card = await AddAsync(Project("shop", source: Source("shop")), Project("site"));
        string before = await StoredAsync(card.Id);
        Assert.DoesNotContain("lists", before, StringComparison.Ordinal);
        Assert.DoesNotContain("folder", before, StringComparison.Ordinal);
        Assert.Equal("My apps", card.ListName);
        await RunAsync(card.Rows[0].DeployCommand);
        Assert.Equal("1 of 1 running", card.CountText);

        _dialogs.Prompt = "Live";
        await RunAsync(Choice(card.ListChoices, "deploy.list.copy"));
        Assert.Equal(("Live", "shop", 0, null), (card.ListName, Assert.Single(card.Rows).Name, card.Rows[0].Project.Versions.Count, card.Rows[0].Project.Target)); // what was added published has nothing to build again
        Assert.Equal("Not published", card.Rows[0].StateText);
        await RunAsync(Choice(card.ListChoices, "deploy.list.new"));
        Assert.Contains("already", card.Notice, StringComparison.Ordinal);
        _creation.Folder = Out;
        await RunAsync(Choice(card.PublishFolderChoices, "deploy.folder.choose"));
        Assert.True(HasPublishFolder(card));
        await RunAsync(card.ListChoices[0].Command!);
        Assert.Equal((2, false, "Running"), (card.Rows.Count, HasPublishFolder(card), card.Rows[0].StateText));
        await RunAsync(card.Rows[0].BuildMenu().Single(a => a.Id == "deploy.copyTo").Children[0].Command!);
        await RunAsync(card.ListChoices[1].Command!);
        Assert.Equal(["shop", "shop copy"], card.Rows.Select(r => r.Name));

        _iis.Taken();
        await RunAsync(Choice(card.ListChoices, "deploy.list.delete"));
        Assert.Equal(("My apps", 2, false), (card.ListName, card.Rows.Count, card.ListChoices.Single(a => a.Id == "deploy.list.delete").IsEnabled));
        Assert.Empty(_iis.Taken());
        Assert.True(await _h.Board.UndoAsync());
        Assert.Equal(2, Card(card.Id).ListChoices.Count(a => a.IsChecked is not null));
    }

    [Fact]
    public async Task Rows_AreMoved_Duplicated_AndPasted()
    {
        DeployElementViewModel card = await AddAsync(Project("a", source: Source("a")), Project("b"), Project("c"));
        await RunAsync(card.Rows[0].MoveUpCommand);
        await RunAsync(card.Rows[0].MoveDownCommand);
        Assert.Equal(["b", "a", "c"], card.Rows.Select(r => r.Name));
        await RunAsync(card.Rows[1].DuplicateCommand);
        Assert.Equal(["b", "a", "a copy", "c"], card.Rows.Select(r => r.Name));
        Assert.Empty(card.Rows[2].Project.Versions);
        Assert.Equal(["b", "a", "a copy", "c"], DeployElementCore.Load(await StoredAsync(card.Id)).Data.Projects.Select(p => p.Name));

        _h.Clipboard.NextPayload = new ClipboardPayload(ClipboardPayloadKind.Text, $"{Source("d")}\r\n\"{Source("e")}\"");
        await RunAsync(card.PasteCommand);
        Assert.Equal(["d", "e"], card.Rows.TakeLast(2).Select(r => r.Name));
        _h.Clipboard.NextPayload = new ClipboardPayload(ClipboardPayloadKind.Text, "only words");
        Assert.False(await card.PasteAsync()); // for the pad
        await RunAsync(card.PasteCommand);
        Assert.Contains("Copy a project", card.Notice, StringComparison.Ordinal);
    }

    [Fact]
    public async Task APlaceThatWasChosenBefore_IsNotAskedAgain_AndNothingWasDeployedForIt()
    {
        DeployElementViewModel card = await AddAsync(Project("shop"));
        _windows.Place = w =>
        {
            Assert.Equal(("Place of shop", "Save", false), (w.Title, w.OkText, w.Account.AsksPassword));
            (w.IsDefaultSite, w.Path) = (true, "/shop");
        };
        await RunAsync(card.Rows[0].PlaceCommand);
        Assert.Empty(_iis.Taken());
        Assert.Equal("Default Web Site/shop, pool shop", card.Rows[0].PlaceText);
        _windows.Place = _ => Assert.Fail("It was asked again.");
        await RunAsync(card.Rows[0].DeployCommand);
        Assert.Equal(["deploy shop Default Web Site/shop"], _iis.Taken());

        // The account is changed on the row too, and its password is nowhere.
        _windows.Form = f => (f.Account.Choice, f.Account.UserName) = (DeployIdentityChoice.All.First(c => c.Identity == IisIdentity.ServiceAccount), "svc");
        _windows.Password = Password;
        await RunAsync(card.Rows[0].AccountCommand);
        Assert.Equal(["account shop ServiceAccount svc"], _iis.Taken());
        Assert.DoesNotContain(Password, await StoredAsync(card.Id), StringComparison.Ordinal);
    }

    [Fact]
    public async Task StartAndStopAll_AreForTheProjectsOfTheList()
    {
        DeployElementViewModel card = await AddAsync(Project("shop"), Project("api"), Project("new"));
        await RunAsync(card.Rows[0].DeployCommand);
        await RunAsync(card.Rows[1].DeployCommand);
        _iis.Taken();
        await RunAsync(card.StopAllCommand);
        Assert.Equal(["stop site shop", "stop site api"], _iis.Taken());
        Assert.Equal(("0 of 2 running", false), (card.CountText, card.HasUp));
        await RunAsync(card.StartAllCommand);
        Assert.Equal(["start site shop", "start site api"], _iis.Taken());
        Assert.Equal("2 of 2 running", card.CountText);
    }

    [Fact]
    public async Task APublishOfTheEnvironmentCard_UsesTheNameAndTheFolderHere()
    {
        DeployElementViewModel card = await AddAsync(Project("Shop backend", source: Source("shop")), Project("api", source: Source("other")));
        _creation.Folder = Out;
        await RunAsync(Choice(card.PublishFolderChoices, "deploy.folder.choose"));
        var cards = new DeployCards(_runs, _h.Items, Rewriter(_h), _dialogs, _h.Clock);
        var publishes = new PublishRuns(_publisher, _files, _state, _h.Clock, cards);
        await PublishAsync("Host", Source("shop"));
        await PublishAsync("api", Source("api"));
        Assert.Equal(["Shop backend", "api", "work api"], card.Rows.Select(r => r.Name));
        Assert.Equal(["Shop backend", "work api"], Directory.GetDirectories(Out).Select(Path.GetFileName).Order());

        _published.Fails = new IOException("The disk is full.");
        string last = card.Rows[0].Newest!.Id;
        PublishRun run = await PublishAsync("Host", Source("shop"));
        Assert.Equal(PublishState.Done, run.State);
        Assert.Contains("The disk is full.", run.Reason, StringComparison.Ordinal);
        Assert.NotEqual(last, Assert.Single(card.Rows[0].Project.Versions).Id);

        async Task<PublishRun> PublishAsync(string name, string source)
        {
            Guid service = Guid.NewGuid();
            await publishes.StartAsync(_pad.Id, card.Id, [new PublishItem(service, name, source, null)]);
            PublishRun started = publishes.Find(service)!;
            await started.Ended;
            return started;
        }
    }

    [Fact]
    public async Task TheProjectsOfAnEnvironmentCard_AreTakenOverInOneStep()
    {
        var environmentPublisher = new PretendPublisher { Choices = _publisher.Choices with { Environments = ["production", "staging"] } };
        _publisher.Choices = environmentPublisher.Choices;
        var publishes = new PublishRuns(environmentPublisher, _files, _state, _h.Clock, new DeployCards(_runs, _h.Items, Rewriter(_h), _dialogs, _h.Clock));
        await using EnvironmentTestKit kit = await EnvironmentTestKit.CreateAsync(publishes: publishes);
        string shop = Source("shop"), api = Source("api");
        foreach (string folder in new[] { shop, api })
        {
            await File.WriteAllTextAsync(Path.Combine(folder, "package.json"), """{"scripts":{"build":"x"}}""");
        }

        await kit.Catalog.AddAppsAsync([new LauncherApp { Name = "Host", Path = shop, StartCommand = "npm start" }, new LauncherApp { Name = "Api of the shop", Path = api, StartCommand = "npm start" }, new LauncherApp { Name = "Site", Path = "https://example.com" }], null);
        await EnvironmentTestKit.WaitAsync(() => kit.Card.Rows.Count(r => r.CanPublish) == 2);
        DeployElementViewModel card = await AddAsync();
        await card.AddFromAsync(kit.Card);
        Assert.Equal([("Host", "production"), ("Api of the shop", "production")], card.Rows.Select(r => (r.Name, r.Project.Environment)));
        Assert.Equal([shop, api], card.Rows.Select(r => r.Project.Source));
        Assert.Empty(_publisher.Requests);
        await card.AddFromAsync(kit.Card);
        Assert.False(card.ShowsUpdate);
        Assert.Contains("Already here: Host, Api of the shop", card.Notice, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WhatAnotherCardDeployed_IsSaidOnTheRow_NeverOverwritten_AndTakenOverAfterAQuestion()
    {
        DeployElementViewModel first = await AddAsync(Project("Hello API"));
        _windows.Place = w => (w.IsDefaultSite, w.Path) = (true, "/test/api");
        await RunAsync(first.Rows[0].DeployCommand);
        Guid there = first.Rows[0].Project.Id;
        DeployTarget place = first.Rows[0].Installed!.Target;
        _iis.Taken();

        // The same place from another card, and the same name without a place.
        DeployElementViewModel card = await AddAsync(Project("backend", versions: 2) with { Target = place }, Project("hello api"), Project("other"));
        await RunAsync(card.RefreshCommand);
        DeployRow row = card.Rows[0];
        const string said = "IIS has “Hello API” from another card at /test/api";
        Assert.Equal([said, said, null], card.Rows.Select(r => r.TwinText));
        Assert.Equal(("Not deployed", said, false, "Not deployed from this card"), (row.StateText, row.StateHint, row.ToggleCommand.CanExecute(null), row.ToggleTip));
        string opened = "";
        card.OpenAddress = a => opened = a;
        await RunAsync(row.OpenCommand);
        Assert.Equal("http://localhost/test/api", opened);

        // A deploy asks, says what is there, and does not go there; also as one of several.
        _windows.Places.Clear();
        _windows.Place = null;
        await RunAsync(row.DeployCommand);
        Assert.Contains("“Hello API” is already at this place", Assert.Single(_windows.Places).Problem, StringComparison.Ordinal);
        Assert.False(_windows.Places[0].Accept(string.Empty));
        await DeployAllAsync(card);
        Assert.Equal(2, _windows.Places.Count);
        Assert.Empty(_iis.Taken());

        _dialogs.Asked.Clear();
        _dialogs.Accept = false;
        await RunAsync(row.TakeOverCommand);
        Assert.Equal(said, row.TwinText);
        _dialogs.Accept = true;
        await RunAsync(row.TakeOverCommand);
        Assert.All(_dialogs.Asked, q => Assert.True(q.Contains("“Hello API”", StringComparison.Ordinal) && q.Contains("is live", StringComparison.Ordinal) && q.Contains("other card", StringComparison.Ordinal)));
        Assert.Empty(_iis.Taken());
        DeployRow taken = card.Rows[0];
        Assert.Equal((there, "backend", 2, "Running", place), (taken.Project.Id, taken.Name, taken.Project.Versions.Count, taken.StateText, taken.Project.Target));
        Assert.All(taken.Project.Versions, v => Assert.True(File.Exists(Path.Combine(_files.FolderOf(card.Id, there, v.Id), "shop.dll"))));
        Assert.Null(card.Rows[1].TwinText); // it is on this card now
        Assert.DoesNotContain(card.Rows[1].BuildMenu(), a => a.Id == "deploy.takeOver");
        await RunAsync(taken.DeployCommand);
        Assert.Equal(["deploy backend Default Web Site/test/api"], _iis.Taken());

        Assert.True(await _h.Board.UndoAsync());
        DeployElementViewModel back = Card(card.Id);
        await RunAsync(back.RefreshCommand);
        Assert.NotEqual(there, back.Rows[0].Project.Id);
        Assert.Equal(said.Replace("Hello API", "backend", StringComparison.Ordinal), back.Rows[0].TwinText);
        Assert.NotNull(back.Rows[0].Newest);
    }

    private static Task NameAsync(DeployRow row, string name) => ((App.ViewModels.AsyncRelayCommand<string>)row.CommitNameCommand).ExecuteAsync(name);

    private string Source(params string[] folders) => Directory.CreateDirectory(Path.Combine([_folder, "work", .. folders])).FullName;

    private static System.Windows.Input.ICommand Choice(IReadOnlyList<App.Actions.ActionDescriptor> choices, string id) => choices.Single(c => c.Id == id).Command!;
}
