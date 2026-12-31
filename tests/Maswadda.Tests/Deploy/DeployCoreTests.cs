using System.Diagnostics;
using System.ComponentModel;
using Maswadda.App.AppWindows;
using Maswadda.App.Elements;
using Maswadda.Application.Deploy;
using Maswadda.Application.Elements;
using Maswadda.Infrastructure.Configuration;
using Xunit;

namespace Maswadda.Tests.Deploy;

/// <summary>What a Deploy card stores, the rules for places in IIS, both windows without a window, and the start as administrator.</summary>
public sealed class DeployCoreTests
{
    private const string Password = "planted-password";

    private static readonly IisPicture Picture = new(
        [
            new("Default Web Site", IisRunState.Started, [new("http", "*", 80, "")], [new("/", "DefaultAppPool", @"C:\inetpub", false), new("/shop", "shop", @"C:\x", true)], false),
            new("Portal", IisRunState.Started, [new("http", "*", 8080, "portal.example.com"), new("https", "*", 443, "portal.example.com")], [new("/", "portal", @"C:\y", false)], false)
        ],
        [new("DefaultAppPool", IisRunState.Started, IisIdentity.ApplicationPool, "", ["Default Web Site/"], false), new("shop", IisRunState.Started, IisIdentity.ServiceAccount, @"CORP\svc", ["Default Web Site/shop"], true)]);

