using System.IO.Pipelines;
using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using Idrak.Abstraction.Generation;
using Idrak.Mcp;
using Idrak.Mcp.Abstractions;
using Maswadda.Ai.Idrak;
using Maswadda.Ai.Idrak.Mcp;
using Maswadda.App.Sandbox;
using Maswadda.Application.Mcp;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using PipeOptions = System.IO.Pipes.PipeOptions;
using StreamClientTransport = ModelContextProtocol.Protocol.StreamClientTransport;
using Tool = Idrak.Abstraction.Generation.Tool;

namespace Maswadda.Tests.Mcp;

/// <summary>Connects external servers in memory: each connection is a fake Idrak MCP server over pipes (no process, no network).</summary>
internal sealed class InMemoryConnector(IToolRegistry registry) : IMcpServerConnector, IAsyncDisposable
{
    private readonly List<McpHost> _hosts = [];

    public int Connections => _hosts.Count;

    public async Task<McpToolSource> ConnectAsync(McpExternalServerSettings server, CancellationToken ct)
    {
        var toServer = new Pipe();
        var toClient = new Pipe();
        McpHost host = await McpHost.StartAsync(McpServerTransports.Stdio, registry,
            new McpHostOptions { ServerName = "fake-" + server.Name, Input = toServer.Reader.AsStream(), Output = toClient.Writer.AsStream() }, ct);
        _hosts.Add(host);
        return await McpTools.ConnectAsync(new StreamClientTransport(toServer.Writer.AsStream(), toClient.Reader.AsStream()), ct);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (McpHost host in _hosts)
        {
            await host.DisposeAsync();
        }
    }

    public static IToolRegistry FakeServerTools()
    {
        var searchSchema = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject { ["q"] = new JsonObject { ["type"] = "string" }, ["count"] = new JsonObject { ["type"] = "integer" } },
            ["required"] = new JsonArray("q")
        };
        var textSchema = new JsonObject { ["type"] = "object", ["properties"] = new JsonObject { ["text"] = new JsonObject { ["type"] = "string" } } };
        return ToolRegistry.Create()
            .Add(Tool.Create("search", "Search the web.", searchSchema, (args, _) => Task.FromResult(
                $"Results for {(string?)args["q"]} (count {(int?)args["count"]}):\n1. [Result A](https://a.example.com/x)\n   about A\n2. [Local](http://127.0.0.1/secret)\n3. https://b.example.org/y Result B")))
            .Add(Tool.Create("echo", "Echo text.", textSchema, (args, _) => Task.FromResult((string?)args["text"] ?? string.Empty)))
            .Add(Tool.Create("slow", "Never ends.", textSchema, async (_, ct) =>
            {
                await Task.Delay(Timeout.Infinite, ct);
                return "never";
            }))
            .Build();
    }
}

[Trait("Category", "Mcp")]
public sealed class McpServerAndHubTests
{
    private static readonly AppSettings NoConfirm = AppSettings.Default with { McpConfirmWriteTools = false };

    [Fact]
    public async Task Server_ServesTheCatalogOverIdrakMcp_WithUniformErrors()
    {
        var context = new McpTestContext(NoConfirm);
        Board board = await context.AddBoardAsync("Served");
        var toServer = new Pipe();
        var toClient = new Pipe();
        await using McpHost host = await McpHost.StartAsync(McpServerTransports.Stdio, new McpCatalogToolRegistry(context.Catalog()),
            new McpHostOptions { ServerName = "maswadda", Input = toServer.Reader.AsStream(), Output = toClient.Writer.AsStream() });
        await using McpToolSource client = await McpTools.ConnectAsync(new StreamClientTransport(toServer.Writer.AsStream(), toClient.Reader.AsStream()));

        IReadOnlyList<Tool> tools = await client.ListToolsAsync();
        string tree = await client.CallAsync("maswadda_board_tree", []);
        string created = await client.CallAsync("maswadda_card_upsert", new JsonObject { ["type"] = "text", ["title"] = "From MCP", ["text"] = "hello" });
        var invalid = await Assert.ThrowsAsync<InvalidOperationException>(() => client.CallAsync("maswadda_card_upsert", new JsonObject { ["title"] = "x" }));

        Assert.Equal("maswadda", client.ServerName);
        Assert.Equal(12, tools.Count);
        Assert.Contains("(Changes Maswadda", tools.Single(t => t.Definition.Name == "maswadda_card_upsert").Definition.Description);
        Assert.Equal(board.Id.ToString(), (string?)JsonNode.Parse(tree)!["board"]!["id"]);
        Assert.True((bool)JsonNode.Parse(created)!["created"]!);
        Assert.Contains("\"code\":\"invalid_arguments\"", invalid.Message);
        Assert.Single(await context.Items.GetByBoardIdAsync(board.Id));
    }

