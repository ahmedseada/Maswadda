using Maswadda.Application.Deploy;
using Maswadda.Infrastructure.Deploy;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.Deploy;

/// <summary>Which publishes go together, which wait and for what. The last tests build tiny projects with the real dotnet.</summary>
public sealed class PublishTogetherTests : IDisposable
{
    private const long Gigabyte = 1L << 30;

    private readonly PublishTestFolder _folder = new();
    private readonly List<string[]> _prepared = [];
    private Func<PublishGroup, Task>? _prepare;

    public void Dispose() => _folder.Dispose();

    [Fact]
    public async Task ThoseThatShareLibraries_ArePreparedOnce_AndThenBuiltTogether()
    {
        string common = Lib("Common"), own = Lib("Own", common);
        using PublishLine line = NewLine();
        Entered a = Enter(line, App("A", common)), b = Enter(line, App("B", common)), c = Enter(line, App("C", own)), alone = Enter(line, App("Alone", Lib("Else")));
        await Eventually.TrueAsync(() => new[] { a, b, c, alone }.All(e => e.IsIn));
        Assert.Equal(["A", "B", "C"], Assert.Single(_prepared).Order());
        Assert.Equal((true, true, true, false), (a.Place.IsPrepared, b.Place.IsPrepared, c.Place.IsPrepared, alone.Place.IsPrepared));
        Assert.All(new[] { a, b, c, alone }, e => Assert.Empty(e.Said)); // nobody waited

        // One that comes later waits for all that build what it needs.
        Entered late = Enter(line, App("Late", own));
        await Eventually.TrueAsync(() => late.Said.Count == 1);
        Assert.Matches("^Waiting for [ABC]: both build (Own|Common)$", late.Said[0]);
        a.Place.Dispose();
        b.Place.Dispose();
        c.Place.Dispose();
        await Eventually.TrueAsync(() => late.IsIn);
        Assert.Null(late.Said[^1]); // until then it named the next one that it waited for
    }

    [Theory]
    [InlineData("""<Target Name="Mine" BeforeTargets="Publish" />""", false)]
    [InlineData("""<Target Name="Mine"><Exec Command="x" /></Target>""", true)]
    [InlineData("""<PropertyGroup><OutputPath>..\bin</OutputPath></PropertyGroup>""", true)]
    [InlineData("""<PropertyGroup><PublishAot>true</PublishAot></PropertyGroup>""", false)]
    [InlineData("""<PropertyGroup><TargetFrameworks>net10.0;net9.0</TargetFrameworks></PropertyGroup>""", false)]
    [InlineData("""<Import Project="$(Somewhere)\x.props" />""", true)]
    public void WhatASharedBuildCouldChange_GoesAlone(string more, bool isWide)
    {
        string common = Lib("Common");
        PublishTouch odd = Touch(App("Odd", common, more)), plain = Touch(App("Plain", common)), far = Touch(App("Far", null));
        Assert.True(odd.Meets(plain));
        Assert.False(odd.Joins(plain));
        Assert.Equal(isWide, odd.Meets(far));
        Assert.False(plain.Meets(far));
    }

    [Fact]
    public void TheirFolders_DecideWhoMeets()
    {
        string common = Lib("Common"), a = App("A", common), b = App("B", common);
        Assert.True(Touch(a).Joins(Touch(b)));
        Assert.False(Touch(a, "Debug").Joins(Touch(b))); // the same project.assets.json for both
        Assert.True(Touch(a, "Debug").Meets(Touch(b)));

        // An app that another one references is built with it.
        PublishTouch over = Touch(App("Over", a));
        Assert.False(over.Joins(Touch(a)));
        Assert.True(over.Meets(Touch(a)));

        // With artifacts of all projects in one folder, each still has its own there.
        _folder.Add("Directory.Build.props", "<Project><PropertyGroup><ArtifactsPath>$(MSBuildThisFileDirectory)artifacts</ArtifactsPath></PropertyGroup></Project>");
        Assert.Contains(Path.Combine(_folder.Root, "artifacts", "bin", "A"), Touch(a).Own);
        Assert.False(Touch(App("Far", null)).Meets(Touch(a)));

        // npm projects meet in a workspace, and where a script leaves its folder.
        string one = _folder.AddNode("web/one", "\"build\": \"x\""), two = _folder.AddNode("web/two", "\"build\": \"x\"");
        Assert.False(Touch(one).Meets(Touch(two)));
        _folder.Add("web/package.json", """{ "workspaces": ["one", "two"] }""");
        Assert.True(Touch(one).Meets(Touch(two)));
        Assert.False(Touch(one).Meets(Touch(a)));
        Assert.True(Touch(_folder.AddNode("out", "\"build\": \"vite build --outDir ../A/wwwroot\"")).Meets(Touch(a)));
    }

