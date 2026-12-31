using System.Diagnostics;
using Maswadda.Application.Deploy;
using Maswadda.Infrastructure.Deploy;
using Xunit;

namespace Maswadda.Tests.Deploy;

/// <summary>Publishing with a real dotnet, and with pretended package managers.</summary>
public sealed class DeployPublisherTests : IDisposable
{
    private readonly PublishTestFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    [Fact]
    public async Task AWebApp_IsPublishedByDotNet_AndAnErrorIsNamed()
    {
        using var real = new DeployPublisher();
        string project = _folder.AddWeb("Shop Api");
        PublishChoices choices = await real.LookAsync(Path.GetDirectoryName(project)!);
        Assert.Equal(("Shop Api", DeployKind.AspNetCore, "Release"), (choices.Name, choices.Kind, choices.Environments[0]));
        List<string> output = await _folder.PublishAsync(Path.GetDirectoryName(project)!, "Release", "api", with: real);
        Assert.True(File.Exists(Path.Combine(_folder.New("api"), "Shop Api.dll")));
        Assert.True(File.Exists(Path.Combine(_folder.New("api"), "web.config")));
        Assert.Equal("> dotnet publish Shop Api.csproj -c Release", output[0]);
        Assert.Equal(["bin", "obj", "Program.cs", "Shop Api.csproj"], Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(project)!).Select(p => Path.GetFileName(p)).Order(StringComparer.Ordinal).OrderBy(n => n.Contains('.', StringComparison.Ordinal)));

