using System.Collections.Concurrent;
using System.IO.Pipelines;
using System.Text.Json;
using Idrak.Mcp;
using Maswadda.Ai.Idrak;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.ApiRequests;
using Maswadda.Application.Elements;
using Maswadda.Application.McpCards;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Variables;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Tests.Mcp;
using Maswadda.Tests.TestDoubles;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Maswadda.Tests.McpCards;

/// <summary>An MCP server of the tests, over pipes in this process. It keeps what it was sent.</summary>
internal sealed class ToolServer : IMcpServerConnector, IAsyncDisposable
{
    public const string TextSchema = """{"type":"object","properties":{"text":{"type":"string","description":"What to say"}},"required":["text"]}""";

    private readonly List<(McpServer Server, Pipe Output)> _servers = [];

    public List<(string Name, string Description, string Schema, bool IsDestructive)> Tools { get; } =
    [
        ("echo", "Says it back", TextSchema, false),
        ("delete", "Deletes a file", """{"type":"object","properties":{"path":{"type":"string"}},"required":["path"]}""", true),
        ("fail", "Always fails", TextSchema, false),
        ("hang", "Never answers", """{"type":"object"}""", false),
        ("big", "Five megabytes", """{"type":"object"}""", false)
    ];

    public ConcurrentQueue<(string Tool, string Arguments)> Seen { get; } = [];

    public int Connections { get; private set; }

    public bool Hangs { get; set; }

    public async Task<McpToolSource> ConnectAsync(McpExternalServerSettings server, CancellationToken ct)
    {
        Connections++;
        if (Hangs)
        {
            await Task.Delay(Timeout.Infinite, ct);
        }

        var toServer = new Pipe();
        var toClient = new Pipe();
        var options = new McpServerOptions { ServerInfo = new Implementation { Name = "test", Version = "1" }, Capabilities = new ServerCapabilities { Tools = new ToolsCapability() } };
        options.Handlers.ListToolsHandler = (_, _) => ValueTask.FromResult(new ListToolsResult
        {
            Tools = [.. Tools.Select(t => new Tool
            {
                Name = t.Name, Description = t.Description, InputSchema = JsonDocument.Parse(t.Schema).RootElement, Annotations = t.IsDestructive ? new ToolAnnotations { DestructiveHint = true } : null
            })]
        });
        options.Handlers.CallToolHandler = async (call, stop) =>
        {
            string name = call.Params!.Name;
            string sent = JsonSerializer.Serialize(call.Params.Arguments);
            Seen.Enqueue((name, sent));
            string text = call.Params.Arguments?.TryGetValue("text", out JsonElement said) == true ? said.ToString() : "done";
            if (name == "hang")
            {
                await Task.Delay(Timeout.Infinite, stop);
            }

            return new CallToolResult { IsError = name == "fail", Content = [new TextContentBlock { Text = name == "big" ? Big : text }] };
        };
        McpServer made = McpServer.Create(new StreamServerTransport(toServer.Reader.AsStream(), toClient.Writer.AsStream()), options);
        _servers.Add((made, toClient));
        _ = made.RunAsync(CancellationToken.None);
        return await McpTools.ConnectAsync(new StreamClientTransport(toServer.Writer.AsStream(), toClient.Reader.AsStream()), ct);
    }

    public static string Big { get; } = "[" + string.Join(',', Enumerable.Range(0, 100_000).Select(i => $$"""{"id":{{i}},"name":"Item number {{i}}","on":true}""")) + "]";

    /// <summary>The program behind the connections ends, as when it crashes.</summary>
    public async Task CrashAsync()
    {
        foreach ((McpServer server, Pipe output) in _servers)
        {
            await server.DisposeAsync();
            await output.Writer.CompleteAsync();
        }

        _servers.Clear();
    }

    public async ValueTask DisposeAsync() => await CrashAsync();
}

/// <summary>A pad with MCP Tool cards over <see cref="ToolServer"/>, the real hub, the real storage and the real variables.</summary>
internal sealed class McpCardKit : IAsyncDisposable
{
    private McpCardKit()
    {
    }

    public const string Server = "files";

    public PadWorkspaceHarness Pads { get; private set; } = null!;

    public ToolServer Server1 { get; } = new();

