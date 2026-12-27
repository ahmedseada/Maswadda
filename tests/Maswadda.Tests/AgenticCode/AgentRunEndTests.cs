using Maswadda.App.Elements;
using Maswadda.Application.Automation;
using Maswadda.Application.Validation;
using Maswadda.Domain.Enums;
using Xunit;
using static Maswadda.Tests.AgenticCode.AgenticKit;

namespace Maswadda.Tests.AgenticCode;

/// <summary>What an Agentic Code job says about its end. The agent is pretended.</summary>
public sealed class AgentRunEndTests : IAsyncLifetime
{
    private readonly List<AgentRunEnd> _ends = [];
    private AgenticKit _kit = null!;

    public async Task InitializeAsync()
    {
        _kit = await CreateAsync();
        _kit.Agents.Ended += _ends.Add;
    }

    public async Task DisposeAsync() => await _kit.DisposeAsync();

    [Fact]
    public async Task AppliedChanges_AreAGoodEnd_AndReadyToLookAtIsNone()
    {
        AgenticCodeElementViewModel card = await DoneAsync();
        Assert.Empty(_ends);
        Assert.Equal(card.Id, Assert.Single(Assert.Single(_kit.Agents.Open).For).CardId);
        await RunCommandAsync(card.ApplyCommand);
        Assert.Equal((AgentResult.Good, "Claude Code", _kit.Pad.Id), (Assert.Single(_ends).Result, _ends[0].Run.Agent, _ends[0].Run.PadId));
        Assert.Empty(_kit.Agents.Open);
    }

    [Fact]
    public async Task ChangesThatFailTheTests_AreNoFinishedWork_AlsoWhenApplied()
    {
        _kit.Tests.Result = new ValidationResult { Status = ValidationStatus.Failed, Totals = new TestTotals(3, 2, 1, 0) };
        AgenticCodeElementViewModel card = await DoneAsync();
        await RunCommandAsync(card.ApplyCommand);
        Assert.Equal(AgentResult.Failed, Assert.Single(_ends).Result);
    }

    [Fact]
    public async Task DiscardedChanges_AreAStop()
    {
        AgenticCodeElementViewModel card = await DoneAsync();
        await RunCommandAsync(card.DiscardCommand);
        Assert.Equal((AgentResult.Stopped, "The changes were discarded."), (Assert.Single(_ends).Result, _ends[0].Why));
    }

    [Fact]
    public async Task AStoppedJob_IsAStop_AlsoWhenItsHalfWorkIsApplied()
    {
        AgenticCodeElementViewModel card = await _kit.AddAsync("Go on for ever");
        (Task work, _) = await _kit.StartAsync(card);
        await File.WriteAllTextAsync(Path.Combine(_kit.Runs.Find(card.Id)!.CopyFolder!, "app.txt"), "half\n");
        await RunCommandAsync(card.StopCommand);
        await work.WaitAsync(TimeSpan.FromSeconds(20));
        await card.Following;
        await RunCommandAsync(card.ApplyCommand);
        Assert.Equal(AgentResult.Stopped, Assert.Single(_ends).Result);
    }

    [Fact]
    public async Task ATaskListThatIsAdded_IsPartOfTheWork_WithItsOpenTasks()
    {
        var list = (TaskListElementViewModel)await _kit.AddAsync(CanvasItemType.TaskList, "Tasks", "[ ] One\n[x] Two\n[ ] Three");
        AgenticCodeElementViewModel card = await _kit.AddAsync("Do them");
        await _kit.Pads.Board.ConnectCardsAsync(list, card);
        await WaitAsync(() => card.Parts.Any());
        card.Parts.Single().IsAdded = true;
        (Task work, _) = await _kit.StartAsync(card);
        AgentWork given = Assert.Single(_kit.Agents.Open).WorkOn(list.Id)!;
        Assert.Equal([new AgentTask("One", 1, 1, 1), new AgentTask("Three", 1, 1, 1)], given.Tasks);
        await FinishAsync(card, work);
    }

    private async Task<AgenticCodeElementViewModel> DoneAsync()
    {
        AgenticCodeElementViewModel card = await _kit.AddAsync("Change it");
        await _kit.WorkAsync(card, copy => File.WriteAllText(Path.Combine(copy, "app.txt"), "one\n2\nthree\n"));
        Assert.True(card.IsReady);
        return card;
    }
}