    [Fact]
    public async Task WithLittleMemory_OneIsBuiltAtATime_AndMoreWhenThereIsSome()
    {
        long free = 0;
        using PublishLine line = NewLine(() => Interlocked.Read(ref free));
        Entered a = Enter(line, App("A", null)), b = Enter(line, App("B", null));
        await Eventually.TrueAsync(() => (a.IsIn || b.IsIn) && a.Said.Count + b.Said.Count == 1);
        Entered waits = a.IsIn ? b : a;
        Assert.Contains("too little free memory", waits.Said[0], StringComparison.Ordinal);
        Assert.False(waits.IsIn);
        Interlocked.Exchange(ref free, 12 * Gigabyte);
        await Eventually.TrueAsync(() => waits.IsIn);
    }

    [Fact]
    public async Task ACancelOrAFailure_InTheSharedPart_StopsOnlyThoseItBelongsTo()
    {
        string common = Lib("Common");
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _prepare = async group =>
        {
            await gate.Task;
            group.All.Single(m => m.Touch.Name == "B").Failure = new DeployException("B is broken.");
        };
        using PublishLine line = NewLine();
        using var stop = new CancellationTokenSource();
        Entered a = Enter(line, App("A", common)), b = Enter(line, App("B", common)), c = Enter(line, App("C", common), stop.Token), d = Enter(line, App("D", common));
        await Eventually.TrueAsync(() => _prepared.Count == 1);
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => c.Task);
        gate.SetResult();
        Assert.Equal("B is broken.", (await Assert.ThrowsAsync<DeployException>(() => b.Task)).Message);

