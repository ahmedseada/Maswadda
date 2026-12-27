using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Maswadda.App.Actions;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Automation;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Tests.Elements;
using Maswadda.Tests.TestDoubles;
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.Automation;

/// <summary>The Event and the Hook card as they are drawn and clicked, on a desktop nobody sees.</summary>
public sealed class AutomationCardTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public void TheCards_AreDrawn_EmptyAndFilled(string theme) => HiddenDesktop.Run(async () =>
    {
        await using AutomationFixture f = await CreateAsync();
        CanvasItemViewModel[] empty = [await NewAsync(f, CanvasItemType.Event, null, 260), await NewAsync(f, CanvasItemType.Hook, null, 260)];
        CanvasItem notes = await f.AddAsync(CanvasItemType.Text, "Invoices", null);
        CanvasItem build = await f.AddAsync(CanvasItemType.Code, "Build the site", "dotnet publish src/Shop -c Release -o D:\\Sites\\Shop");
        CanvasItem files = await f.AddEventAsync(EventKind.TimerEnds);
        CanvasItem write = await f.AddHookAsync(HookAction.AddLine, d => d with { Check = HookCheck.Contains, CheckText = "invoice" });
        CanvasItem run = await f.AddHookAsync(HookAction.Run);
        await f.ChainAsync(files, write, notes);
        await f.ChainAsync(files, run, build);
        foreach ((string title, int minutes) in new[] { ("Tea", 85), ("Oven", 38), ("invoice call", 0) })
        {
            Ring(f, title);
            await f.QuietAsync();
            f.Clock.Advance(TimeSpan.FromMinutes(minutes));
        }

        await Eventually(() => f.StateOf(run).Question is not null);
        CanvasItemViewModel[] filled = [await OpenAsync(f, files, 320, 150), await OpenAsync(f, write, 320, 150), await OpenAsync(f, run, 340, 260)];
        ((EventElementViewModel)filled[0]).ShowsHistory = true;
        await Task.Delay(500);
        await SmallPicture.DrawAsync("automation-empty", theme, empty);
        Border drawn = await SmallPicture.DrawAsync("automation-filled", theme, filled);
        string all = string.Join(' ', SmallPicture.In<TextBlock>(drawn).Where(t => t.IsVisible || t.Visibility == Visibility.Visible).Select(t => t.Text));
        Assert.Contains("a timer ends", all, StringComparison.Ordinal);
        Assert.Contains("38 min ago", all, StringComparison.Ordinal);
        Assert.Contains("dotnet publish", all, StringComparison.Ordinal);
        Assert.Contains("“Invoices”", all, StringComparison.Ordinal);
        Dispose(empty.Concat(filled));
    });

    [Fact]
    public void ARightToLeftCard_IsMirrored_WithItsSentenceInOrder() => HiddenDesktop.Run(async () =>
    {
        await using AutomationFixture f = await CreateAsync();
        CanvasItem source = await f.AddEventAsync(EventKind.TimerEnds);
        CanvasItem files = await f.AddEventAsync(EventKind.FileNew, d => d with { Folder = @"D:\المستندات", Filter = "*.pdf" });
        CanvasItem hook = await f.AddHookAsync(HookAction.AddLine, d => d with { Check = HookCheck.Contains, CheckText = "فاتورة" });
        await f.ChainAsync(source, hook, await f.AddAsync(CanvasItemType.Text, "الفواتير", null));
        Ring(f, "فاتورة مايو");
        await f.UntilAsync(hook, 1);
        CanvasItemViewModel[] cards = [await OpenAsync(f, source, 320, 130, "حدث"), await OpenAsync(f, files, 320, 130, "ملف جديد"), await OpenAsync(f, hook, 320, 130, "خطّاف")];
        foreach (CanvasItemViewModel card in cards)
        {
            card.ToggleDirectionCommand.Execute(null);
        }

        await SmallPicture.DrawAsync("automation-arabic", "Light", cards);
        Assert.All(cards, c => Assert.True(c.IsRtl));
        Assert.Contains("المستندات", string.Join(' ', ((EventElementViewModel)cards[1]).Sentence.Select(p => p.Text)), StringComparison.Ordinal);
        Dispose(cards);
    });

    [Fact]
    public void ChoosingAnEvent_SwitchesItOn_AndAHookStaysOff() => HiddenDesktop.Run(async () =>
    {
        await using AutomationFixture f = await CreateAsync();
        var source = (EventElementViewModel)await NewAsync(f, CanvasItemType.Event, null, 300);
        var hook = (HookElementViewModel)await NewAsync(f, CanvasItemType.Hook, null, 300);
        Assert.Empty(source.Sentence);
        await ChooseAsync(source.FirstChoices, "event.kind.cardadded");
        await Eventually(() => source.IsOn);
        Assert.Equal("When a card is added", string.Join(' ', source.Sentence.Select(p => p.Text)));
        await ChooseAsync(hook.FirstChoices, "hook.do.notify");
        await Eventually(() => hook.IsChosen);
        Assert.False(hook.IsOn);
        hook.ToggleSwitchCommand.Execute(null);
        await Eventually(() => hook.IsOn);
        await Eventually(() => hook.Note == "Draw a line from an Event to this card.");
        await f.ConnectAsync(source.Model, hook.Model);
        await Eventually(() => hook.Note.Length == 0);
        await f.AddAsync(CanvasItemType.Text, "One", "x");
        await Eventually(() => source.IsLit); // it stays lit for some seconds only, and the hook may take longer on a busy computer
        await Eventually(() => hook.Last?.Text == "Notification shown");

        // Changing the card in the card keeps it on; an undo of that is a change from outside.
        _ = ChooseAsync(hook.Sentence[^1].Choices!, "hook.if.monday"); // two changes in a row, the first is still being saved
        await ChooseAsync(hook.Sentence[^1].Choices!, "hook.if.sunday");
        await Eventually(() => hook.Sentence[^1].Text == "from Sunday to Thursday");
        Assert.True(hook.IsOn);
        await f.QuietAsync();
        Assert.True(hook.IsOn);
        await SavedAsync(f);
        Assert.Equal(hook.Model.TextContent, await f.TextAsync(hook.Model));
        source.ToggleSwitchCommand.Execute(null);
        await Eventually(() => !source.IsOn && source.Note == "Off");
        Dispose([source, hook]);
    });

    /// <summary>The storage is busy with something else: the card shows the last choice at once, and both are written later, in order.</summary>
    [Fact]
    public void TwoQuickChoices_WhileTheStorageIsBusy_AreBothSaved_TheLastOneLast() => HiddenDesktop.Run(async () =>
    {
        await using AutomationFixture f = await CreateAsync();
        var hook = (HookElementViewModel)await NewAsync(f, CanvasItemType.Hook, new HookElementCore(new HookElementData { Action = HookAction.Notify }).Save(), 300);
        string? before = await f.TextAsync(hook.Model);
        var isFree = new TaskCompletionSource();
        Task busy = CardWrites.OneByOneAsync(f.Items, () => isFree.Task);
        _ = ChooseAsync(hook.Sentence[^1].Choices!, "hook.if.monday");
        await ChooseAsync(hook.Sentence[^1].Choices!, "hook.if.sunday");
        Assert.Equal("from Sunday to Thursday", hook.Sentence[^1].Text);
        Assert.Equal(before, await f.TextAsync(hook.Model)); // still waiting, not lost
        isFree.SetResult();
        await busy;
        await SavedAsync(f);
        Assert.Equal(HookCheck.SundayToThursday, HookElementCore.Load(await f.TextAsync(hook.Model)).Data.Check);
        Assert.Equal(hook.Model.TextContent, await f.TextAsync(hook.Model));
        Dispose([hook]);
    });

    [Fact]
    public void AGuest_CanNeitherSwitchOnNorAnswer() => HiddenDesktop.Run(async () =>
    {
        await using AutomationFixture f = await CreateAsync();
        typeof(BoardViewModel).GetMethod("ShowAsGuest", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(f.Pads.Board, [new Func<ActionDescriptor, bool>(_ => true)]);
        var hook = (HookElementViewModel)await NewAsync(f, CanvasItemType.Hook, new HookElementCore(new HookElementData { Action = HookAction.Run }).Save(), 300);
        Assert.False(hook.CanSwitch);
        Assert.False(hook.ToggleSwitchCommand.CanExecute(null));
        await f.Engine.SwitchOnAsync(hook.Model); // even if it were on for the owner of this computer
        await HiddenDesktop.SettleAsync();
        Assert.False(hook.IsOn);
        Assert.False(hook.IsAsking);
        hook.AllowCommand.Execute(null);
        await ChooseAsync(hook.FirstChoices, "hook.do.notify");
        await HiddenDesktop.SettleAsync();
        Assert.Equal(hook.Model.TextContent, await f.TextAsync(hook.Model));
        Dispose([hook]);
    });

    [Fact]
    [RunsAlone]
    public void AStormOfEvents_DoesNotHoldUpTheWindow() => HiddenDesktop.Run(async () =>
    {
        await using AutomationFixture f = await CreateAsync();
        List<CanvasItem> events = [];
        for (int i = 0; i < 100; i++)
        {
            events.Add(await f.AddEventAsync(EventKind.TimerEnds));
        }

        List<CanvasItemViewModel> cards = [];
        var panel = new WrapPanel { Width = 1600 };
        foreach (CanvasItem item in events)
        {
            await f.Engine.SwitchOnAsync(item);
            cards.Add(await OpenAsync(f, item, 300, 112));
            panel.Children.Add(ElementScreen.Host(new ElementChrome { DataContext = cards[^1], Width = 300, Height = 112 }));
        }

        var window = new Window { Resources = ElementScreen.LoadResources("Light"), Content = panel, Width = 1600, Height = 1000 };
        window.Show();
        await HiddenDesktop.SettleAsync();
        TimeSpan longest = await UiPause.LongestAsync(async () =>
        {
            for (int i = 0; i < 50; i++)
            {
                Ring(f, $"Timer {i}");
                await Task.Delay(20);
            }

            await Eventually(() => cards.All(c => ((EventElementViewModel)c).Last?.Text == "“Timer 49” ended"));
        });
        TimeSpan adding = await UiPause.LongestAsync(async () =>
        {
            for (int i = 0; i < 50; i++)
            {
                await Task.Run(() => f.AddAsync(CanvasItemType.Text, $"Card {i}", "x"));
            }

            await Task.Delay(2000);
        });
        output.WriteLine($"100 Event cards on the screen, 50 events each: longest pause {longest.TotalMilliseconds:F0} ms; 50 new cards beside them: {adding.TotalMilliseconds:F0} ms");
        window.Close();
        Dispose(cards);
        Assert.True(longest < UiPause.Allowed, $"{longest.TotalMilliseconds:F0} ms");
    });

    private static async Task<AutomationFixture> CreateAsync()
    {
        AutomationFixture f = await AutomationFixture.CreateAsync(uiBus: new WindowBus(Dispatcher.CurrentDispatcher));
        f.Pads.Board.AttachHistory(null, f.History);
        return f;
    }

    private static void Ring(AutomationFixture f, string title) =>
        f.Time.Alert(new ScheduledAlert(Guid.NewGuid(), f.Pad.Id, CanvasItemType.Timer, title, "Time is up", f.Clock.UtcNow, false, false, "{}"));

    private static async Task<CanvasItemViewModel> NewAsync(AutomationFixture f, CanvasItemType type, string? text, double width)
    {
        ElementDefinition definition = ElementRegistry.Default.Get(type);
        CanvasItemViewModel card = (await f.Pads.Board.CreateElementAtAsync(type, 0, 0, title: definition.NewTitle, textContent: text ?? definition.LoadCore(null)!.Save(), size: new Size(width, definition.DefaultSize.Height)))!;
        await HiddenDesktop.SettleAsync();
        return card;
    }

    /// <summary>The card as the open pad shows it.</summary>
    private static async Task<CanvasItemViewModel> OpenAsync(AutomationFixture f, CanvasItem item, double width, double height, string? title = null)
    {
        CanvasItemViewModel? card = null;
        await Eventually(() => (card = f.Pads.Board.Items.FirstOrDefault(i => i.Id == item.Id)) is not null);
        card!.UpdateSizeFromResize(width, height, f.Clock.UtcNow);
        card.Title = title ?? card.Title;
        await HiddenDesktop.SettleAsync();
        await Task.Delay(50);
        return card;
    }

    private static async Task ChooseAsync(IEnumerable<ActionDescriptor> choices, string id)
    {
        ActionDescriptor choice = All(choices).Single(c => c.Id == id);
        choice.Command!.Execute(choice.CommandParameter);
        await HiddenDesktop.SettleAsync();

        static IEnumerable<ActionDescriptor> All(IEnumerable<ActionDescriptor> some) => some.SelectMany(c => All(c.Children).Prepend(c));
    }

    /// <summary>Every save that was asked for before this is done: changes of cards wait for each other in order.</summary>
    private static Task SavedAsync(AutomationFixture f) => CardWrites.OneByOneAsync(f.Items, () => Task.CompletedTask);

    private static Task Eventually(Func<bool> isSo) => TestDoubles.Eventually.TrueAsync(isSo);

    private static void Dispose(IEnumerable<CanvasItemViewModel> cards)
    {
        foreach (CanvasItemViewModel card in cards)
        {
            card.Dispose();
        }
    }
}

