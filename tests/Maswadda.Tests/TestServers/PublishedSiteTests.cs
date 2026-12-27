using Maswadda.Application.Elements;
using Maswadda.Application.TestServers;
using Xunit;

namespace Maswadda.Tests.TestServers;

/// <summary>What the card finds in a dropped folder, and what it stores.</summary>
public sealed class PublishedSiteTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("MaswaddaSite_").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void AnApp_AStaticSite_AndASinglePageApp_AreTold_Apart()
    {
        Write("index.html", "x");
        PublishedSite site = PublishedSite.Read(_folder);
        Assert.Equal((null, "", 1), (site.App, site.Root, site.Files.Count));
        File.Delete(Path.Combine(_folder, "index.html"));
        Write("wwwroot/index.html", "x");
        Assert.Equal("wwwroot", PublishedSite.Read(_folder).Root);
        Write("Shop.runtimeconfig.json", """{"runtimeOptions":{"frameworks":[{"name":"Microsoft.AspNetCore.App"}]}}""");
        Assert.Contains("not its program", Assert.Throws<TestServerException>(() => PublishedSite.Read(_folder)).Message, StringComparison.Ordinal);
        Write("Shop.dll", "x");
        Assert.Equal(("Shop", "Shop.dll"), (PublishedSite.Read(_folder).App, PublishedSite.Read(_folder).AppFile));
        Write("Shop.exe", "x");
        Assert.Equal("Shop.exe", PublishedSite.Read(_folder).AppFile);
        Write("Admin.runtimeconfig.json", "Microsoft.AspNetCore.App");
        Assert.Contains("Admin, Shop", Assert.Throws<TestServerException>(() => PublishedSite.Read(_folder)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void WhatCanNotBeCopied_IsNamed_NeverSkipped()
    {
        Assert.Contains("no website", Assert.Throws<TestServerException>(() => PublishedSite.Read(_folder)).Message, StringComparison.Ordinal);
        Write("Shop.csproj", "x");
        Assert.Contains("dotnet publish", Assert.Throws<TestServerException>(() => PublishedSite.Read(_folder)).Message, StringComparison.Ordinal);
        Write("index.html", "x");
        Write(".hidden/a.txt", "x");
        File.SetAttributes(Path.Combine(_folder, ".hidden"), FileAttributes.Hidden | FileAttributes.System);
        File.Delete(Path.Combine(_folder, "Shop.csproj"));
        Assert.Contains(PublishedSite.Read(_folder).Files, f => f.Path == Path.Combine(".hidden", "a.txt"));
        using (FileStream big = File.Create(Path.Combine(_folder, "big.bin")))
        {
            using var sparse = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("fsutil", $"sparse setflag \"{big.Name}\"") { CreateNoWindow = true, RedirectStandardOutput = true })!;
            sparse.WaitForExit();
            big.SetLength(PublishedSite.MaxBytes + 1);
        }

        Assert.Contains("too large", Assert.Throws<TestServerException>(() => PublishedSite.Read(_folder)).Message, StringComparison.Ordinal);
        File.Delete(Path.Combine(_folder, "big.bin"));
        using (var junction = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{Path.Combine(_folder, "elsewhere")}\" \"{Path.GetTempPath().TrimEnd('\\')}\"") { CreateNoWindow = true, RedirectStandardOutput = true })!)
        {
            junction.WaitForExit();
        }

        Assert.Contains("“elsewhere” is a link", Assert.Throws<TestServerException>(() => PublishedSite.Read(_folder)).Message, StringComparison.Ordinal);
        Directory.Delete(Path.Combine(_folder, "elsewhere"));
    }

    [Fact]
    public void Secrets_AreToldByName_NeverByValue()
    {
        Write("Shop.runtimeconfig.json", "Microsoft.AspNetCore.App");
        Write("Shop.dll", "x");
        Write("Shop.deps.json", """{"password":"hunter2222"}""");
        Write("appsettings.json", """
            { // the real one
              "ConnectionStrings": { "Shop": "Server=db;User=sa;Password=hunter2222" },
              "Jwt": { "Key": "hunter3333" }, "Mail": [ { "ApiKey": "hunter4444" } ], "Empty": { "Password": "" }, "Title": "Shop"
            }
            """);
        Write("web.config", "<add name=\"x\" connectionString=\"Password=hunter5555;\"/>");
        Write("conf/server.pfx", "x");
        IReadOnlyList<string> found = PublishedSite.Read(_folder).FindSecrets();
        Assert.Equal(["appsettings.json › ConnectionStrings:Shop", "appsettings.json › Jwt:Key", "appsettings.json › Mail:ApiKey", Path.Combine("conf", "server.pfx"), "web.config"], found.Order(StringComparer.Ordinal));
        Assert.DoesNotContain("hunter", string.Join(' ', found), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("MyShop", "myshop")]
    [InlineData("My Shop.Web!", "my-shop-web")]
    [InlineData("متجر", null)]
    [InlineData("--", null)]
    public void ANameForTheAddress_IsMadeFromTheFolder(string folder, string? name) => Assert.Equal(name, TestServerElementCore.NameFrom(folder));

    [Fact]
    public void WhatACardStores_IsCheckedWhenItIsRead()
    {
        TestServerElementCore good = TestServerElementCore.Load("""{"folder":"C:\\sites\\shop","name":"shop","https":true,"certificate":"Expired"}""");
        Assert.Equal((@"C:\sites\shop", "shop", true, TestCertificateKind.Expired), (good.Data.Folder, good.Name, good.Data.Https, good.Data.Certificate));
        Assert.Equal(good.Data, TestServerElementCore.Load(good.Save()).Data);
        Assert.Empty(good.ToPlainText());
        foreach (string bad in new[] { """{"folder":"\\\\server\\share","name":"a;b"}""", """{"folder":"shop","name":"-x"}""", """{"folder":"C:\\a\"b","name":"X"}""", "text", "{" })
        {
            TestServerElementCore core = TestServerElementCore.Load(bad);
            Assert.True(core.IsEmpty);
            Assert.Equal(TestServerElementCore.DefaultName, core.Name);
        }
    }

    [Fact]
    public void TheLog_KeepsTheLastLines()
    {
        var log = new TestServerLog();
        for (int i = 0; i < TestServerLog.MaxLines + 5; i++)
        {
            log.Add($"line {i}");
        }

        Assert.Equal((TestServerLog.MaxLines, "line 5"), (log.Lines().Count, log.Lines()[0]));
        Assert.Equal(TestServerLog.MaxLines + 5, log.Version);
    }

    private void Write(string path, string text)
    {
        string file = Path.Combine(_folder, path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
    }
}