        // The others were not prepared, so they build the library themselves: one after the other.
        await Eventually.TrueAsync(() => (a.IsIn || d.IsIn) && a.Said.Count + d.Said.Count == 1);
        (Entered first, Entered second) = a.IsIn ? (a, d) : (d, a);
        Assert.Equal($"Waiting for {first.Place.Touch.Name}: both build Common", second.Said[0]);
        Assert.False(second.IsIn);
        first.Place.Dispose();
        await Eventually.TrueAsync(() => second.IsIn);
    }

    /// <summary>With the real dotnet: the files are those of one publish alone.</summary>
    [Fact]
    public async Task Together_GivesTheSameFiles_AndABrokenLibraryStopsOnlyWhatNeedsIt()
    {
        _folder.Add("nuget.config", "<configuration><packageSources><clear /></packageSources></configuration>");
        string common = Lib("Common"), broken = Lib("Broken");
        string[] apps = [App("One", common), App("Two", common), App("Bad", broken)];
        _folder.Add("Bad/Bad.csproj", File.ReadAllText(apps[2]).Replace("</ItemGroup>", $"<ProjectReference Include=\"{common}\" /></ItemGroup>", StringComparison.Ordinal));
        _folder.Add("Broken/Broken.cs", "public class Broken { missing x; }");
        using var publisher = new DeployPublisher();
        List<string> before = await _folder.PublishAsync(apps[0], "Release", "alone", with: publisher);
        Assert.DoesNotContain(before, l => l.Contains("Building once", StringComparison.Ordinal));

        var lines = apps.Select(_ => new PublishTestFolder.Lines()).ToArray();
        Task[] all = [.. apps.Select((a, i) => publisher.PublishAsync(new PublishRequest(a, "Release", _folder.New($"{i}")), lines[i]))];
        string reason = (await Assert.ThrowsAsync<DeployException>(() => all[2])).Message;
        await Task.WhenAll(all[0], all[1]);
        Assert.StartsWith("The build failed: ", reason, StringComparison.Ordinal);
        Assert.Contains("error CS0246", reason, StringComparison.Ordinal);
        Assert.Contains("> Building once for 3 projects: Common", lines[0].All);
        Assert.Contains(lines[0].All, l => l.StartsWith("> dotnet publish One.csproj", StringComparison.Ordinal));
        Assert.DoesNotContain(lines[0].All, l => l.Contains("CS0246", StringComparison.Ordinal));
        Assert.Equal(Files(_folder.New("alone")), Files(_folder.New("0")));
        Assert.True(File.Exists(Path.Combine(_folder.New("1"), "Common.dll")));
        Assert.False(File.Exists(Path.Combine(_folder.New("2"), "Bad.dll")));
        Assert.DoesNotContain(Directory.GetDirectories(Path.GetTempPath(), "Maswadda.Publish.*").Select(d => PublishTouch.TextOf(Path.Combine(d, "Shared.proj"))), t => t?.Contains(Path.GetFileName(_folder.Root), StringComparison.Ordinal) == true);

        static string[] Files(string folder) => [.. Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
            .Select(f => $"{Path.GetRelativePath(folder, f)} {Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(f)))}")];
    }

    private PublishLine NewLine(Func<long>? free = null) => new(new PublishRoom(16, 16 * Gigabyte, free ?? (() => 12 * Gigabyte)), async (group, _, _) =>
    {
        _prepared.Add([.. group.All.Select(m => m.Touch.Name)]);
        if (_prepare is not null)
        {
            await _prepare(group);
            return;
        }

        foreach (PublishPlace member in group.All)
        {
            member.IsPrepared = true;
        }
    });

    private static Entered Enter(PublishLine line, string project, CancellationToken ct = default)
    {
        var entered = new Entered();
        line.Come();
        line.Came();
        entered.Task = line.EnterAsync(Touch(project), new PublishNeed(2, Gigabyte / 2), new PublishTestFolder.Lines(), entered.Say, ct);
        return entered;
    }

    private static PublishTouch Touch(string source, string environment = "Release")
    {
        PublishPlan plan = PublishPlan.For(source);
        return PublishTouch.Of(plan, plan.Ways[0] with { Environment = environment }, default);
    }

    private string Lib(string name, string? uses = null)
    {
        _folder.Add($"{name}/{name}.cs", $"namespace {name}s; public class {name} {{ }}");
        return _folder.Add($"{name}/{name}.csproj", $"""<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>{Uses(uses)}</Project>""");
    }

    private string App(string name, string? uses, string more = "")
    {
        _folder.Add($"{name}/Program.cs", "WebApplication.CreateBuilder(args).Build().Run();");
        return _folder.Add($"{name}/{name}.csproj", $"""<Project Sdk="Microsoft.NET.Sdk.Web"><PropertyGroup><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings><UseAppHost>false</UseAppHost></PropertyGroup>{Uses(uses)}{more}</Project>""");
    }

    private static string Uses(string? project) => project is null ? string.Empty : $"""<ItemGroup><ProjectReference Include="{project}" /></ItemGroup>""";

    private sealed class Entered
    {
        private readonly List<string?> _said = [];

        public Task<PublishPlace> Task { get; set; } = null!;

        public bool IsIn => Task.IsCompletedSuccessfully;

        public PublishPlace Place => Task.Result;

        public IReadOnlyList<string?> Said
        {
            get
            {
                lock (_said)
                {
                    return [.. _said];
                }
            }
        }

        public void Say(string? why)
        {
            lock (_said)
            {
                _said.Add(why);
            }
        }
    }
}