    [Fact]
    public async Task Host_ListensOnLoopbackWithARequiredToken_AndTheStdioBridgeChecksItToo()
    {
        int port = FreePort();
        var context = new McpTestContext(AppSettings.Default with { McpServerPort = port });
        await using var host = new IdrakMcpServerHost(context.Catalog(), context.Settings, context.Monitor, NullLogger<IdrakMcpServerHost>.Instance);

        McpServerStatus status = await host.StartAsync();

        Assert.True(status.IsRunning, status.Error);
        Assert.Equal($"http://127.0.0.1:{port}/mcp", status.HttpEndpoint);
        Assert.Equal(status.Token, context.Settings.Current.McpServerToken);
        Assert.True(status.Token!.Length >= 32);
        Assert.Null(context.Monitor.ServerStatus.Token);

        await using (McpToolSource client = await McpTools.ConnectHttpAsync(new Uri(status.HttpEndpoint!), status.Token))
        {
            Assert.Equal(12, (await client.ListToolsAsync()).Count);
        }

        await Assert.ThrowsAnyAsync<Exception>(() => McpTools.ConnectHttpAsync(new Uri(status.HttpEndpoint!), "wrong-token"));

        await using (var refused = new NamedPipeClientStream(".", status.PipeName!, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly))
        {
            await refused.ConnectAsync(5000);
            await refused.WriteAsync(Encoding.UTF8.GetBytes("MASWADDA-MCP nope\n"));
            Assert.Equal("ERR token", await IdrakMcpServerHost.ReadLineAsync(refused, 64, CancellationToken.None));
        }

        await using (var pipe = new NamedPipeClientStream(".", status.PipeName!, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly))
        {
            await pipe.ConnectAsync(5000);
            await pipe.WriteAsync(Encoding.UTF8.GetBytes($"MASWADDA-MCP {status.Token}\n"));
            Assert.Equal("OK", await IdrakMcpServerHost.ReadLineAsync(pipe, 64, CancellationToken.None));
            await using McpToolSource stdio = await McpTools.ConnectAsync(new StreamClientTransport(pipe, pipe));
            Assert.Equal(12, (await stdio.ListToolsAsync()).Count);
        }

        Assert.Contains(context.Monitor.Snapshot().Refusals, r => r.Status == 401);
        await host.StopAsync();
        Assert.False(host.Status.IsRunning);
    }