    [Fact]
    public void TheNewestVersionStays_ByDate_AndAProjectWithTheSameSource_KeepsWhatItIs()
    {
        var core = new DeployElementCore();
        var target = new DeployTarget("Default Web Site", "/shop", 80, "", "shop");
        var first = new DeployProject { Name = "My Shop", Source = @"C:\Work\shop", Target = target };
        core.AddVersion(first, Version(1));
        core.AddVersion(new DeployProject { Name = "shop", Source = @"c:\work\shop\", Environment = "staging" }, Version(4));
        core.AddVersion(first, Version(2));
        core.AddVersion(first, Version(3));
        DeployProject project = Assert.Single(DeployElementCore.Load(core.Save()).Data.Projects);
        Assert.Equal((first.Id, "My Shop", target, "staging"), (project.Id, project.Name, project.Target, project.Environment));
        Assert.Equal([4], project.Versions.Select(v => v.PublishedAt.Day));
    }

    [Fact]
    public void TheFolderInIis_IsTheProjectsOwn_OrOneInThatOfTheCard()
    {
        var core = new DeployElementCore();
        var shop = new DeployProject { Name = "My: Shop" };
        core.Put(shop);
        Assert.Null(core.IisFolderOf(shop));
        core.SetIisFolder(@" D:\Apps ");
        core = DeployElementCore.Load(core.Save());
        Assert.False(core.IsCleared);
        Assert.Equal(@"D:\Apps\My- Shop", core.IisFolderOf(core.Find(shop.Id)!));
        core.Put(shop with { IisFolder = @"E:\Shop" });
        core = DeployElementCore.Load(core.Save());
        Assert.Equal(@"E:\Shop", core.IisFolderOf(core.Find(shop.Id)!));
        Assert.Equal(string.Empty, core.IisFolderOf(shop with { IisFolder = string.Empty }));
        Assert.Null(DeployElementCore.Again(core.Find(shop.Id)!).IisFolder);

        // It is for the server that an exported card goes to, unless it tells about this PC.
        var text = new Maswadda.Application.AppExport.ExportText(["somebody"], [@"D:\Work"], []);
        foreach ((string folder, string? there) in new (string, string?)[] { (@"E:\Shop", @"E:\Shop"), (@"C:\Users\Somebody\Shop", null), (@"D:\Work\Shop", null), ("", "") })
        {
            core.Put(shop with { IisFolder = folder });
            string exported = DeployElementCore.WithIisFolders(text.CleanJson(DeployElementCore.TextForExport(core.Save())), core.Save(), text.FolderForOthers);
            Assert.Equal((there, @"D:\Apps"), DeployElementCore.Load(exported) is var card ? (card.Data.Projects[0].IisFolder, card.Data.IisFolder) : default);
        }

        core.SetIisFolder(" ");
        Assert.Null(core.IisFolderOf(shop));
        Assert.DoesNotContain("IisFolder", new DeployElementCore().Save(), StringComparison.Ordinal);
    }

    [Fact]
    public void ACopy_HasProjectsOfItsOwn_AndAnExportNoSource()
    {
        var core = new DeployElementCore();
        core.AddVersion(new DeployProject { Name = "shop", Source = @"C:\Work\shop" }, Version(1));
        core.SetAccount("shop", IisIdentity.ServiceAccount, @"CORP\svc");
        Guid card = Guid.NewGuid();
        DeployElementData copy = DeployElementCore.Load(DeployElementCore.TextOfCopy(card, core.Save())).Data;
        Assert.NotEqual(core.Data.Projects[0].Id, copy.Projects[0].Id);
        Assert.Equal((card, core.Data.Projects[0].Id), (copy.CopyOf!.Card, copy.CopyOf.OldProjectOf[copy.Projects[0].Id]));
        Assert.Equal(core.Data.Projects[0].Versions, copy.Projects[0].Versions);

        // A card from before can have more of them. It loads as it is, and its copy has the newest.
        var old = new DeployElementCore(new DeployElementData { Projects = [core.Data.Projects[0] with { Versions = [Version(4), Version(3), Version(2)] }] });
        Assert.Equal(3, DeployElementCore.Load(old.Save()).Data.Projects[0].Versions.Count);
        Assert.Equal([Version(4)], DeployElementCore.Load(DeployElementCore.TextOfCopy(card, old.Save())).Data.Projects[0].Versions);

        string exported = DeployElementCore.TextForExport(core.Save());
        Assert.DoesNotContain("Work", exported, StringComparison.Ordinal);
        Assert.Equal(core.Data.Projects[0].Id, DeployElementCore.Load(exported).Data.Projects[0].Id);
        Assert.Equal("shop", core.ToPlainText());
    }

    [Theory]
    [InlineData("no json")]
    [InlineData("""{"projects":null,"accounts":[null]}""")]
    [InlineData("""{"projects":[null,{"id":"6f1c4c1e-3f0e-4a57-9a52-0c8f5a1c9d11","name":null,"versions":[null,{"id":"..\\..","environment":null},{"id":".."}],"target":{}}]}""")]
    public void BadText_IsNeverAFolderOutside(string text) =>
        Assert.All(DeployElementCore.Load(text).Data.Projects, p => Assert.Empty(p.Versions));

    [Theory]
    [InlineData("My Shop", "My Shop", "/my-shop")]
    [InlineData("a/b\\c:d", "abcd", "/a-b-c-d")]
    [InlineData("متجر", "متجر", "/متجر")]
    [InlineData("  ", "Project", "/app")]
    public void NamesAndPaths_AreMadeFromTheProject(string project, string name, string path)
    {
        Assert.Equal((name, path), (IisPlaces.NameFrom(project), IisPlaces.PathFrom(project)));
        Assert.Null(IisPlaces.ProblemOfName(name, "It"));
        Assert.Null(IisPlaces.ProblemOfPath(path));
    }

    [Theory]
    [InlineData("shop\\api/", "/shop/api", true)]
    [InlineData("//shop", "/shop", true)]
    [InlineData("/", "/", false)]
    [InlineData("/../x", "/../x", false)]
    [InlineData("/a b", "/a b", false)]
    [InlineData("/x?y", "/x?y", false)]
    public void ATypedPath_IsCleanedAndChecked(string typed, string path, bool isRight)
    {
        Assert.Equal(path, IisPlaces.CleanPath(typed));
        Assert.Equal(isRight, IisPlaces.ProblemOfPath(path) is null);
    }

    [Fact]
    public void Bindings_KeepWhatHasACertificate()
    {
        IReadOnlyList<IisBinding> before = Picture.Sites[1].Bindings;
        Assert.Equal("portal.example.com:8080", IisPlaces.BindingsText(before));
        IReadOnlyList<IisBinding> now = IisPlaces.BindingsFrom("81\r\nshop.example.com:82", before, out string? problem)!;
        Assert.Null(problem);
        Assert.Equal(["http::81", "http:shop.example.com:82", "https:portal.example.com:443"], now.Select(b => $"{b.Protocol}:{b.HostName}:{b.Port}"));
        Assert.Null(IisPlaces.BindingsFrom("shop.example.com", before, out problem));
        Assert.Contains("no address", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void ThePlaceWindow_ShowsTheAddress_AndRefusesWhatIsTaken()
    {
        var other = new InstalledProject(Guid.NewGuid(), "Web shop", DeployKind.Static, new("Default Web Site", "/shop", 80, "", "shop"), "x", []);
        var window = new DeployPlaceViewModel("My Shop", Picture, null, null, isThere: false, [other]);
        Assert.Equal((true, "My Shop", "http://localhost:8081", true), (window.IsOwnSite, window.SiteName, window.Address, window.IsNewPool));
        window.Port = "80";
        Assert.False(window.Accept(""));
        Assert.Contains("Default Web Site", window.Problem, StringComparison.Ordinal);
        window.HostName = "shop.example.com";
        Assert.Equal("http://shop.example.com", window.Address);
        Assert.True(window.Accept(""));
        Assert.Equal(new DeployTarget("My Shop", "/", 80, "shop.example.com", "My Shop"), window.Answer!.Target);
        Assert.Equal(new IisAccount(IisIdentity.ApplicationPool), window.Answer.Account);

        window.IsDefaultSite = true;
        window.Path = "/shop";
        Assert.False(window.Accept(""));
        Assert.Contains("Web shop", window.Problem, StringComparison.Ordinal);
        window.Path = "/";
        Assert.Equal("Default Web Site", window.Replaces);
        Assert.True(window.Accept(""));
        Assert.Equal(("/", "Default Web Site"), (window.Answer!.Target.Path, window.Answer.Replaces));
        window.Path = "";
        Assert.False(window.Accept(""));
        window.Path = "shop/api";
        Assert.Equal("http://localhost/shop/api", window.Address);
        window.Pool = "shop"; // shared: it stays as it is
        Assert.False(window.IsNewPool);
        Assert.Contains(@"CORP\svc", window.PoolText, StringComparison.Ordinal);
        Assert.True(window.Accept(Password));
        Assert.Equal((new DeployTarget("Default Web Site", "/shop/api", 80, "", "shop"), null), (window.Answer!.Target, window.Answer.Account));

        window.IsOtherSite = true;
        Assert.Equal("https://portal.example.com/shop/api", window.Address);
    }

    [Fact]
    public void AServiceAccount_NeedsItsPassword_WhichNothingShows()
    {
        var window = new DeployPlaceViewModel("api", Picture, null, null, isThere: false);
        window.Account.Choice = DeployIdentityChoice.All.First(c => c.Identity == IisIdentity.ServiceAccount);
        Assert.False(window.Accept(""));
        window.Account.UserName = @"CORP\svc-api";
        Assert.False(window.Accept(""));
        Assert.Contains("never keeps it", window.Problem, StringComparison.Ordinal);
        Assert.True(window.Accept(Password));
        Assert.Equal(Password, window.Answer!.Account!.Password);
        Assert.DoesNotContain(Password, window.Answer.ToString(), StringComparison.Ordinal);
        window.Account.UserName = @"CORP\gmsa$";
        Assert.True(window.Accept(""));
    }

    [Fact]
    public void Moving_KeepsItsPool_AsItIs()
    {
        var now = new DeployTarget("Default Web Site", "/shop", 80, "", "shop");
        var window = new DeployPlaceViewModel("shop", Picture, now, null, isThere: true);
        Assert.Equal((true, false, "Move shop", null), (window.IsDefaultSite, window.IsNewPool, window.Title, window.Replaces));
        window.Path = "/group/shop";
        Assert.True(window.Accept(""));
        Assert.Null(window.Answer!.Account);
    }

    [Fact]
    public void AnExportedApp_AsksWindowsOnce_AndGoesOnWhenTheUserSaysNo()
    {
        ProcessStartInfo? asked = null;
        Assert.True(AsAdministrator.TryRestart(["one two"], isOne: false, start: s => (asked = s) is not null));
        Assert.Equal(("runas", true), (asked!.Verb, asked.UseShellExecute));
        Assert.Equal(["one two", AsAdministrator.Asked], asked.ArgumentList);
        Assert.False(AsAdministrator.TryRestart([], isOne: false, start: _ => throw new Win32Exception(1223)));
        Assert.False(AsAdministrator.TryRestart([AsAdministrator.Asked], isOne: false, start: _ => throw new InvalidOperationException("asked again")));
        Assert.False(AsAdministrator.TryRestart([], isOne: true, start: _ => throw new InvalidOperationException("asked an administrator")));
    }

    [Fact]
    public void TheExportsFile_SaysWhetherItAsks()
    {
        string root = Directory.CreateTempSubdirectory("MaswaddaDeployExport_").FullName;
        try
        {
            foreach (bool asks in new[] { true, false })
            {
                File.WriteAllText(Path.Combine(root, ExportedApp.FileName), ExportedApp.FileFor("card:x", asks));
                Assert.Equal(("card:x", asks), (ExportedApp.Read(root)!.Target, ExportedApp.Read(root)!.AsAdministrator));
            }

            File.WriteAllText(Path.Combine(root, ExportedApp.FileName), """{"Target":"card:old"}"""); // from before
            Assert.False(ExportedApp.Read(root)!.AsAdministrator);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static DeployVersion Version(int day) => new($"202612{day:00}-080000-000", new DateTimeOffset(2026, 12, day, 8, 0, 0, TimeSpan.Zero), "", 10, 1);
}