        _folder.Add("Shop Api/Program.cs", "int x = nothing;");
        DeployException error = await Assert.ThrowsAsync<DeployException>(() => _folder.PublishAsync(project, "Release", "broken", with: real));
        Assert.StartsWith("The build failed: Program.cs(1,9): error CS0103", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("[", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("package-lock.json", "npm run build -- --mode staging")]
    [InlineData("pnpm-lock.yaml", "pnpm run build --mode staging")]
    [InlineData("yarn.lock", "yarn run build --mode staging")]
    [InlineData(null, "npm run build -- --mode staging")]
    public async Task TheManagerOfTheLockFile_RunsTheScriptWithItsMode(string? lockFile, string expected)
    {
        string folder = _folder.AddNode("app", "\"build\": \"vite build\"");
        _folder.Add("app/.env.staging");
        if (lockFile is not null)
        {
            _folder.Add($"app/{lockFile}");
        }

        List<string> output = await _folder.PublishAsync(folder, "staging", "app");
        Assert.Equal(expected, (await File.ReadAllTextAsync(Path.Combine(_folder.New("app"), "index.html"))).Trim());
        Assert.Single(Directory.GetFileSystemEntries(_folder.New("app"))); // only the result, nothing of the project
        Assert.Equal(["> " + expected, "Copying dist"], output);
    }

    [Fact]
    public async Task Angular_BuildsWithItsOwnNg()
    {
        string folder = _folder.AddAngular("web");
        _folder.Add("web/dist/shop/3rdpartylicenses.txt");
        await _folder.PublishAsync(folder, "staging", "web");
        Assert.Equal("ng build shop --configuration staging", (await File.ReadAllTextAsync(Path.Combine(_folder.New("web"), "index.html"))).Trim());
        Assert.Single(Directory.GetFileSystemEntries(_folder.New("web")));
        Assert.Contains("no environment “live”", (await Assert.ThrowsAsync<DeployException>(() => _folder.PublishAsync(folder, "live", "x"))).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Angular_BehindAWrapper_IsFoundWhereTheOtherTargetWritesIt()
    {
        string folder = _folder.AddAngular("web", output: "dist/test-server/browser");
        _folder.Add("web/angular.json", """
            { "projects": { "shop": { "projectType": "application", "root": "", "architect": {
              "build": { "builder": "@angular-architects/native-federation:build", "options": {}, "configurations": { "production": { "target": "shop:esbuild:production" }, "test-server": { "target": "shop:esbuild:test-server" } } },
              "esbuild": { "builder": "@angular/build:application", "options": {}, "configurations": { "production": {}, "test-server": { "outputPath": "dist/test-server" } } } } } } }
            """);
        Assert.Equal(Path.Combine(folder, "dist", "test-server", "browser"), PublishPlan.For(folder).Ways.Single(w => w.Environment == "test-server").Outputs![0]);
        Assert.Equal(Path.Combine(folder, "dist", "shop", "browser"), PublishPlan.For(folder).Ways.Single(w => w.Environment == "production").Outputs![0]);
        Assert.Contains(@"Copying dist\test-server\browser", await _folder.PublishAsync(folder, "test-server", "web"));
        Assert.StartsWith("ng build shop --configuration test-server", await File.ReadAllTextAsync(Path.Combine(_folder.New("web"), "index.html")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AResultNobodyNamed_IsFoundThreeFoldersDeep()
    {
        string folder = _folder.AddAngular("web", output: "dist/elsewhere/browser");
        _folder.Add("web/dist/older/browser/index.html");
        File.SetLastWriteTimeUtc(Path.Combine(folder, "dist", "older", "browser", "index.html"), DateTime.UtcNow.AddHours(-1));
        Assert.Contains(@"Copying dist\elsewhere\browser", await _folder.PublishAsync(folder, "staging", "web"));
    }

    [Fact]
    public async Task WhatIsMissing_IsSaid()
    {
        string folder = _folder.AddAngular("web");
        Directory.Delete(Path.Combine(folder, "node_modules"), recursive: true);
        await FailsAsync("Run “npm install”");

        folder = _folder.AddNode("app", "\"build\": \"x\"");
        _folder.Add("app/bun.lock");
        await FailsAsync("bun was not found");
        File.Delete(Path.Combine(folder, "bun.lock"));

        _folder.Add("app/nothing.txt");
        _folder.Add("app/dist/index.html", "an older build, perhaps for another environment");
        File.SetLastWriteTimeUtc(Path.Combine(folder, "dist", "index.html"), DateTime.UtcNow.AddHours(-1));
        await FailsAsync("wrote no website");

        _folder.Add("app/fail.txt");
        await FailsAsync(@"The build failed: src\main.ts:3:1 - error TS2304: Cannot find name 'x'.");

        async Task FailsAsync(string reason) =>
            Assert.Contains(reason, (await Assert.ThrowsAsync<DeployException>(() => _folder.PublishAsync(folder, string.Empty, Guid.NewGuid().ToString("N")))).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ACancel_EndsTheWholeTree_AndOnlyRoomOrTheSameProjectIsWaitedFor()
    {
        string[] folders = [.. Enumerable.Range(1, 3).Select(i => _folder.AddNode($"app{i}", "\"build\": \"x\""))];
        foreach (string folder in folders)
        {
            _folder.Add(Path.Combine(folder, "hang.txt"));
        }

        // Room for two on this pretended PC.
        using var publisher = new DeployPublisher($"{Path.Combine(_folder.Root, "tools")};{Environment.SystemDirectory}", new PublishRoom(4, 16L << 30, () => 12L << 30));
        using var cancel = new CancellationTokenSource();
        PublishTestFolder.Lines[] lines = [new(), new(), new(), new()];
        List<Task> all = [];
        for (int i = 0; i < 3; i++)
        {
            all.Add(publisher.PublishAsync(new PublishRequest(folders[i], string.Empty, _folder.New($"{i}")), lines[i], cancel.Token));
            await Eventually(() => lines[i].All.Count > 0);
        }

        await Eventually(() => lines.Count(l => l.All.Contains("hanging")) == 2);
        Assert.Equal(["Waiting for its turn: 2 builds keep the processors busy…"], lines[2].All);
        Task again = publisher.PublishAsync(new PublishRequest(folders[0], string.Empty, _folder.New("again")), lines[3], cancel.Token);
        await Eventually(() => lines[3].All.Count > 0);
        Assert.Equal(["Waiting until the publish of it that is going on is done…"], lines[3].All);

        var watch = Stopwatch.StartNew();
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Task.WhenAll([.. all, again]));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20));

        // The places are free again, and no program holds the folders.
        folders.ToList().ForEach(f => File.Delete(Path.Combine(f, "hang.txt")));
        await _folder.PublishAsync(folders[2], string.Empty, "after", with: publisher);
        Directory.Delete(folders[0], recursive: true);
    }

    [Fact]
    public async Task APublishedFolder_IsCopiedAsItIs()
    {
        _folder.Add("ready/index.html", "x");
        _folder.Add("ready/assets/a.js", "y");
        PublishChoices choices = await _folder.Publisher.LookAsync(Path.Combine(_folder.Root, "ready"));
        Assert.Equal(("ready", DeployKind.Static, 0), (choices.Name, choices.Kind, choices.Environments.Count));
        await _folder.PublishAsync(Path.Combine(_folder.Root, "ready"), string.Empty, "copy");
        Assert.True(File.Exists(Path.Combine(_folder.New("copy"), "assets", "a.js")));
    }

    [Theory]
    [InlineData("✘ [ERROR] TS2304: Cannot find name 'x'.", true)]
    [InlineData("Error: Cannot find module 'vite'", true)]
    [InlineData("error during build:", true)]
    [InlineData("    0 Error(s)", false)]
    [InlineData("Copied error.html", false)]
    [InlineData("npm error code 1", false)]
    public void TheReason_IsTheFirstLineThatNamesAnError(string line, bool isReason) => Assert.Equal(isReason, DeployPublisher.ReasonIn(line, @"C:\x") is not null);

    private static async Task Eventually(Func<bool> isSo)
    {
        for (int i = 0; i < 400 && !isSo(); i++)
        {
            await Task.Delay(50);
        }

        Assert.True(isSo());
    }
}
