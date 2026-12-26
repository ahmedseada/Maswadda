using Maswadda.Application.ApiRequests;
using Maswadda.Application.Automation;
using Maswadda.Application.Elements;
using Maswadda.Application.Launcher;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Application.Ports;
using Maswadda.Application.Variables;
using Maswadda.Infrastructure.Launcher;
using Maswadda.Tests.Launcher;
using Maswadda.Tests.TestDoubles;
using Maswadda.Tests.Validation;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Maswadda.Tests.Automation;

/// <summary>The cards that already run, through the small contract a hook uses.</summary>
public sealed class CardRunnerTests
{
    private const string Token = "hunter2-correct-horse";

    [Fact]
    public async Task ARequest_IsShownWithoutItsSecret_AndSentAsItWasShown()
    {
        await using AutomationFixture f = await AutomationFixture.CreateAsync();
        var (server, secrets) = (new Server(), new Secrets());
        var runner = new ApiRequestRunner(server, secrets);
        CanvasItem card = await f.AddAsync(CanvasItemType.ApiRequest, "Orders", new ApiRequestElementCore(new ApiRequestData { Method = "POST", Address = "http://localhost:5000/orders", SignIn = ApiSignIn.Bearer }).Save());
        new ApiSecretGuard(secrets, card.Id).Keep(ApiRequestRules.TokenKey, Token, "http://localhost:5000");

        string shown = (await runner.DescribeAsync(card))!;
        Assert.Contains("http://localhost:5000/orders", shown, StringComparison.Ordinal);
        Assert.DoesNotContain(Token, shown, StringComparison.Ordinal);
        CardRunResult result = await runner.RunAsync(card, "; rm -rf / {{TOKEN}}");
        Assert.Equal(CardRunResult.Ok("200 OK"), result);
        Assert.Equal("http://localhost:5000/orders", Assert.Single(server.Calls).Address.ToString());
        Assert.DoesNotContain("rm -rf", server.Calls[0].ToString(), StringComparison.Ordinal);

        server.Status = 500;
        Assert.False((await runner.RunAsync(card, null)).Success);
        card.UpdateText(new ApiRequestElementCore(new ApiRequestData { Address = "http://elsewhere.example/orders", SignIn = ApiSignIn.Bearer }).Save(), f.Clock.UtcNow);
        CardRunResult refused = await runner.RunAsync(card, null);
        Assert.Contains("never sent to this server", refused.Error, StringComparison.Ordinal);
        Assert.Equal(2, server.Calls.Count);
        card.UpdateText(new ApiRequestElementCore().Save(), f.Clock.UtcNow);
        Assert.Null(await runner.DescribeAsync(card));
    }

    [Fact]
    public async Task AnEnvironment_IsShownWithItsCommands_AndStarted()
    {
        await using EnvironmentTestKit kit = await EnvironmentTestKit.CreateAsync();
        kit.AddFile("Api/package.json", """{ "scripts": { "start": "vite --port 5199" } }""");
        await kit.Card.AddAsync([kit.AddFolder("Api")]);
        await EnvironmentTestKit.WaitAsync(() => kit.Card.Rows.Count == 1 && kit.Card.Rows[0].StartCommand.Length > 0);
        await kit.Card.Saving;
        CanvasItem card = (await kit.Harness.Items.GetByIdAsync(kit.Card.Id))!;
        LauncherEnvironment work = await kit.Catalog.SaveEnvironmentAsync(new LauncherEnvironment { Name = "Work", Apps = [new(kit.Card.Rows[0].App.Id)] });
        var chosen = new EnvironmentElementCore();
        chosen.SetEnvironment(work.Id);
        card.UpdateText(chosen.Save(), kit.Clock.UtcNow);
        var runner = new EnvironmentRunner(kit.Catalog, kit.Runner);
        string? shown = await runner.DescribeAsync(card);
        Assert.Contains(kit.Card.Rows[0].StartCommand, shown, StringComparison.Ordinal);
        CardRunResult result = await runner.RunAsync(card, "& calc.exe");
        Assert.Equal(CardRunResult.Ok("1 started"), result);
        Assert.DoesNotContain("calc.exe", Assert.Single(kit.Processes.Started).ToString(), StringComparison.Ordinal);
        card.UpdateText(new EnvironmentElementCore().Save(), kit.Clock.UtcNow);
        Assert.Null(await runner.DescribeAsync(card));
    }