/// <summary>Hands work to the thread of the window, as the app does.</summary>
internal sealed class WindowBus(Dispatcher window) : IUiDeliveryBus
{
    private readonly InlineUiDeliveryBus _rest = new();

    public void Post<TMessage>(TMessage message)
        where TMessage : class => _rest.Post(message);

    public Task DeliverAsync<TMessage>(TMessage message, CancellationToken ct = default)
        where TMessage : class => _rest.DeliverAsync(message, ct);

    public Task RunOnUiAsync(Action uiAction, CancellationToken ct = default) => window.InvokeAsync(uiAction, DispatcherPriority.Normal, ct).Task;

    public IDisposable Subscribe<TMessage>(Action<TMessage> handler)
        where TMessage : class => _rest.Subscribe(handler);
}

/// <summary>Cards side by side as the pad draws them, saved when MASWADDA_TEST_PICTURES names a folder.</summary>
internal static class SmallPicture
{
    public static async Task<Border> DrawAsync(string name, string theme, params CanvasItemViewModel[] cards)
    {
        ResourceDictionary resources = ElementScreen.LoadResources(theme);
        var row = new WrapPanel();
        foreach (CanvasItemViewModel card in cards)
        {
            row.Children.Add(new Border { Child = ElementScreen.Host(new ElementChrome { DataContext = card, Width = card.Width, Height = card.Height }), Margin = new Thickness(14) });
        }

        var stage = new Border { Child = row, Resources = resources, Background = (Brush)resources["CanvasBackgroundBrush"] };
        double width = cards.Sum(c => c.Width + 28);
        stage.Measure(new Size(width, double.PositiveInfinity));
        await ElementScreen.ShowAsync(stage, new Size(width, stage.DesiredSize.Height));
        await HiddenDesktop.SettleAsync();
        CardPictures.Save(stage, $"{name}-{theme}", scale: 1.5);
        return stage;
    }

    public static IEnumerable<T> In<T>(DependencyObject root)
        where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is T match)
            {
                yield return match;
            }

            foreach (T inner in In<T>(child))
            {
                yield return inner;
            }
        }
    }
}