    [Fact]
    public async Task Hub_ProbesListsCallsAndLogsEveryExternalCall()
    {
        var settings = new TestSettingsService(AppSettings.Default with
        {
            McpExternalServers = [new McpExternalServerSettings { Name = "fake", Command = "fake-server" }]
        });
        await using var connector = new InMemoryConnector(InMemoryConnector.FakeServerTools());
        await using var hub = new IdrakMcpToolHubService(settings, NullLogger<IdrakMcpToolHubService>.Instance, connector: connector, httpHandler: new FakeHttpHandler());

        Assert.Equal(McpServerHealth.NotConnected, Assert.Single(hub.Servers).Health);
        Assert.Equal(0, connector.Connections);

        McpExternalServerState probed = await hub.ProbeAsync("fake");
        AiResult<string> echo = await hub.CallToolAsync("fake:echo", new JsonObject { ["text"] = "hi" });
        AiResult<string> missing = await hub.CallToolAsync("nope:tool", []);

        Assert.True(probed.Health == McpServerHealth.Healthy, $"{probed.Health}: {probed.LastError}");
        Assert.Equal(3, probed.ToolCount);
        Assert.NotNull(probed.LastLatencyMs);
        Assert.Equal(["web_fetch", "web_search", "fake:echo", "fake:search", "fake:slow"], hub.Tools.Select(t => t.QualifiedName));
        Assert.Equal("hi", echo.Value);
        Assert.False(missing.IsSuccess);
        Assert.Equal(1, hub.Servers[0].Calls);
        Assert.Contains(hub.RecentCalls, c => c.What == "connect fake" && c.State == McpHubCallState.Succeeded);
        Assert.Contains(hub.RecentCalls, c => c.What == "call fake:echo" && c.State == McpHubCallState.Succeeded && c.Details.Contains("hi"));
    }

    [Fact]
    public async Task Hub_RunningCallsCanBeCancelledFromTheActivityLog()
    {
        var settings = new TestSettingsService(AppSettings.Default with
        {
            McpExternalServers = [new McpExternalServerSettings { Name = "fake", Command = "fake-server" }]
        });
        await using var connector = new InMemoryConnector(InMemoryConnector.FakeServerTools());
        await using var hub = new IdrakMcpToolHubService(settings, NullLogger<IdrakMcpToolHubService>.Instance, connector: connector, httpHandler: new FakeHttpHandler());
        McpExternalServerState connected = await hub.ProbeAsync("fake");
        Assert.True(connected.Health == McpServerHealth.Healthy, connected.LastError);

        Task<AiResult<string>> slow = hub.CallToolAsync("fake:slow", []);
        McpHubCall running = await WaitForAsync(() => hub.RecentCalls.FirstOrDefault(c => c.What == "call fake:slow" && c.State == McpHubCallState.Running));
        Assert.True(hub.CancelCall(running.Id));
        AiResult<string> result = await slow.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.False(result.IsSuccess);
        Assert.Contains("cancelled", result.Message);
        Assert.Equal(McpHubCallState.Cancelled, hub.RecentCalls.First(c => c.Id == running.Id).State);
        Assert.False(hub.CancelCall(running.Id));
    }

    [Fact]
    public async Task Hub_SearchesWithTheChosenToolAndFetchesOnlyPublicPages()
    {
        var settings = new TestSettingsService(AppSettings.Default with
        {
            McpExternalServers = [new McpExternalServerSettings { Name = "fake", Command = "fake-server" }],
            McpWebSearchTool = "fake:search"
        });
        var http = new FakeHttpHandler().Route("https://a.example.com/x", "<html><script>x()</script><body><h1>Title A</h1><p>Body   text</p></body></html>");
        await using var connector = new InMemoryConnector(InMemoryConnector.FakeServerTools());
        await using var hub = new IdrakMcpToolHubService(settings, NullLogger<IdrakMcpToolHubService>.Instance, connector: connector, httpHandler: http);
        McpExternalServerState connected = await hub.ProbeAsync("fake");
        Assert.True(connected.Health == McpServerHealth.Healthy, connected.LastError);

        AiResult<IReadOnlyList<WebSearchHit>> hits = await hub.SearchWebAsync("tiny models", 5);
        AiResult<string> page = await hub.FetchPageAsync("https://a.example.com/x");
        AiResult<string> local = await hub.FetchPageAsync("http://127.0.0.1:47615/mcp");

        Assert.True(hits.IsSuccess, hits.Message);
        Assert.Equal(["https://a.example.com/x", "https://b.example.org/y"], hits.Value!.Select(h => h.Url));
        Assert.Contains(hub.RecentCalls, c => c.What == "call fake:search" && c.Details.Contains("\"q\":\"tiny models\"") && c.Details.Contains("\"count\":5"));
        Assert.Equal("Title A Body text", page.Value);
        Assert.False(local.IsSuccess);
        Assert.DoesNotContain(http.Requested, u => u.Contains("127.0.0.1"));
    }

