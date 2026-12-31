using System.Diagnostics;
using System.Runtime.Versioning;
using Maswadda.App.Validation;
using Maswadda.Application.Deploy;
using Maswadda.Application.Validation;
using Maswadda.Infrastructure.Deploy;
using Maswadda.Tests.Git;
using Xunit;

namespace Maswadda.Tests.Deploy;

/// <summary>What builds left in a project's folder is found, and the source never is. Nothing reaches the real Recycle Bin.</summary>
[SupportedOSPlatform("windows")]
public sealed class SourceOutputsTests : IDisposable
{
    private const string Page = "<html></html>";
    private readonly PublishTestFolder _folder = new();
    private readonly PretendBin _bin;
    private readonly PretendGit _git = new();
    private readonly SourceOutputs _outputs;
    private readonly List<string> _links = [];

    public SourceOutputsTests()
    {
        _bin = new PretendBin(Path.Combine(_folder.Root, "the bin"));
        _outputs = new SourceOutputs(_bin, _git);
    }

    public void Dispose()
    {
        foreach (string link in _links.Where(l => new DirectoryInfo(l).LinkTarget is not null))
        {
            Directory.Delete(link);
        }

        _folder.Dispose();
    }

    [Fact]
    public async Task OfADotNetProject_OnlyThePublishFoldersBelowBin()
    {
        string web = _folder.AddWeb("web");
        string project = Directory.Exists(web) ? web : Path.GetDirectoryName(web)!;
        string first = Add("web/bin/Release/net10.0/publish/web.dll", "12345"), second = Add("web/bin/Release/net10.0/win-x64/Publish/package.json");
        Add("web/bin/Release/net10.0/web.dll");
        Add("web/bin/Release/net10.0/publish/wwwroot/publish/inner.js"); // a part of the first
        Add("web/publish/mine.txt");
        Add("web/obj/publish/x.txt");
        Add("web/wwwroot/index.html", Page);
        Directory.CreateDirectory(Path.Combine(project, "bin", "Debug", "publish")); // empty
        Assert.Equal([first, second], (await _outputs.FindAsync(web)).Select(f => f.Path).Order(StringComparer.OrdinalIgnoreCase));
        Assert.All(await _outputs.FindAsync(web), f => Assert.Null(f.WhyStays));
        Assert.Equal((2, 6L), (await _outputs.FindAsync(web)).Where(f => f.Path == first).Select(f => (f.Files, f.Bytes)).Single());

        Assert.True(await _outputs.RecycleAsync(web, first));
        Assert.Equal([first], _bin.Taken);
        Assert.False(await _outputs.RecycleAsync(web, first)); // gone already

        // Only what a look finds goes, whatever path is asked.
        foreach (string never in new[] { project, Path.Combine(project, "bin"), Path.Combine(project, "publish"), Path.Combine(project, "wwwroot"), Path.Combine(project, "obj", "publish"), _folder.Root })
        {
            Assert.False(await _outputs.RecycleAsync(web, never));
            Assert.True(Directory.Exists(never));
        }

        Assert.Single(_bin.Taken);
    }

    [Fact]
    public async Task OfAnNpmProject_OnlyAResultWhereItsSettingsPutIt()
    {
        string shop = _folder.AddNode("shop", "\"build\": \"vite build\", \"build:docs\": \"vite build --outDir ../elsewhere\", \"build:site\": \"vite build --outDir public\", \"build:own\": \"vite build --outDir src\", \"build:here\": \"vite build --outDir .\"");
        string dist = Add("shop/dist/index.html", Page);
        Add("shop/dist/browser/index.html", Page); // a part of it
        Add("shop/build/index.html", Page);
        Add("shop/build/package.json", "{}"); // a source
        Add("shop/out/readme.txt"); // no website
        foreach (string source in new[] { "shop/index.html", "shop/src/index.html", "shop/public/index.html", "shop/node_modules/x/dist/index.html", "elsewhere/index.html" })
        {
            Add(source, Page);
        }

        Assert.Equal([dist], (await _outputs.FindAsync(shop)).Select(f => f.Path));
        Add("shop/www/index.html", Page);
        Add("shop/www/js/app.tsx");
        ClearableFolder www = (await _outputs.FindAsync(shop)).Single(f => f.Path.EndsWith("www", StringComparison.Ordinal));
        Assert.Contains(@"“js\app.tsx”", www.WhyStays, StringComparison.Ordinal);
        await Assert.ThrowsAsync<DeployException>(() => _outputs.RecycleAsync(shop, www.Path));
        Assert.Empty(_bin.Taken);
    }

    [Fact]
    public async Task OfAnAngularWorkspace_TheOutputOfItsApp()
    {
        string shop = _folder.AddAngular("ng");
        string browser = Add("ng/dist/shop/browser/index.html", Page);
        Add("ng/dist/ui/package.json", "{}");
        Assert.Equal([browser], (await _outputs.FindAsync(shop)).Select(f => f.Path));
        string published = Path.GetDirectoryName(_folder.Add("ready/index.html", Page))!;
        Assert.Empty(await _outputs.FindAsync(published)); // it was added published: there is nothing else
    }