    [Fact]
    public async Task ACommand_RunsOnlyWhenTheUserAllowedItOnItsCard_AndNeverGetsTheEventsText()
    {
        using var folder = new TempFolder();
        await using AutomationFixture f = await AutomationFixture.CreateAsync();
        IServiceProvider services = f.Pads.Provider;
        (CommandRuns runs, CommandApprovals approvals) = (services.GetRequiredService<CommandRuns>(), services.GetRequiredService<CommandApprovals>());
        var runner = new CommandRunner(runs, approvals, services.GetRequiredService<PadVariables>(), services.GetRequiredService<IBoardRepository>());
        var core = new CommandElementCore(new CommandElementData { Command = "echo hello", Folder = folder.Path });
        CanvasItem card = await f.AddAsync(CanvasItemType.Command, "Greet", core.Save());
        Assert.Equal($"echo hello\nin {folder.Path}", await runner.DescribeAsync(card));

        CardRunResult refused = await runner.RunAsync(card, null);
        Assert.Contains("did not write this command", refused.Error, StringComparison.Ordinal);
        Assert.False(await approvals.HasAsync(core.Mark)); // the hook adds no permission
        Assert.Null(runs.Find(card.Id));

        await approvals.AddAsync(core.Mark);
        List<Guid> started = [];
        runs.Started += started.Add;
        Assert.Equal(CardRunResult.Ok("exit code 0"), await runner.RunAsync(card, "& echo injected > injected.txt"));
        Assert.Equal(["hello"], runs.Find(card.Id)!.Look().Lines);
        Assert.Equal([card.Id], started);
        Assert.Empty(Directory.GetFiles(folder.Path));

        card.UpdateText(new CommandElementCore(new CommandElementData { Command = "exit 3", Folder = folder.Path }).Save(), f.Clock.UtcNow);
        Assert.False((await runner.RunAsync(card, null)).Success); // another command, not allowed
        await approvals.AddAsync(CommandElementCore.Load(card.TextContent).Mark);
        Assert.Equal("exit code 3", (await runner.RunAsync(card, null)).Error);

        card.UpdateText(new CommandElementCore(new CommandElementData { Command = "ping -n 60 127.0.0.1", Folder = folder.Path }).Save(), f.Clock.UtcNow);
        await approvals.AddAsync(CommandElementCore.Load(card.TextContent).Mark);
        using var stop = new CancellationTokenSource();
        Task<CardRunResult> running = runner.RunAsync(card, null, stop.Token);
        await Eventually.TrueAsync(() => runs.Find(card.Id) is { IsRunning: true });
        Assert.Contains("still running", (await runner.RunAsync(card, null)).Error, StringComparison.Ordinal);
        await stop.CancelAsync(); // the hook was switched off
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
        await Eventually.TrueAsync(() => !runs.Find(card.Id)!.IsRunning);
    }

    private sealed class Server : IApiRequestPort
    {
        public List<ApiCall> Calls { get; } = [];

        public int Status { get; set; } = 200;

        public Task<ApiAnswer> SendAsync(ApiCall call, CancellationToken ct = default)
        {
            Calls.Add(call);
            return Task.FromResult(new ApiAnswer { Status = Status, Reason = Status == 200 ? "OK" : "Error" });
        }
    }

    private sealed class Secrets : IApiSecretStore
    {
        private readonly Dictionary<(Guid, string), string> _values = [];

        public IReadOnlyCollection<string> Keys(Guid cardId) => [.. _values.Keys.Where(k => k.Item1 == cardId).Select(k => k.Item2)];

        public string? Get(Guid cardId, string key) => _values.GetValueOrDefault((cardId, key));

        public void Set(Guid cardId, string key, string? value)
        {
            _values.Remove((cardId, key));
            if (!string.IsNullOrEmpty(value))
            {
                _values[(cardId, key)] = value;
            }
        }

        public void Move(Guid from, Guid to)
        {
        }
    }
}
