using System.Diagnostics;
using Maswadda.Application.Deploy;
using Maswadda.DeployHost;
using Xunit;

namespace Maswadda.Tests.Deploy;

/// <summary>A change is over only when the process with the new configuration answers, and none from before.</summary>
public sealed class IisHandoverTests : IDisposable
{
    private static readonly DeployTarget At = new("Shop", "/shop", 8080, "", "P");
    private readonly IisWorkbench _b = new();

    public void Dispose() => _b.Dispose();

    [Theory]
    [InlineData(DeployKind.AspNetCore)]
    [InlineData(DeployKind.Static)]
    public async Task NoProcessFromBefore_AnswersForTheNewVersion(DeployKind kind)
    {
        Guid id = Guid.NewGuid();
        await DeployAsync(id, "v1", 1, kind);
        _b.Iis.OldLives = 10;
        List<string> steps = [];
        Assert.Equal(DeployState.Running, (await DeployAsync(id, "v2", 2, kind, steps)).State);
        Assert.Contains("Waiting until the process from before has ended", steps);
        AssertNewAnswers();

        Assert.Equal((DeployState.Running, "v1"), await Switch(id, "v1"));
        AssertNewAnswers();
        Assert.Equal(0, _b.Iis.AskedTooEarly);
    }

    [Theory]
    [InlineData(DeployKind.AspNetCore)]
    [InlineData(DeployKind.Static)]
    public async Task ANewProcessWithTheConfigurationFromBefore_IsReplacedOnce(DeployKind kind)
    {
        Guid id = Guid.NewGuid();
        await DeployAsync(id, "v1", 1, kind);
        _b.Iis.Overtaken = 1;
        _b.Iis.Calls.Clear();
        Assert.Equal(DeployState.Running, (await DeployAsync(id, "v2", 2, kind)).State);
        Assert.Equal(3, _b.Iis.Calls.Count(c => c == "RecyclePool")); // the third brings the version into the folder of the app
        AssertNewAnswers();
    }

    [Fact]
    public async Task AProcessThatDoesNotEnd_IsSaid()
    {
        Guid id = Guid.NewGuid();
        await DeployAsync(id, "v1", 1);
        _b.Iis.OldLives = int.MaxValue;
        _b.Patience = _b.Patience with { Old = TimeSpan.FromMilliseconds(200) };
        _b.Restart();
        DeployStatus status = await DeployAsync(id, "v2", 2);
        Assert.Equal((DeployState.Deployed, "v2"), (status.State, status.LiveVersion));
        Assert.Contains("process from before", status.Reason, StringComparison.Ordinal);
        Assert.Contains("process from before", (await Assert.ThrowsAsync<DeployException>(() => _b.Work.ChangePoolAsync("P", PoolAction.Recycle, CancellationToken.None))).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(IisIdentity.NetworkService, 0)]
    [InlineData(IisIdentity.LocalService, 1)]
    [InlineData(IisIdentity.LocalSystem, 1)]
    public async Task ANewAccount_IsInUseWhenTheCallEnds(IisIdentity identity, int overtaken)
    {
        await DeployAsync(Guid.NewGuid(), "v1", 1);
        (_b.Iis.OldLives, _b.Iis.Overtaken) = (5, overtaken);
        await _b.Work.SetPoolAccountAsync("P", new IisAccount(identity), CancellationToken.None);
        string expected = identity switch { IisIdentity.NetworkService => "S-1-5-20", IisIdentity.LocalService => "S-1-5-19", _ => "S-1-5-18" };
        Assert.Equal(expected, _b.Iis.Request("Shop", "/shop")!.Worker.User!.Value);
    }

    [Fact]
    public async Task AnAnswerOfAnotherPool_DoesNotCount()
    {
        // Until IIS knows a new application, the website's own pool answers for it, and may not read its files.
        _b.Probe.ElsewhereFirst = 3;
        DeployStatus status = await DeployAsync(Guid.NewGuid(), "v1", 1);
        Assert.Equal((DeployState.Running, null), (status.State, status.Reason));
        Assert.Equal(0, _b.Probe.ElsewhereFirst);
    }

    [Fact]
    public async Task AnAppThatEndsAtTheStart_IsSaidBeforeIisGivesUp()
    {
        _b.Patience = _b.Patience with { Answer = TimeSpan.FromMinutes(2) };
        _b.Restart();
        _b.Probe.Hangs = true;
        _b.Probe.Output = "Starting\nUnhandled exception. System.InvalidOperationException: no connection string\n   at Program.Main()\n";
        var time = Stopwatch.StartNew();
        DeployStatus status = await DeployAsync(Guid.NewGuid(), "v1", 1);
        Assert.Equal(DeployState.FailedToStart, status.State);
        Assert.Contains("System.InvalidOperationException", status.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain("connection string", status.Reason, StringComparison.Ordinal);
        Assert.InRange(time.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(60));
    }

    [Fact]
    public async Task AnAppThatOnlyTakesLong_IsNotCalledFailed()
    {
        _b.Patience = _b.Patience with { Answer = TimeSpan.FromMilliseconds(300) };
        _b.Restart();
        _b.Probe.Hangs = true;
        DeployStatus status = await DeployAsync(Guid.NewGuid(), "v1", 1);
        Assert.Equal(DeployState.Deployed, status.State);
        Assert.Contains("not answered yet", status.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ACancelledWait_KeepsTheChange_AndSaysThatItIsNotSure()
    {
        Guid id = Guid.NewGuid();
        await DeployAsync(id, "v1", 1);
        _b.Iis.OldLives = int.MaxValue;
        using var stop = new CancellationTokenSource();
        DeployStatus status = await _b.Work.DeployAsync(_b.Request(_b.Net("App"), At, id, "v2", 2), s =>
        {
            if (s.StartsWith("Waiting", StringComparison.Ordinal))
            {
                stop.Cancel();
            }
        }, stop.Token);
        Assert.Equal((DeployState.Deployed, "v2"), (status.State, status.LiveVersion));
    }

    [Fact]
    public async Task NothingOfTheCheck_StaysInTheVersion()
    {
        await DeployAsync(Guid.NewGuid(), "v1", 1, DeployKind.Static);
        Assert.Empty(Directory.EnumerateDirectories(_b.LiveFolder("Shop", "/shop"), "maswadda-*"));
    }

    private void AssertNewAnswers() => Assert.Equal(_b.LiveFolder("Shop", "/shop"), _b.Iis.Request("Shop", "/shop")!.FolderOf("Shop", "/shop"));

    private async Task<(DeployState, string?)> Switch(Guid id, string version)
    {
        DeployStatus status = await _b.Work.SwitchAsync(id, version, CancellationToken.None);
        return (status.State, status.LiveVersion);
    }

    private Task<DeployStatus> DeployAsync(Guid id, string version, int day, DeployKind kind = DeployKind.AspNetCore, List<string>? steps = null) =>
        _b.DeployAsync(_b.Request(kind == DeployKind.Static ? _b.Pages($"<html><head><base href=\"/\"></head><body>{version}</body></html>") : _b.Net("App"), At, id, version, day, kind: kind), steps);
}
