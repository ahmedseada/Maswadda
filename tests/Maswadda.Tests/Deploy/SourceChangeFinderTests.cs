using System.Diagnostics;
using Maswadda.Application.Deploy;
using Maswadda.Infrastructure.Deploy;
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.Deploy;

public sealed class SourceChangeFinderTests(ITestOutputHelper output) : IDisposable
{
    private static readonly DateTimeOffset Published = new(2026, 12, 20, 14, 0, 0, TimeSpan.Zero);

    private readonly PublishTestFolder _folder = new();
    private readonly SourceChangeFinder _finder = new();

    public void Dispose() => _folder.Dispose();

    [Fact]
    public async Task OfADotNetProject_WhatWasSavedSince_AlsoInWhatItRefersTo_AndNothingThatABuildMade()
    {
        string web = _folder.AddWeb("src/web");
        string folder = Directory.Exists(web) ? web : Path.GetDirectoryName(web)!;
        string project = Directory.EnumerateFiles(folder, "*.csproj").Single();
        File.WriteAllText(project, File.ReadAllText(project).Replace("</Project>", """<ItemGroup><ProjectReference Include="..\core\core.csproj" /></ItemGroup></Project>""", StringComparison.Ordinal));
        _folder.Add("src/core/core.csproj", """<Project Sdk="Microsoft.NET.Sdk"><ItemGroup><ProjectReference Include="../data/data.csproj" /><ProjectReference Include="../web/web.csproj" /></ItemGroup></Project>""");
        _folder.Add("src/data/data.csproj", """<Project Sdk="Microsoft.NET.Sdk" />""");
        _folder.Add("Directory.Packages.props", "<Project />");
        Old();
        Assert.Equal(SourceChanges.None, await _finder.FindAsync(web, Published));

        // Nothing of this is source.
        foreach (string made in new[] { "src/web/bin/Release/web.dll", "src/web/obj/a.cs", "src/web/ClientApp/node_modules/x/index.js", "src/web/ClientApp/dist/main.js", "src/web/.vs/state.json", "src/web/.angular/cache.json", "src/web/web.csproj.user", "src/web/app.log", "src/other/Other.cs" })
        {
            _folder.Add(made);
        }

        Assert.Equal(SourceChanges.None, await _finder.FindAsync(web, Published));

        Save("src/web/wwwroot/site.css", 1);
        Save("src/data/Orders.cs", 2);
        Save("Directory.Packages.props", 3);
        SourceChanges found = (await _finder.FindAsync(web, Published))!;
        Assert.Equal((3, false), (found.Count, found.IsMore));
        Assert.Equal(["Directory.Packages.props", "Orders.cs", "site.css"], found.Some); // the newest first
        Assert.Equal(1, (await _finder.FindAsync(web, Published.AddMinutes(2.5)))!.Count);
    }

    [Fact]
    public async Task OfAnNpmProject_WithoutItsOutput_AndOnlySomeNames()
    {
        string site = _folder.AddNode("site", """ "build": "vite build --outDir made/web" """);
        Old();
        _folder.Add("site/made/web/index.html");
        Assert.Equal(0, (await _finder.FindAsync(site, Published))!.Count);
        for (int i = 0; i < 9; i++)
        {
            Save($"site/src/part{i}.ts", i + 1);
        }

        SourceChanges found = (await _finder.FindAsync(site, Published))!;
        Assert.Equal((9, 6, "part8.ts"), (found.Count, found.Some.Count, found.Some[0]));
    }

    [Fact]
    public async Task WhatCantBeKnown_IsNotGuessed()
    {
        Assert.Null(await _finder.FindAsync(Path.Combine(_folder.Root, "gone"), Published));
        _folder.Add("published/index.html");
        Assert.Null(await _finder.FindAsync(Path.Combine(_folder.Root, "published"), Published));
        string site = _folder.AddNode("site", """ "build": "vite build" """);
        using var stop = new CancellationTokenSource();
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _finder.FindAsync(site, Published, stop.Token));
    }

    [Fact]
    public async Task ManyFiles_AreCountedQuickly()
    {
        string site = _folder.AddNode("site", """ "build": "vite build" """);
        for (int i = 0; i < 3_000; i++)
        {
            _folder.Add($"site/src/{i / 50}/{i}.ts");
        }

        long at = Stopwatch.GetTimestamp();
        Assert.Equal(3_002, (await _finder.FindAsync(site, Published.AddYears(-20)))!.Count);
        output.WriteLine($"3,000 files: {Stopwatch.GetElapsedTime(at).TotalMilliseconds:F0} ms");
    }

    private void Old()
    {
        foreach (string file in Directory.EnumerateFiles(_folder.Root, "*", SearchOption.AllDirectories))
        {
            File.SetLastWriteTimeUtc(file, Published.UtcDateTime.AddDays(-1));
        }
    }

    private void Save(string name, int minute) => File.SetLastWriteTimeUtc(_folder.Add(name), Published.UtcDateTime.AddMinutes(minute));
}
