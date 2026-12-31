using Maswadda.App.Elements;
using Maswadda.Application.Deploy;
using Maswadda.Application.Elements;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.Deploy;

/// <summary>The folder that IIS runs an app from, chosen for one app and for the whole card.</summary>
public sealed partial class DeployCardTests
{
    private const string Usual = @"C:\inetpub\wwwroot\shop", Taken = @"C:\Windows\shop";

    private void HelperOfFolders() => _iis.Folders = (_, _, folder) =>
        folder == Taken ? new(folder, "Windows is in this folder.") : folder is { Length: > 0 } own ? new(own, null, Usual) : new(Usual);

    [Fact]
    public async Task TheFolderInIis_IsTypedInTheSheet_AndCountsFromTheNextDeploy()
    {
        HelperOfFolders();
        DeployElementViewModel card = await AddAsync(Project("shop"));
        DeployRow row = card.Rows[0];
        await RunAsync(row.DeployCommand);
        Assert.Null(_iis.Deployed[^1].Folder);
        row.OpenStop = DeployPlaceInLine.Live;
        DeployIisFolderBox box = Box();
        await Eventually.TrueAsync(() => box.Text == Usual);
        Assert.Equal((false, false, null, null), (box.CanBeUsual, box.CanBeOfCard, box.Problem, box.MoveText));

        // One that is refused is not taken, and the reason stands under it.
        box.Text = Taken;
        await Eventually.TrueAsync(() => box.Problem is not null);
        await RunAsync(box.CommitCommand);
        Assert.Equal(("Windows is in this folder.", Taken, null), (box.Problem, box.Text, row.Project.IisFolder));

        // Escape takes it back.
        await RunAsync(box.UndoCommand);
        Assert.Equal((null, Usual, null), (box.Problem, box.Text, row.Project.IisFolder));

        // A good one is kept, moves nothing yet, and the box stays under the keyboard.
        box.Text = @"D:\Apps\shop";
        await RunAsync(box.CommitCommand);
        Assert.Equal((@"D:\Apps\shop", $"It moves here from {Usual} with the next deploy.", true), (row.Project.IisFolder, box.MoveText, box.CanBeUsual));
        Assert.Same(box, Box());
        Assert.Single(_iis.Deployed);
        _iis.Changed = new ChangedFiles(true, 0, []);
        await RunAsync(row.DeployCommand);
        Assert.Equal(@"D:\Apps\shop", _iis.Deployed[^1].Folder);

        await RunAsync(Box().UsualCommand);
        Assert.Equal((string.Empty, Usual), (row.Project.IisFolder, Box().Text));

        DeployIisFolderBox Box() => row.Facts!.Single(f => f.Box is not null).Box!;
    }

    [Fact]
    public async Task TheCard_HasAFolderInIisForAllItsApps_AndOneAppCanHaveAnother()
    {
        HelperOfFolders();
        DeployElementViewModel card = await AddAsync(Project("shop"), Project("api"));
        await RunAsync(card.Rows[0].DeployCommand);
        _creation.Folder = @"D:\Apps";
        await RunAsync(Choice(card.IisFolderChoices, "deploy.iisFolder.choose"));
        Assert.Equal(@"D:\Apps", DeployElementCore.Load(card.TextContent).Data.IisFolder);
        Assert.Contains("deploy.iisFolder", MenuOf(card));

        card.Rows[0].OpenStop = DeployPlaceInLine.Live;
        DeployIisFolderBox box = card.Rows[0].Facts!.Single(f => f.Box is not null).Box!;
        await Eventually.TrueAsync(() => box.MoveText is not null);
        Assert.Equal((@"D:\Apps\shop", true, false), (box.Text, box.CanBeUsual, box.CanBeOfCard));
        await RunAsync(box.UsualCommand);
        Assert.Equal((string.Empty, true), (card.Rows[0].Project.IisFolder, box.CanBeOfCard));
        await RunAsync(box.OfCardCommand);
        Assert.Null(card.Rows[0].Project.IisFolder);

        await RunAsync(Choice(card.IisFolderChoices, "deploy.iisFolder.usual"));
        Assert.Null(DeployElementCore.Load(card.TextContent).Data.IisFolder);
        _creation.Folder = @"C:\Windows";
        await RunAsync(Choice(card.IisFolderChoices, "deploy.iisFolder.choose"));
        Assert.Equal((null, "Windows is in this folder."), (DeployElementCore.Load(card.TextContent).Data.IisFolder, card.Notice));
    }

    [Fact]
    public async Task TheQuestionOfANewApp_ShowsItsFolder_WhichFollowsThePlace()
    {
        _iis.Folders = (name, target, folder) => folder == Taken ? new(folder, "Windows is in this folder.") : new(folder is { Length: > 0 } ? folder : $@"C:\inetpub\{target.Site}{target.Path.Replace('/', '\\')}");
        DeployElementViewModel card = await AddAsync(Project("shop"));
        await RunAsync(card.RefreshCommand);
        DeployPlaceViewModel question = null!;
        _windows.Place = w =>
        {
            question = w;
            w.Folder!.Text = Taken;
        };
        await RunAsync(card.ConnectCommand);
        await RunAsync(card.Rows[0].DeployCommand);
        await Eventually.TrueAsync(() => question.Folder!.Problem is not null);
        Assert.False(question.Accept(string.Empty)); // the reason is known now
        Assert.Equal(("Windows is in this folder.", "Choose another folder, or the usual one."), (question.Folder!.Problem, question.Problem));
        await RunAsync(question.Folder!.UsualCommand);
        Assert.Equal(@"C:\inetpub\shop\", question.Folder.Text);
        question.SiteName = "store";
        await Eventually.TrueAsync(() => question.Folder.Text == @"C:\inetpub\store\");

        _windows.Place = w => w.Folder!.Text = @"D:\Own";
        await RunAsync(card.Rows[0].PlaceCommand);
        Assert.Equal(@"D:\Own", card.Rows[0].Project.IisFolder);
        await RunAsync(card.Rows[0].DeployCommand);
        Assert.Equal(@"D:\Own", _iis.Deployed[^1].Folder);
    }
}
