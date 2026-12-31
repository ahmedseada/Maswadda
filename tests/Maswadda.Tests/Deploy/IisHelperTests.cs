using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using Maswadda.App;
using Maswadda.App.AppWindows.Export;
using Maswadda.Application.Deploy;
using Maswadda.DeployHost;
using Maswadda.Infrastructure.Deploy;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.Deploy;

/// <summary>
/// The way between Maswadda and its administrator helper. The real program is started too, but never as administrator, and
/// without those rights it answers nothing about IIS.
/// </summary>
public sealed class IisHelperTests : IDisposable
{
    private readonly IisWorkbench _b = new();

    public void Dispose() => _b.Dispose();

    [Fact]
    public async Task ManyQuestionsAtOnce_AndTheSteps_GoThroughThePipe()
    {
        await using Line line = await Line.OpenAsync(_b.Work);
        DeployRequest request = _b.Request(_b.Net("App"), new DeployTarget("Shop", "/", 8080, "", "P"));
        List<string> steps = [];
        Task<System.Text.Json.JsonElement?> deploy = line.Client.AskAsync(new DeployCommand.Deploy(request), new Now(steps.Add), default);
        await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => line.Client.AskAsync(new DeployCommand.Read(), null, default)));
        Assert.Contains("Running", System.Text.Json.JsonSerializer.Deserialize<DeployStatus>((await deploy)!.Value, DeployWire.Json)!.ToString(), StringComparison.Ordinal);
        Assert.Contains("Switching IIS to this version", steps);
        var states = System.Text.Json.JsonSerializer.Deserialize<Dictionary<Guid, DeployStatus>>((await line.Client.AskAsync(new DeployCommand.Status([request.ProjectId]), null, default))!.Value, DeployWire.Json)!;
        Assert.Equal(DeployState.Running, states[request.ProjectId].State);

        Assert.Equal("This project is not installed on this computer.",
            (await Assert.ThrowsAsync<DeployException>(() => line.Client.AskAsync(new DeployCommand.Remove(Guid.NewGuid()), null, default))).Message);
    }

    [Fact]
    public async Task ADeployThatWaitsForItsApp_LetsOnlyThoseGoOnThatHaveNothingToDoWithIt()
    {
        await using Line line = await Line.OpenAsync(_b.Work);
        DeployRequest slow = Of("Slow", "/slow", "One"), other = Of("Other", "/other", "Two"), samePool = Of("Same", "/same", "One"), inside = Of("Inside", "/slow/inside", "Three");
        var answers = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _b.Probe.Slow = ("/slow", answers.Task);
        Task first = Deploy(slow);
        await Eventually.TrueAsync(() => _b.Probe.Asked.Count > 0);
        Task[] waiting = [Deploy(samePool), Deploy(inside)];
        await Deploy(other).WaitAsync(TimeSpan.FromSeconds(20));

        // Any other change waits for all of them, and a later deploy does not overtake it.
        Task change = line.Client.AskAsync(new DeployCommand.CreatePool("Late", new IisAccount(IisIdentity.ApplicationPool)), null, default);
        Task late = Deploy(Of("Last", "/last", "Four"));
        await Task.Delay(300);
        Assert.Equal(["Other", "Slow"], _b.Work.Installed().Select(p => p.Name).Order());
        Assert.DoesNotContain(true, waiting.Append(change).Append(late).Select(t => t.IsCompleted));

        answers.SetResult();
        await Task.WhenAll([first, .. waiting, change, late]).WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(["Inside", "Last", "Other", "Same", "Slow"], _b.Work.Installed().Select(p => p.Name).Order());
        Assert.All(_b.Work.Installed(), p => Assert.True(File.Exists(Path.Combine(_b.LiveFolder("Default Web Site", p.Target.Path), "App.dll"))));

        DeployRequest Of(string name, string path, string pool) => _b.Request(_b.Net("App"), new DeployTarget("Default Web Site", path, 0, "", pool), name: name);
        Task Deploy(DeployRequest request) => line.Client.AskAsync(new DeployCommand.Deploy(request), null, default);
    }

    [Fact]
    public async Task EveryCommand_IsTheSameOnTheOtherSide()
    {
        var binding = new IisBinding("http", "*", 80, "a");
        DeployCommand[] all =
        [
            new DeployCommand.Read(), new DeployCommand.Installed(), new DeployCommand.Status([Guid.NewGuid()]), new DeployCommand.Log(Guid.NewGuid(), 5), new DeployCommand.Changed(Guid.NewGuid()), new DeployCommand.LetSee("a", "/b"),
            new DeployCommand.Deploy(_b.Request("C:\\x", new DeployTarget("a", "/", 1, "", "p"))), new DeployCommand.FindFolder(Guid.NewGuid(), "a", new DeployTarget("a", "/", 1, "", "p"), "C:\\x"), new DeployCommand.Switch(Guid.NewGuid(), "v"), new DeployCommand.DeleteVersion(Guid.NewGuid(), "v"), new DeployCommand.Remove(Guid.NewGuid()),
            new DeployCommand.CreatePool("p", new IisAccount(IisIdentity.ServiceAccount, "u", "secret")), new DeployCommand.SetPoolAccount("p", new IisAccount(IisIdentity.LocalService)), new DeployCommand.ChangePool("p", PoolAction.Recycle),
            new DeployCommand.CreateSite("s", binding, "p"), new DeployCommand.SetSiteBindings("s", [binding]), new DeployCommand.SetFolder("s", "/", "C:\\x"), new DeployCommand.SetPoolOf("s", "/", "p"), new DeployCommand.ChangeSite("s", SiteAction.Stop),
            new DeployCommand.Variables(Guid.NewGuid()), new DeployCommand.RevealVariable(Guid.NewGuid(), "A"), new DeployCommand.SetVariables(Guid.NewGuid(), [new VariableChange("A", "secret", true, DateTimeOffset.UnixEpoch)]),
            new DeployCommand.ComputerVariables(), new DeployCommand.SetComputerVariables([new VariableChange("A", "secret", false, DateTimeOffset.UnixEpoch)]), new DeployCommand.PutComputerVariableBack("A"), new DeployCommand.RestartIis(), new DeployCommand.IisStart(),
            new DeployCommand.PoolSettings("p"), new DeployCommand.SetPoolSettings("p", new IisPoolSettings(true, 20, 1740, true)), new DeployCommand.CheckAccount(new IisAccount(IisIdentity.ServiceAccount, "u", "secret")), new DeployCommand.CheckPoolAccount("p"), new DeployCommand.PoolLogins()
        ];
        Assert.Equal(typeof(DeployCommand).GetNestedTypes().Length, all.Length);
        foreach (DeployCommand command in all)
        {
            using var way = new MemoryStream();
            await DeployWire.WriteAsync(way, new DeployCall(3, command), DeployWire.MaxCall, default);
            way.Position = 0;
            DeployCall there = (await DeployWire.ReadAsync<DeployCall>(way, DeployWire.MaxCall, default))!;
            Assert.Equal(System.Text.Json.JsonSerializer.Serialize(command, DeployWire.Json), System.Text.Json.JsonSerializer.Serialize(there.Command, DeployWire.Json));
            Assert.DoesNotContain("secret", there.ToString(), StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("""{"Id":1,"Command":{"do":"run","File":"cmd.exe"}}""")]
    [InlineData("""{"Id":1,"Command":{"do":"read","More":1}}""")]
    [InlineData("""{"Id":1,"Command":{"do":"pool","Name":null,"Action":0}}""")]
    [InlineData("""{"Id":1,"Command":{"do":"pool"}}""")]
    [InlineData("not json")]
    [InlineData("null")]
    public async Task WhatIsNoMessage_EndsTheHelper(string text)
    {
        byte[] json = Encoding.UTF8.GetBytes(text);
        await Ends([.. BitConverter.GetBytes(json.Length), .. json]);
    }

    [Theory]
    [InlineData(int.MaxValue)]
    [InlineData(DeployWire.MaxCall + 1)]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task AWrongSize_EndsTheHelper(int length) => await Ends(BitConverter.GetBytes(length));

    [Fact]
    public async Task WhenMaswaddaGoes_AHalfDoneDeployIsTakenBack()
    {
        string before = _b.Iis.Picture();
        string folder = _b.Net("App");
        for (int i = 0; i < 300; i++)
        {
            await File.WriteAllBytesAsync(Path.Combine(folder, $"f{i}"), new byte[20_000]);
        }

        Line line = await Line.OpenAsync(_b.Work);
        var copying = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task deploy = line.Client.AskAsync(new DeployCommand.Deploy(_b.Request(folder, new DeployTarget("Shop", "/", 8080, "", "P"))), new Now(s =>
        {
            if (s.StartsWith("Copying", StringComparison.Ordinal))
            {
                copying.TrySetResult();
            }
        }), default);
        await copying.Task.WaitAsync(TimeSpan.FromSeconds(20));
        line.Client.Dispose();
        await Assert.ThrowsAsync<DeployException>(() => deploy);
        await line.Server.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(before, _b.Iis.Picture());
        Assert.Empty(_b.Work.Installed());
        await line.DisposeAsync();
    }

    [Fact]
    public async Task TheRealHelper_WithoutAdministratorRights_SaysSo_AndEnds()
    {
        Assert.False(Environment.IsPrivilegedProcess, "Tests never run as administrator.");
        using var manager = new HelperIisManager(HelperFolder.Of(typeof(App.App).Assembly)) { HelperVerb = string.Empty };
        Assert.Contains("administrator rights", (await Assert.ThrowsAsync<DeployException>(() => manager.ConnectAsync())).Message, StringComparison.Ordinal);
        Assert.Equal("Connect to IIS first.", (await Assert.ThrowsAsync<DeployException>(() => manager.ReadAsync())).Message);
    }

    [Fact]
    public async Task TheRealHelper_TalksOnlyToTheProcessThatStartedIt()
    {
        using Process own = Process.GetCurrentProcess();
        string name = "Maswadda.Test." + RandomNumberGenerator.GetHexString(32);

        // It is told to wait for another process, as if this one were a stranger that found the pipe.
        using Process other = Process.Start(new ProcessStartInfo("cmd.exe", "/c pause") { CreateNoWindow = true, RedirectStandardInput = true })!;
        using Process helper = Run(name, other.Id, other.StartTime.ToFileTimeUtc());
        try
        {
            await using (var stranger = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous))
            {
                await stranger.ConnectAsync(20_000);
                Assert.Equal(0, await ReadOneAsync(stranger));

                // One client only, and nobody can put a pipe of the same name beside it.
                Assert.ThrowsAny<Exception>(() => new NamedPipeServerStream(name, PipeDirection.InOut, 1).Dispose());
            }

            Assert.False(helper.HasExited);
            other.Kill();
            await helper.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));
        }
        finally
        {
            Kill(other);
            Kill(helper);
        }

        // A process that is not there, or started at another time, is no reason to begin.
        using Process wrong = Run(name, own.Id, own.StartTime.ToFileTimeUtc() + 1);
        await wrong.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(3, wrong.ExitCode);

        static async Task<int> ReadOneAsync(Stream pipe)
        {
            try
            {
                return await pipe.ReadAsync(new byte[1]).AsTask().WaitAsync(TimeSpan.FromSeconds(20));
            }
            catch (IOException)
            {
                return 0;
            }
        }
    }

    [Fact]
    public void AChangedHelper_IsNotStarted()
    {
        HelperFolder real = HelperFolder.Of(typeof(App.App).Assembly);
        using (real.Hold())
        {
            // While it is held nobody can exchange it.
            Assert.ThrowsAny<IOException>(() => File.WriteAllText(Path.Combine(real.Folder, HelperFolder.Program), "x"));
            Assert.ThrowsAny<IOException>(() => File.Move(Path.Combine(real.Folder, "Maswadda.DeployHost.dll"), Path.Combine(real.Folder, "x.dll")));
        }

        string copy = Path.Combine(_b.Root, "Helper");
        foreach (string file in Directory.EnumerateFiles(real.Folder, "*", SearchOption.AllDirectories))
        {
            string to = Path.Combine(copy, Path.GetRelativePath(real.Folder, file));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(file, to);
        }

        HelperFolder mine = real with { Folder = copy };
        mine.Hold().Dispose();
        File.WriteAllText(Path.Combine(copy, "version.dll"), "planted");
        Assert.Throws<DeployException>(() => mine.Hold());
        File.Delete(Path.Combine(copy, "version.dll"));
        File.AppendAllText(Path.Combine(copy, "Maswadda.DeployHost.dll"), "x");
        Assert.Throws<DeployException>(() => mine.Hold());
        File.Delete(Path.Combine(copy, "Maswadda.DeployHost.dll"));
        Assert.Throws<DeployException>(() => mine.Hold());
        Assert.Throws<DeployException>(() => new HelperFolder(copy, new Dictionary<string, string>()).Hold());
    }

    [Fact]
    public void AnExportedApp_BringsTheWholeHelper()
    {
        string[] names = [.. ProgramFiles.OfThisProgram().FilesFor(complete: false).Select(f => f.Target)];
        Assert.All(HelperFolder.Of(typeof(App.App).Assembly).Hashes.Keys, f => Assert.Contains(Path.Combine(HelperFolder.Name, f), names, StringComparer.OrdinalIgnoreCase));
    }

    private static Process Run(string name, int process, long started) => Process.Start(new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, HelperFolder.Name, HelperFolder.Program))
    {
        ArgumentList = { name, process.ToString(CultureInfo.InvariantCulture), started.ToString(CultureInfo.InvariantCulture) }
    })!;

    private static void Kill(Process process)
    {
        if (!process.HasExited)
        {
            process.Kill();
        }
    }

    private async Task Ends(byte[] sent)
    {
        (Stream here, Stream there) = await PairAsync();
        await using (here)
        await using (there)
        {
            Task server = new Session(there, _b.Work).RunAsync(default);
            Assert.Equal(0, (await DeployWire.ReadAsync<DeployAnswer>(here, DeployWire.MaxAnswer, default))!.Id);
            await here.WriteAsync(sent);
            await server.WaitAsync(TimeSpan.FromSeconds(10));
        }

        Assert.Empty(_b.Iis.Calls);
    }

    private static async Task<(Stream Client, Stream Server)> PairAsync()
    {
        string name = "Maswadda.Test." + RandomNumberGenerator.GetHexString(32);
        var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        await Task.WhenAll(server.WaitForConnectionAsync(), client.ConnectAsync());
        return (client, server);
    }

    private sealed class Now(Action<string> report) : IProgress<string>
    {
        public void Report(string value) => report(value);
    }

    private sealed record Line(HelperConnection Client, Task Server, Stream Pipe) : IAsyncDisposable
    {
        public static async Task<Line> OpenAsync(IisWork work)
        {
            (Stream here, Stream there) = await PairAsync();
            Task server = new Session(there, work).RunAsync(default);
            return new Line(await HelperConnection.OpenAsync(here, default), server, there);
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await Server;
            await Pipe.DisposeAsync();
        }
    }
}