    public TestSettingsService Settings { get; } = new(AppSettings.Default with { McpExternalServersJson = McpExternalServerJson.Write([Set("node files.js")]) });

    public IdrakMcpToolHubService Hub { get; private set; } = null!;

    public McpToolCardRunner Runner { get; private set; } = null!;

    public DictionaryServiceProvider Services { get; private set; } = null!;

    public LogLines Log { get; } = new();

    public Board Pad { get; private set; } = null!;

    public PadVariables Variables => Pads.Services.GetRequiredService<PadVariables>();

    public IApiSecretStore Store => Pads.Services.GetRequiredService<IApiSecretStore>();

    public static McpExternalServerSettings Set(string command) => new() { Name = Server, Command = command.Split(' ')[0], Arguments = command.Split(' ')[1..] };

    public static async Task<McpCardKit> CreateAsync()
    {
        var kit = new McpCardKit();
        kit.Hub = new IdrakMcpToolHubService(kit.Settings, kit.Log, connector: kit.Server1);
        kit.Pads = await PadWorkspaceHarness.CreateAsync(appServices: pads =>
        {
            kit.Runner ??= new McpToolCardRunner(kit.Hub, kit.Settings, pads.Items, pads.Services.GetRequiredService<IVariableResolver>(), pads.Services.GetRequiredService<IApiSecretStore>(), pads.Clock);
            return kit.Services = new DictionaryServiceProvider(pads.Services).Add<IMcpToolCardRunner>(kit.Runner).Add<IMcpClientHub>(kit.Hub).Add<ISettingsService>(kit.Settings).Add<IUiDeliveryBus>(pads.Bus);
        });
        kit.Pad = await kit.Pads.CreatePadAsync("Pad");
        await kit.Pads.Main.InitializeAsync();
        await kit.Pads.Main.ShowPadAsync(kit.Pad.Id);
        return kit;
    }

    public async Task<McpToolElementViewModel> NewCardAsync() =>
        (McpToolElementViewModel)(await Pads.Board.CreateElementAtAsync(CanvasItemType.McpTool, 0, 0, title: "MCP Tool"))!;

    /// <summary>A card with a tool, chosen from the list as the user does.</summary>
    public async Task<McpToolElementViewModel> CardAsync(string tool, params (string Field, string Text)[] values)
    {
        McpToolElementViewModel card = await NewCardAsync();
        await ChooseAsync(card, tool);
        await TypeAsync(card, values);
        return card;
    }

    public static async Task ChooseAsync(McpToolElementViewModel card, string tool)
    {
        await Run(card.ChooseCommand);
        if (card.Choices.FirstOrDefault(c => c.Tool is null) is { } server)
        {
            await Run(card.PickCommand, server);
        }

        await Run(card.PickCommand, card.Choices.Single(c => c.Tool?.Name == tool));
    }

    public static async Task TypeAsync(McpToolElementViewModel card, params (string Field, string Text)[] values)
    {
        foreach ((string field, string text) in values)
        {
            card.Fields.Single(f => f.Field.Name == field).Text = text;
        }

        await Run(card.SaveCommand);
    }

    public async Task<McpToolData> StoredAsync(Guid card) => McpToolElementCore.Load((await Pads.Items.GetByIdAsync(card))!.TextContent).Data;

    public async Task<Guid> StoreAsync(McpToolData data, string title = "Card")
    {
        CanvasItem item = CanvasItem.Create(Pad.Id, CanvasItemType.McpTool, title, CanvasRect.Create(0, 0, 380, 420), StorageMode.Inline, Pads.Clock.UtcNow, textContent: new McpToolElementCore(data).Save());
        await Pads.Items.SaveAsync(item);
        return item.Id;
    }

    public static Task Run(System.Windows.Input.ICommand command, object? parameter = null) => command switch
    {
        AsyncRelayCommand run => run.ExecuteAsync(parameter),
        _ => Task.Run(() => command.Execute(parameter))
    };

    public async ValueTask DisposeAsync()
    {
        await Hub.DisposeAsync();
        await Server1.DisposeAsync();
        await Pads.DisposeAsync();
    }

    public sealed class LogLines : ILogger<IdrakMcpToolHubService>
    {
        public ConcurrentQueue<string> Lines { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Lines.Enqueue(formatter(state, exception) + exception);
    }
}
