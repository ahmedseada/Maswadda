using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Xml.Linq;
using Maswadda.Application.Deploy;
using Maswadda.DeployHost;
using Xunit;

namespace Maswadda.Tests.Deploy;

/// <summary>Names, web.config, rights, accounts and answers: the small parts of the IIS helper.</summary>
public sealed class IisRulesTests : IDisposable
{
    private readonly IisWorkbench _b = new();

    public void Dispose() => _b.Dispose();

    [Theory]
    [InlineData("/shop/api", true)]
    [InlineData("/", true)]
    [InlineData("/متجر", true)]
    [InlineData("/v1.2/a-b_c", true)]
    [InlineData("shop", false)]
    [InlineData("/shop/", false)]
    [InlineData("//shop", false)]
    [InlineData("/../x", false)]
    [InlineData("/a/..", false)]
    [InlineData("/a\\b", false)]
    [InlineData("/a\r\nb", false)]
    [InlineData("/a\"b", false)]
    [InlineData("/a%2e", false)]
    [InlineData("/con", false)]
    [InlineData("/a/NUL.txt", false)]
    [InlineData("/bin", false)]
    [InlineData("/a.", false)]
    [InlineData("", false)]
    public void Paths(string path, bool isGood) => Check(isGood, () => Names.ApplicationPath(path));

    [Theory]
    [InlineData("Shop 2 (test)", true)]
    [InlineData("متجر", true)]
    [InlineData(" Shop", false)]
    [InlineData("..", false)]
    [InlineData("a/b", false)]
    [InlineData("a'b", false)]
    [InlineData("a\nb", false)]
    [InlineData("", false)]
    public void NewNames(string name, bool isGood) => Check(isGood, () => Names.New(name, "a website"));

    [Theory]
    [InlineData("", true)]
    [InlineData("shop.example.com", true)]
    [InlineData("*.example.com", true)]
    [InlineData("münchen.de", true)]
    [InlineData("a b", false)]
    [InlineData("a:80", false)]
    [InlineData("-a.com", false)]
    [InlineData("a.com\n", false)]
    public void HostNames(string name, bool isGood) => Check(isGood, () => Names.HostName(name));

    [Theory]
    [InlineData(@"C:\web", true)]
    [InlineData(@"\\server\share\web", true)]
    [InlineData(@"C:\web\..\Windows", false)]
    [InlineData(@"web", false)]
    [InlineData(@"C:web", false)]
    [InlineData(@"\\?\C:\web", false)]
    [InlineData(@"\\.\pipe\x", false)]
    [InlineData(@"C:\web:stream", false)]
    [InlineData(@"C:\%TEMP%", false)]
    [InlineData("C:\\a\r\nb", false)]
    [InlineData(@"C:\nul", false)]
    public void FolderNames(string folder, bool isGood) => Check(isGood, () => Names.Folder(folder));

    [Theory]
    [InlineData(@"CORP\svc", "p", true)]
    [InlineData("svc@corp.example", "p", true)]
    [InlineData(@".\svc", "p", true)]
    [InlineData(@"CORP\gmsa$", "", true)]
    [InlineData(@"CORP\svc", "", false)]
    [InlineData(@"\svc", "p", false)]
    [InlineData(@"A\B\c", "p", false)]
    [InlineData("a\nb", "p", false)]
    [InlineData("", "p", false)]
    public void AccountNames(string name, string password, bool isGood) => Check(isGood, () => WindowsAccounts.Clean(new IisAccount(IisIdentity.ServiceAccount, name, password)));

    [Fact]
    public void ThePoolsOwnAccount_IsTheOneOfWindows() =>
        Assert.Equal("S-1-5-82-3006700770-424185619-1745488364-794895919-4004696415", WindowsAccounts.PoolSid("DefaultAppPool").Value);

    [Fact]
    public void Rights_AreOnlyThoseNeeded()
    {
        SecurityIdentifier pool = WindowsAccounts.PoolSid("P");
        DirectorySecurity version = WindowsRights.ForVersion([pool]);
        Assert.True(version.AreAccessRulesProtected);
        FileSystemAccessRule read = Rules(version).Single(r => r.IdentityReference == pool);
        Assert.Equal(FileSystemRights.ReadAndExecute | FileSystemRights.Synchronize, read.FileSystemRights);

        DirectorySecurity logs = WindowsRights.ForLogs([pool]);
        FileSystemAccessRule folder = Rules(logs).Single(r => r.IdentityReference == pool && r.InheritanceFlags == InheritanceFlags.None);
        Assert.False(folder.FileSystemRights.HasFlag(FileSystemRights.CreateDirectories) || folder.FileSystemRights.HasFlag(FileSystemRights.Delete));
        Assert.DoesNotContain(Rules(version).Concat(Rules(logs)), r => r.IdentityReference is SecurityIdentifier sid && (sid.IsWellKnown(WellKnownSidType.WorldSid) || sid.IsWellKnown(WellKnownSidType.BuiltinUsersSid)));

        static IEnumerable<FileSystemAccessRule> Rules(DirectorySecurity s) => s.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>();
    }

