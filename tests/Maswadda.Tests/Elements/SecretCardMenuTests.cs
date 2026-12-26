using Maswadda.App.Actions;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.Elements;

public sealed class SecretCardMenuTests
{
    [Fact]
    public async Task ASecretOffersNoAi_AndATimerStartsWithOneClick()
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        Board pad = await h.CreatePadAsync("Tools");
        CanvasItem[] cards = [.. new[] { CanvasItemType.Secret, CanvasItemType.Timer }.Select((type, i) =>
            CanvasItem.Create(pad.Id, type, type.ToString(), CanvasRect.Create(i * 400, 0, 300, 240), StorageMode.Inline, h.Clock.UtcNow))];
        foreach (CanvasItem card in cards)
        {
            await h.Items.SaveAsync(card);
        }

        await h.Main.InitializeAsync();
        await h.Main.ShowPadAsync(pad.Id);
        ElementActionContext context = h.Board.CreateActionContext();

        CanvasItemViewModel secret = h.Board.Items.Single(i => i.Id == cards[0].Id);
        IReadOnlyList<ActionDescriptor> actions = secret.GetActions(context);
        Assert.DoesNotContain(actions, a => a.RequiresAi);
        Assert.Contains(actions, a => a.Id == "secret.copy");
        Assert.Equal("secret.copy", secret.GetPrimaryAction(context)?.Id);

        CanvasItemViewModel timer = h.Board.Items.Single(i => i.Id == cards[1].Id);
        Assert.Equal("timer.startPause", timer.GetPrimaryAction(context)?.Id);
        Assert.Contains(timer.GetActions(context, ActionPlacement.Popover), a => a.Id == "timer.startPause");
    }
}