    [Fact]
    public async Task SandboxRunner_RunsAllowedExesOnly_InAllowedFolders_WithIsolatedCopiesAndTimeouts()
    {
        string root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"MaswaddaSandbox_{Guid.NewGuid():N}")).FullName;
        File.WriteAllText(Path.Combine(root, "readme.txt"), "x");
        Directory.CreateDirectory(Path.Combine(root, "bin"));
        File.WriteAllText(Path.Combine(root, "bin", "big.dll"), "skip me");
        var runner = new SandboxedCommandRunner();
        try
        {
            SandboxedCommandResult ok = await runner.RunAsync(Request(root, "dotnet", ["--version"]));
            SandboxedCommandResult isolated = await runner.RunAsync(Request(root, "dotnet", ["--version"]) with { Isolation = SandboxIsolation.IsolatedCopy, KeepIsolatedCopy = true });
            SandboxedCommandResult notAllowed = await runner.RunAsync(Request(root, "cmd", ["/c", "echo hi"]));
            SandboxedCommandResult outside = await runner.RunAsync(Request(root, "dotnet", ["--version"]) with { WorkingDirectory = Path.GetTempPath() });
            SandboxedCommandResult slow = await runner.RunAsync(Request(root, "ping", ["-n", "30", "127.0.0.1"]) with
            {
                AllowedExecutables = ["ping"],
                Timeout = TimeSpan.FromSeconds(1)
            });

            Assert.True(ok.Succeeded, ok.Output);
            Assert.Matches(@"^\d+\.\d+", ok.Output);
            Assert.NotEqual(root, isolated.RanIn);
            Assert.True(File.Exists(Path.Combine(isolated.IsolatedCopy!, "readme.txt")));
            Assert.False(Directory.Exists(Path.Combine(isolated.IsolatedCopy!, "bin")));
            Directory.Delete(isolated.IsolatedCopy!, recursive: true);
            Assert.True(notAllowed.Refused);
            Assert.True(outside.Refused);
            Assert.True(slow.TimedOut);
            Assert.True(slow.Duration < TimeSpan.FromSeconds(15));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task RepoRunner_AppliesIdraksGitRulesAndRunsBuildsInAnIsolatedCopy()
    {
        string root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"MaswaddaRepo_{Guid.NewGuid():N}")).FullName;
        var runner = new IdrakRepoCommandRunner(new SandboxedCommandRunner());
        try
        {
            RepoCommandResult version = await runner.RunAsync(root, "dotnet --version", ["dotnet", "git"], TimeSpan.FromSeconds(60));
            RepoCommandResult push = await runner.RunAsync(root, "git push origin main", ["dotnet", "git"], TimeSpan.FromSeconds(30));
            RepoCommandResult shell = await runner.RunAsync(root, "dotnet --version && del x", ["dotnet", "git"], TimeSpan.FromSeconds(30));

            Assert.Equal(0, version.ExitCode);
            Assert.True(push.Refused);
            Assert.True(shell.Refused);
            Assert.Empty(Directory.EnumerateFileSystemEntries(root));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static SandboxedCommandRequest Request(string root, string exe, IReadOnlyList<string> args) => new()
    {
        Executable = exe,
        Arguments = args,
        WorkingDirectory = root,
        AllowedRoots = [root],
        AllowedExecutables = ["dotnet", "git"],
        Timeout = TimeSpan.FromSeconds(60)
    };

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static async Task<T> WaitForAsync<T>(Func<T?> probe) where T : class
    {
        for (int i = 0; i < 200; i++)
        {
            if (probe() is { } value)
            {
                return value;
            }

            await Task.Delay(25);
        }

        throw new TimeoutException("Condition not reached.");
    }
}