    [Fact]
    public void ACopy_MayBeReadAndWritten_AsTheOriginal()
    {
        string root = Directory.CreateTempSubdirectory("MaswaddaRights_").FullName;
        try
        {
            SecurityIdentifier pool = WindowsAccounts.PoolSid("P"), another = WindowsAccounts.PoolSid("Q");
            string original = Path.Combine(root, "original"), copy = Path.Combine(root, "copy");
            foreach (string folder in (string[])[original, copy])
            {
                Directory.CreateDirectory(Path.Combine(folder, "data"));
                File.WriteAllText(Path.Combine(folder, "plain.txt"), "x");
                File.WriteAllText(Path.Combine(folder, "data", "own.txt"), "x");
            }

            Give(original, pool, FileSystemRights.ReadAndExecute);
            Give(Path.Combine(original, "data"), pool, FileSystemRights.Modify);
            var file = new FileInfo(Path.Combine(original, "data", "own.txt"));
            FileSecurity own = file.GetAccessControl();
            own.AddAccessRule(new FileSystemAccessRule(another, FileSystemRights.Read, AccessControlType.Allow));
            file.SetAccessControl(own);

            var rights = new WindowsRights();
            foreach (string entry in (string[])["plain.txt", "data", @"data\own.txt"])
            {
                rights.LetAsThere(Path.Combine(original, entry), Path.Combine(copy, entry), isRoot: false);
            }

            rights.LetAsThere(original, copy, isRoot: true);

            Assert.True(new DirectoryInfo(copy).GetAccessControl().AreAccessRulesProtected);
            foreach (string entry in (string[])["", "plain.txt", "data", @"data\own.txt"])
            {
                Assert.Superset(Of(Path.Combine(original, entry)), Of(Path.Combine(copy, entry)));
            }

            rights.LetReadToo(copy, [another]);
            Assert.Contains(Of(Path.Combine(copy, "plain.txt")), r => r.StartsWith(another.Value, StringComparison.Ordinal));
            Assert.Contains(Of(copy), r => r.StartsWith(pool.Value, StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }

        static void Give(string folder, SecurityIdentifier user, FileSystemRights what)
        {
            var info = new DirectoryInfo(folder);
            DirectorySecurity rules = info.GetAccessControl();
            rules.AddAccessRule(new FileSystemAccessRule(user, what, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            info.SetAccessControl(rules);
        }

        static HashSet<string> Of(string path) =>
        [
            .. (Directory.Exists(path) ? (FileSystemSecurity)new DirectoryInfo(path).GetAccessControl() : new FileInfo(path).GetAccessControl())
                .GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().Select(r => $"{r.IdentityReference.Value} {r.AccessControlType} {r.FileSystemRights}")
        ];
    }

    [Fact]
    public void AnAppsWebConfig_LogsAndKeepsApartFromAboveAndBelow()
    {
        string folder = _b.Net("App");

        // As some templates have it: handed down to every app below.
        XDocument plain = XDocument.Load(Path.Combine(folder, "web.config"));
        plain.Root!.ReplaceNodes(plain.Descendants("system.webServer").Single());
        plain.Save(Path.Combine(folder, "web.config"));

        WebConfig.PrepareAspNetCore(folder, @"C:\logs", "/api", hasRewrite: true);

        XElement server = XDocument.Load(Path.Combine(folder, "web.config")).Descendants("system.webServer").Single();
        Assert.Equal(("location", "false"), (server.Parent!.Name.LocalName, server.Parent.Attribute("inheritInChildApplications")!.Value));
        Assert.Equal(["remove", "add"], server.Element("handlers")!.Elements().Select(e => e.Name.LocalName));
        Assert.Equal(("true", @"C:\logs\stdout-" + Path.GetFileName(folder)), (server.Element("aspNetCore")!.Attribute("stdoutLogEnabled")!.Value, server.Element("aspNetCore")!.Attribute("stdoutLogFile")!.Value));
        Assert.NotNull(server.Element("rewrite"));

        // Once more changes nothing: a version is prepared again when it is deployed again.
        string once = File.ReadAllText(Path.Combine(folder, "web.config"));
        WebConfig.PrepareAspNetCore(folder, @"C:\logs", "/api", hasRewrite: true);
        Assert.Equal(once, File.ReadAllText(Path.Combine(folder, "web.config")));
    }

    [Fact]
    public void WhatDotnetPublishMade_KeepsEverythingElse()
    {
        string folder = _b.Net("App");
        string path = Path.Combine(folder, "web.config");
        string before = File.ReadAllText(path).Replace("</system.webServer>", "  <!-- ours --><security><requestFiltering removeServerHeader=\"true\" /></security>\n</system.webServer>", StringComparison.Ordinal);
        File.WriteAllText(path, before);
        WebConfig.PrepareAspNetCore(folder, @"C:\logs", "/", hasRewrite: true);
        string expected = before.Replace("stdoutLogEnabled=\"false\"", "stdoutLogEnabled=\"true\"", StringComparison.Ordinal).Replace(@".\logs\stdout", @"C:\logs\stdout-" + Path.GetFileName(folder), StringComparison.Ordinal).Replace("\"inprocess\"", "\"outofprocess\"", StringComparison.Ordinal);
        Assert.Equal(expected.ReplaceLineEndings("\n"), File.ReadAllText(path).ReplaceLineEndings("\n"));

        File.WriteAllText(path, before.Replace("<security>", "<rewrite /><security>", StringComparison.Ordinal));
        Assert.Throws<DeployException>(() => WebConfig.PrepareAspNetCore(folder, @"C:\logs", "/", hasRewrite: false));
    }

    [Theory]
    [InlineData(false, "dotnet", @".\App.dll")]
    [InlineData(true, @".\App.exe", "")]
    public void AnAppWithoutAWebConfig_GetsOne(bool bringsDotNet, string process, string arguments)
    {
        string folder = _b.Net("App");
        File.Delete(Path.Combine(folder, "web.config"));
        File.WriteAllText(Path.Combine(folder, "App.exe"), "x");
        if (bringsDotNet)
        {
            File.WriteAllText(Path.Combine(folder, "App.runtimeconfig.json"), """{"runtimeOptions":{"includedFrameworks":[]}}""");
        }

        WebConfig.PrepareAspNetCore(folder, @"C:\logs", "/", hasRewrite: false);
        XElement server = XDocument.Load(Path.Combine(folder, "web.config")).Descendants("system.webServer").Single();
        Assert.Equal((process, arguments), (server.Element("aspNetCore")!.Attribute("processPath")!.Value, server.Element("aspNetCore")!.Attribute("arguments")!.Value));
        Assert.Equal("AspNetCoreModuleV2", server.Descendants("add").Single().Attribute("modules")!.Value);
        Assert.Null(server.Element("rewrite"));

        File.WriteAllText(Path.Combine(folder, "web.config"), "<configuration>");
        Assert.Throws<DeployException>(() => WebConfig.PrepareAspNetCore(folder, @"C:\logs", "/", false));
        File.Delete(Path.Combine(folder, "web.config"));
        File.Delete(Path.Combine(folder, "App.runtimeconfig.json"));
        Assert.Throws<DeployException>(() => WebConfig.PrepareAspNetCore(folder, @"C:\logs", "/", false));
    }

    [Fact]
    public void APagesFolder_OpensOnEveryAddress()
    {
        string folder = _b.Pages("<head><base target=\"_top\" href='/'><title>\u00E9</title></head>");
        string before = Convert.ToHexStringLower(SHA1.HashData(File.ReadAllBytes(Path.Combine(folder, "index.html"))));
        File.WriteAllText(Path.Combine(folder, "ngsw.json"), "{\"hashTable\":{\"/index.html\":\"" + before + "\"}}");
        WebConfig.PrepareStatic(folder, "/shop/متجر", hasRewrite: false);

        const string Href = "/shop/%D9%85%D8%AA%D8%AC%D8%B1/";
        Assert.Equal($"<head><base target=\"_top\" href=\"{Href}\"><title>\u00E9</title></head>", File.ReadAllText(Path.Combine(folder, "index.html")));
        Assert.Contains(Convert.ToHexStringLower(SHA1.HashData(File.ReadAllBytes(Path.Combine(folder, "index.html")))), File.ReadAllText(Path.Combine(folder, "ngsw.json")), StringComparison.Ordinal);
        XDocument config = XDocument.Load(Path.Combine(folder, "web.config"));
        Assert.Equal((Href + "index.html", "ExecuteURL"), (config.Descendants("error").Single().Attribute("path")!.Value, config.Descendants("error").Single().Attribute("responseMode")!.Value));
        Assert.All(config.Descendants("mimeMap"), m => Assert.Equal("remove", ((XElement)m.PreviousNode!).Name.LocalName));

        // The project's own stays as it is.
        const string Own = "<configuration><!-- mine --></configuration>";
        File.WriteAllText(Path.Combine(folder, "web.config"), Own, Encoding.UTF8);
        WebConfig.PrepareStatic(folder, "/", hasRewrite: true);
        Assert.Equal(Own, File.ReadAllText(Path.Combine(folder, "web.config")));
    }

    [Theory]
    [InlineData("<script type=\"module\" src=\"/assets/a.js\"></script>", "/shop/app", "/assets/a.js")]
    [InlineData("<base href=\"/\"><link rel=stylesheet href=/assets/a.js?v=1>", "/shop/app", "/assets/a.js")]
    [InlineData("<script src=\"/assets/a.js\"></script>", "/", null)]
    [InlineData("<script src=\"assets/a.js\"></script>", "/shop/app", null)]
    [InlineData("<script src=\"/shop/app/assets/a.js\"></script>", "/shop/app", null)]
    [InlineData("<script src=\"/other-app/x.js\"></script>", "/shop/app", null)]
    [InlineData("<script src=\"//cdn.example/assets/a.js\"></script>", "/shop/app", null)]
    [InlineData("<script src=\"/../../a.js\"></script>", "/shop/app", null)]
    public void PagesBuiltForTheRoot_AreFound(string page, string path, string? address) => Assert.Equal(address, WebConfig.RootFileOf(_b.Pages(page), path));

    [Theory]
    [InlineData(500, "", "<h2>HTTP Error 500.30 - ASP.NET Core app failed to start</h2>", "500.30")]
    [InlineData(502, "", "HTTP Error 502.5 - ANCM", "502.5")]
    [InlineData(503, "Microsoft-HTTPAPI/2.0", "<h2>Service Unavailable</h2>", "503")]
    [InlineData(503, "Kestrel", "the shop is closed", null)]
    [InlineData(500, "Kestrel", "an error of the app", null)]
    [InlineData(500, "", "It says HTTP Error 404.0", null)]
    public void OnlyErrorsOfIis_MeanThatItDoesNotRun(int code, string server, string body, string? failure) => Assert.Equal(failure, LoopbackProbe.Judge(code, server, body).Failure);

    [Theory]
    [InlineData("*:80:", "*", 80, "")]
    [InlineData("127.0.0.1:8080:shop.test", "127.0.0.1", 8080, "shop.test")]
    [InlineData("[::1]:8080:a", "::1", 8080, "a")]
    public void Bindings_GoThereAndBack(string information, string address, int port, string host)
    {
        IisBinding binding = IisStore.BindingOf("http", information);
        Assert.Equal(new IisBinding("http", address, port, host), binding);
        Assert.Equal(information, IisStore.InformationOf(binding));
        Assert.Equal(0, IisStore.BindingOf("net.tcp", "808:*").Port);
    }

    [Fact]
    public void Output_IsLimitedInSizeAndAge()
    {
        string folder = Directory.CreateDirectory(Path.Combine(_b.Root, "logs")).FullName;
        Make("stdout_1_1.log", 10, 1);
        Make("stdout_2_1.log", 30L * 1024 * 1024, 2);
        Make("stdout_3_1.log", 30L * 1024 * 1024, 3);
        Make("stdout_4_1.log", 10, 20);
        Make("other.txt", 10, 90);
        OutputFiles.Trim(folder, DateTimeOffset.UtcNow);
        Assert.Equal(["other.txt", "stdout_1_1.log", "stdout_2_1.log"], Directory.EnumerateFiles(folder).Select(Path.GetFileName).Order(StringComparer.Ordinal));

        void Make(string name, long bytes, int days)
        {
            string path = Path.Combine(folder, name);
            using (FileStream file = File.Create(path))
            {
                file.SetLength(bytes);
            }

            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-days));
        }
    }

    private static void Check(bool isGood, Func<object> use)
    {
        if (isGood)
        {
            Assert.NotNull(use());
        }
        else
        {
            Assert.Throws<DeployException>(use);
        }
    }
}