    [Fact]
    public async Task ThroughALink_NothingIsReached()
    {
        string shop = _folder.AddNode("shop", "\"build\": \"vite build\"");
        string mine = Add("mine/index.html", Page);
        Link(Path.Combine(shop, "dist"), mine);
        Assert.Contains("is a link", Assert.Single(await _outputs.FindAsync(shop)).WhyStays, StringComparison.Ordinal);
        await Assert.ThrowsAsync<DeployException>(() => _outputs.RecycleAsync(shop, Path.Combine(shop, "dist")));

        string build = Add("shop/build/index.html", Page);
        Link(Path.Combine(build, "assets"), mine);
        Assert.Contains("“assets”", (await _outputs.FindAsync(shop)).Single(f => f.Path == build).WhyStays, StringComparison.Ordinal);

        string web = _folder.AddWeb("web");
        Add("far/publish/web.dll");
        Link(Path.Combine(_folder.Root, "web", "bin"), Path.Combine(_folder.Root, "far"));
        Assert.Empty(await _outputs.FindAsync(web));
        Assert.Empty(_bin.Taken);
        Assert.True(File.Exists(Path.Combine(mine, "index.html")));
    }

    [Fact]
    public async Task WhatGitKeeps_IsSource_AndWithoutAnAnswerItStays()
    {
        string shop = _folder.AddNode("shop", "\"build\": \"vite build\"");
        string dist = Add("shop/dist/index.html", Page);
        _git.Answer = "index.html\0";
        Assert.Contains("part of the source", Assert.Single(await _outputs.FindAsync(shop)).WhyStays, StringComparison.Ordinal);
        Assert.Equal(dist, _git.Folder);
        _git.Answer = null;
        Assert.Contains("Git did not say", Assert.Single(await _outputs.FindAsync(shop)).WhyStays, StringComparison.Ordinal);
        (_git.Answer, _git.IsCutOff) = (string.Empty, true); // nothing read is not "nothing kept"
        Assert.Contains("Git did not say", Assert.Single(await _outputs.FindAsync(shop)).WhyStays, StringComparison.Ordinal);
        Assert.Contains("Git did not say", Assert.Single(await new SourceOutputs(_bin).FindAsync(shop)).WhyStays, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WithTheRealGit_AnIgnoredFolderGoes_AndAKeptOneStays()
    {
        using var repository = new GitSandbox();
        repository.Write("package.json", """{ "scripts": { "build": "vite build" } }""");
        repository.Write(".gitignore", "dist/\n");
        repository.Write("dist/index.html", Page);
        repository.Write("www/index.html", Page);
        repository.Git("add", ".");
        var outputs = new SourceOutputs(_bin, new ProcessSandboxedCommandRunner(CommandAllowlist.Default) { RunsAtLowPriority = false });
        IReadOnlyList<ClearableFolder> found = await outputs.FindAsync(repository.Path);
        Assert.Null(found.Single(f => Path.GetFileName(f.Path) == "dist").WhyStays);
        Assert.Contains("Git keeps files", found.Single(f => Path.GetFileName(f.Path) == "www").WhyStays, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ACancelOrAProblem_LeavesItThere()
    {
        string shop = _folder.AddNode("shop", "\"build\": \"vite build\""), dist = Add("shop/dist/index.html", Page);
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _outputs.RecycleAsync(shop, dist, cancel.Token));
        _bin.Fails = new DeployException("Windows has no Recycle Bin for it.");
        Assert.Contains("no Recycle Bin", (await Assert.ThrowsAsync<DeployException>(() => _outputs.RecycleAsync(shop, dist))).Message, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(dist, "index.html")));
        await Assert.ThrowsAsync<DeployException>(() => _outputs.FindAsync(Path.Combine(_folder.Root, "nowhere")));
    }

    /// <summary>The real part of Windows, stopped just before it does anything. The open file would keep the folder there in any case.</summary>
    [Fact]
    public void Windows_IsStopped_BeforeItDeletes()
    {
        string folder = Add("to go/file.txt");
        using FileStream open = File.Open(Path.Combine(folder, "file.txt"), FileMode.Open, FileAccess.Read, FileShare.None);
        var bin = new WindowsRecycleBin { StopsAlways = true };
        Assert.Throws<DeployException>(() => bin.Put(folder));
        Assert.Equal(folder, bin.Asked?.Path);
        Assert.True(File.Exists(Path.Combine(folder, "file.txt")));
        Assert.Contains("could not be put", Assert.Throws<DeployException>(() => new WindowsRecycleBin { StopsAlways = true }.Put(Path.Combine(_folder.Root, "nowhere"))).Message, StringComparison.Ordinal);
    }

    /// <returns>The folder of the file.</returns>
    private string Add(string file, string text = "x") => Path.GetDirectoryName(_folder.Add(file, text))!;

    private void Link(string path, string target)
    {
        _links.Add(path);
        using Process process = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{path}\" \"{target}\"") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true })!;
        process.WaitForExit();
        Assert.NotNull(new DirectoryInfo(path).LinkTarget);
    }
}
