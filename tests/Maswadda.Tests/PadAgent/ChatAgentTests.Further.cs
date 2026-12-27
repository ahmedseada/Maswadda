using System.Windows;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Elements;
using Maswadda.Application.Models;
using Maswadda.Application.PadAgent;
using Maswadda.Application.Ports;
using Maswadda.Application.Proposals;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Tests.Elements;
using Maswadda.Tests.TestDoubles;
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.PadAgent;

/// <summary>The 12 actions beyond the cards of the pad, on a real pad.</summary>
public sealed partial class ChatAgentTests(ITestOutputHelper output)
{
    [Fact]
    public void TheAgentSeesThePads_TheLookAndTheClock_AndNoPrivateCard() => OnPad(async () =>
    {
        foreach (CanvasItemType type in Enum.GetValues<CanvasItemType>().Where(PrivateCards.Has))
        {
            await AddAsync("Private " + type, type, null);
        }

        await _h.Main.OpenPadAsync(_other.Id);
        await _h.Main.OpenPadAsync(_pad.Id);
        Card.ToggleAgentCommand.Execute(null);
        await AskAsync("Hi", async desk =>
        {
            AgentPad pad = await desk.ReadAsync(default);
            Assert.Equal(["Plan", "Shop"], pad.Cards.Select(c => c.Title).Order());
            Assert.Equal((_pad.Id, "Pad"), (pad.Id, pad.Title));
            Assert.Equal(["Other", "Pad"], pad.Pads.Select(p => p.Title).Order());
            Assert.Equal(_h.Main.SelectedTheme.ToString().ToLowerInvariant(), pad.Theme);
            Assert.Equal(TimeZoneInfo.ConvertTime(_h.Clock.UtcNow, TimeZoneInfo.Local).DateTime, pad.Now);
        });
    });

    [Fact]
    public void TextsFoldsTimersRemindersAndEvents_AreOneUndoStep() => OnPad(async () =>
    {
        Card.ToggleAgentCommand.Execute(null);
        ReadMoment when = new(new DateTime(2030, 1, 14, 15, 30, 0), true, ReminderRepeat.Weekly);
        Task asked = AskAsync("All of it", async desk =>
        {
            AgentCard plan = Find(await desk.ReadAsync(default), "Plan");
            Assert.True(await MakeAsync(desk, p => new AgentChange(AgentAction.Write, p, New(p, AgentText.Note, "Mail", "Dear Sara"), [])));
            Assert.True(await MakeAsync(desk, p => new AgentChange(AgentAction.Translate, p, p.With(plan with { Text = "واحد" }), []) { Source = plan }));
            Assert.True(await MakeAsync(desk, p =>
            {
                AgentPad after = New(p, AgentText.Note, "Summary: Shop", "Milk");
                AgentCard shop = Find(p, "Shop");
                return new AgentChange(AgentAction.Summarize, p, after with { Links = after.Links.Add((shop.Id, after.Cards[^1].Id)) }, []) { Source = shop };
            }));
            Assert.True(await MakeAsync(desk, p => new AgentChange(AgentAction.Timer, p, New(p, AgentTimes.Timer, "Timer", "x"), []) { Length = TimeSpan.FromMinutes(25) }));
            Assert.True(await MakeAsync(desk, p => new AgentChange(AgentAction.Reminder, p, New(p, AgentTimes.Reminder, "Bank", "x"), []) { Name = "Call the bank", When = when }));
            Assert.True(await MakeAsync(desk, p => new AgentChange(AgentAction.Event, p, New(p, AgentTimes.Calendar, "Calendar", "x"), []) { Name = "Dentist", When = when with { Repeat = ReminderRepeat.None } }));
            Assert.True(await MakeAsync(desk, p => // the calendar is there now: the second event goes into it
                new AgentChange(AgentAction.Event, p, p, []) { Name = "Lunch", When = when with { HasTime = false }, Source = Find(p, "Calendar") }));
            Assert.True(await MakeAsync(desk, p => Folded(p, "Shop", true)));
        });
        await QuestionAsync("Add the text");
        Card.AcceptAllCommand.Execute(null);
        await asked;

        Assert.All(Card.Turns[0].Steps, s => Assert.True(s.IsMade, s.Line));
        Assert.StartsWith("8 changes", Card.Turns[0].StepsLabel, StringComparison.Ordinal);
        Assert.Equal(("Dear Sara", "واحد", FlowDirection.RightToLeft), (Item("Mail").TextContent, Item("Plan").TextContent, Item("Plan").Direction));
        Assert.Contains(_h.Board.Connections, c => c.Source.Title == "Shop" && c.Target.Title == "Summary: Shop");
        Assert.True((await _h.Items.GetByIdAsync(Item("Shop").Id))!.IsCollapsed);
        TimerElementCore timer = TimerElementCore.Load(Item("Timer").Model.TextContent, _h.Clock);
        Assert.True(timer.IsRunning);
        ReminderElementData reminder = ReminderElementCore.Load(Item("Bank").Model.TextContent, _h.Clock).Data;
        Assert.Equal(("Call the bank", when.Value, ReminderRepeat.Weekly), (reminder.Text, TimeZoneInfo.ConvertTime(reminder.DueAtUtc, TimeZoneInfo.Local).DateTime, reminder.Repeat));
        Assert.Equal(["Dentist", "Lunch"], CalendarElementCore.Load(Item("Calendar").Model.TextContent).Events.Select(e => e.Title).Order());

        await _h.Board.UndoAsync();
        Assert.Equal(["Hidden", "Plan", "Shop"], _h.Board.Items.Where(i => i.Id != _id).Select(i => i.Title).Order());
        Assert.Equal(("One\nTwo\nThree", false), (Item("Plan").TextContent, Item("Shop").IsCollapsed));
    });

    [Fact]
    public void ThePadIsNamed_TheLookChanges_APadIsMade_AndOpensOnlyAfterTheAnswer() => OnPad(async () =>
    {
        Card.ToggleAgentCommand.Execute(null);
        ChatElementViewModel card = Card;
        AppTheme before = _h.Main.SelectedTheme, after = before == AppTheme.Dracula ? AppTheme.Dark : AppTheme.Dracula;
        Task asked = AskAsync("All", async desk =>
        {
            Assert.True(await MakeAsync(desk, p => Folded(p, "Plan", true)));
            Assert.True(await MakeAsync(desk, p => new AgentChange(AgentAction.RenamePad, p, p, []) { Name = "Plans" }));
            Assert.True(await MakeAsync(desk, p => new AgentChange(AgentAction.Theme, p, p, []) { Name = after.ToString().ToLowerInvariant() }));
            Assert.Equal("Plans", (await desk.ReadAsync(default)).Title);
            Assert.True(await MakeAsync(desk, p => new AgentChange(AgentAction.CreatePad, p, p, []) { Name = "Fresh" }));
            Assert.False(await MakeAsync(desk, p => Folded(p, "Plan", false))); // it was meant for the other pad
        }, wait: false);

        Assert.False((await QuestionAsync("Fold")).AlwaysAsk);
        Card.AcceptAllCommand.Execute(null);
        Assert.True((await QuestionAsync("Rename")).AlwaysAsk); // Ctrl+Z does not take it back
        card.AcceptCommand.Execute(null);
        AgentQuestion look = await QuestionAsync("Change the look");
        Assert.True(look.AlwaysAsk);
        Assert.Contains("Alt+T", look.Note, StringComparison.Ordinal);
        card.AcceptAllCommand.Execute(null); // not offered, and it does nothing
        Assert.Same(look, card.Agent!.Question);
        card.AcceptCommand.Execute(null);
        Assert.True((await QuestionAsync("Create the pad")).AlwaysAsk);
        Assert.Equal(_pad.Id, _h.Board.ActiveBoard!.Id);
        card.AcceptCommand.Execute(null);
        await asked;

        await UntilAsync(() => Task.FromResult(_h.Board.ActiveBoard?.Title == "Fresh" && _h.Board.BoardTitle == "Fresh"));
        Assert.Equal(after, _h.Main.SelectedTheme);
        Assert.Equal("Plans", (await _h.ReloadAsync(_pad.Id)).Title);
        ChatTurnData turn = ChatElementCore.Load((await _h.Items.GetByIdAsync(_id))!.TextContent).Data.Turns[0];
        Assert.Equal(("Done.", 5), (turn.Answer, turn.Steps.Count));
        Assert.Contains("another pad", turn.Steps[4].Outcome, StringComparison.Ordinal);
        Assert.All(turn.Steps.Skip(1).Take(3), s => Assert.NotNull(s.Back));
    });

    [Fact]
    public void APictureIsSavedOnlyWhereTheUserSays_AndAFailureIsTold() => OnPad(async () =>
    {
        Card.ToggleAgentCommand.Execute(null);
        var answers = new Queue<Func<string?>>([() => null, () => "Pad.png", () => throw new IOException("The disk is full.")]);
        _h.Main.SavePicture = () => Task.FromResult(answers.Dequeue()());
        Task asked = AskAsync("Save", async desk =>
        {
            foreach (bool saved in new[] { false, true, false })
            {
                Assert.Equal(saved, await MakeAsync(desk, p => new AgentChange(AgentAction.Export, p, p, [])));
            }
        });
        for (int i = 0; i < 3; i++)
        {
            await UntilAsync(() => Task.FromResult(Card.Agent?.Question is not null && Card.Agent.Steps.Count == i));
            Assert.Equal((true, "Choose the place…"), (Card.Agent!.Question!.AlwaysAsk, Card.Agent.Question.AcceptLabel));
            Card.AcceptCommand.Execute(null);
        }

        await asked;
        Assert.Equal([false, true, false], Card.Turns[0].Steps.Select(s => s.IsMade));
        Assert.Contains("Pad.png", Card.Turns[0].Steps[1].Line, StringComparison.Ordinal);
        Assert.Contains("disk is full", Card.Turns[0].Steps[2].Line, StringComparison.Ordinal);
    });

    [Fact]
    public void WhenTheUserStops_ThePadThatWasAccepted_IsNotOpened() => OnPad(async () =>
    {
        Card.ToggleAgentCommand.Execute(null);
        Task asked = AskAsync("Open", async desk =>
        {
            Assert.True(await MakeAsync(desk, p => new AgentChange(AgentAction.OpenPad, p, p, []) { Pad = p.Pads.Single(o => o.Id == _other.Id) }));
            await MakeAsync(desk, p => new AgentChange(AgentAction.Theme, p, p, []) { Name = "dracula" });
        });
        await QuestionAsync("Open the pad");
        Card.AcceptCommand.Execute(null);
        await QuestionAsync("Change the look");
        Card.StopCommand.Execute(null);
        await asked;
        await Task.Delay(200);
        Assert.Equal(_pad.Id, _h.Board.ActiveBoard!.Id);
    });

    [Fact]
    public void ACardFoundOnAnotherPad_IsNamed_AndItsLinkOpensThatPad() => OnPad(async () =>
    {
        CanvasItem tiles = CanvasItem.Create(_other.Id, CanvasItemType.Text, "Tiles", CanvasRect.Create(0, 0, 300, 200), StorageMode.Inline, _h.Clock.UtcNow, textContent: "340");
        await _h.Items.SaveAsync(tiles);
        Card.ToggleAgentCommand.Execute(null);
        _agent.Elsewhere = [new AgentFound(new AgentPadName(_other.Id, "Other"), tiles.Id, "Tiles")];
        await AskAsync("Where?", _ => Task.CompletedTask);

        ChatElsewhereData link = Assert.Single(Card.Turns[0].Elsewhere);
        Assert.Equal(("Tiles", "Other"), (link.Title, link.Pad));
        Card.OpenElsewhereCommand.Execute(link);
        await UntilAsync(() => Task.FromResult(_h.Board.ActiveBoard?.Id == _other.Id && _h.Board.Items.Any(i => i.Id == tiles.Id)));
    });

    /// <summary>The question for every kind of action, as the card shows it. Saved when MASWADDA_TEST_PICTURES names a folder.</summary>
    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public void EveryQuestion_SaysWhatHappens(string theme) => HiddenDesktop.Run(async () =>
    {
        await OpenAsync();
        Card.ToggleAgentCommand.Execute(null);
        Card.Model.Resize(420, 470, _h.Clock.UtcNow);
        Card.RefreshFromModel();
        ReadMoment when = new(new DateTime(2030, 1, 14, 17, 0, 0), true, ReminderRepeat.Daily);
        const string mail = "Dear Sara,\nthe online shop opens on 4 March. Could you send me the announcement by Friday?\nThank you!\n[your name]";
        const string invitation = "أصدقائي الأعزاء،\nيسعدني أن أدعوكم إلى حفل افتتاح المتجر يوم 4 مارس.\nبانتظاركم!";
        (string Name, Func<AgentPad, AgentChange> Make, string Says)[] all =
        [
            ("write", p => new(AgentAction.Write, p, New(p, AgentText.Note, "a mail to Sara", mail), []), "model of the chat"),
            ("write-ar", p => new(AgentAction.Write, p, New(p, AgentText.Note, "دعوة إلى حفل الافتتاح", invitation), []), "model of the chat"),
            ("translate-ar", p => new(AgentAction.Translate, p, p.With(Find(p, "Plan") with { Text = "واحد\nاثنان\nثلاثة" }), []) { Source = Find(p, "Plan") }, "takes the place"),
            ("summarize", p => new(AgentAction.Summarize, p, New(p, AgentText.Note, "Summary: Plan", "Three steps, one after the other."), []) { Source = Find(p, "Plan") }, "stays as it is"),
            ("explain", p => new(AgentAction.Explain, p, New(p, AgentText.Note, "Simply: Plan", "Do one thing, then the next."), []) { Source = Find(p, "Plan") }, "stays as it is"),
            ("create-ar", p => new(AgentAction.CreatePad, p, p, []) { Name = "نادي القراءة", Warning = "There is a pad with this name already. This makes a second one." }, "opens when"),
            ("open", p => new(AgentAction.OpenPad, p, p, []) { Pad = new AgentPadName(_other.Id, "Kitchen renovation") }, "opens when"),
            ("rename", p => new(AgentAction.RenamePad, p, p, []) { Name = "Spring plans" }, "sidebar"),
            ("timer", p => new(AgentAction.Timer, p, New(p, AgentTimes.Timer, "Timer", "x"), []) { Length = TimeSpan.FromMinutes(90) }, "when you accept"),
            ("reminder", p => new(AgentAction.Reminder, p, New(p, AgentTimes.Reminder, "Call", "x"), []) { Name = "Call the bank", When = when }, "beside this chat"),
            ("reminder-ar", p => new(AgentAction.Reminder, p, New(p, AgentTimes.Reminder, "الدواء", "x"), []) { Name = "أخذ الدواء", When = new(when.Value.Date.AddHours(9), false, ReminderRepeat.Daily) }, "no hour"),
            ("event", p => new(AgentAction.Event, p, New(p, AgentTimes.Calendar, "Calendar", "x"), []) { Name = "Dentist", When = when with { Repeat = ReminderRepeat.None } }, "one hour"),
            ("fold", p => Folded(p, "Plan", true), "Nothing is lost"),
            ("theme", p => new(AgentAction.Theme, p, p, []) { Name = p.Theme == "dracula" ? "dark" : "dracula" }, "Alt+T"),
            ("export", p => new(AgentAction.Export, p, p, []), "replaced only if")
        ];
        Task asked = AskAsync("Do all of it", async desk =>
        {
            foreach ((_, Func<AgentPad, AgentChange> make, _) in all)
            {
                await desk.AskAsync(make(await desk.ReadAsync(default)), ((FakeAgent.Desk)desk).Token);
            }
        });
        foreach ((string name, _, string says) in all)
        {
            int before = Array.FindIndex(all, a => a.Name == name);
            await UntilAsync(() => Task.FromResult(Card.Agent?.Question is not null && Card.Agent.Steps.Count == before));
            Assert.Contains(says, Card.Agent!.Question!.Note, StringComparison.Ordinal);
            await SmallCard.DrawAsync(name, theme, Card);
            Card.SkipCommand.Execute(null);
        }

        await asked;
        await SmallCard.DrawAsync("after", theme, Card);
        await _h.DisposeAsync();
    });

    /// <summary>200 long cards, 60 pads and a long text: asking and making each change does not hold up the window.</summary>
    [Fact, RunsAlone]
    public void OnABigPad_TheWindowGoesOn() => HiddenDesktop.Run(async () =>
    {
        await OpenAsync();
        string text = string.Join('\n', Enumerable.Range(1, 40).Select(i => $"Line {i} of a long text with a few more words in it."));
        await _h.Items.SaveBatchAsync([.. Enumerable.Range(0, 200).Select(i =>
            CanvasItem.Create(_pad.Id, CanvasItemType.Text, $"Card {i}", CanvasRect.Create(i % 20 * 320, 400 + (i / 20 * 220), 300, 200), StorageMode.Inline, _h.Clock.UtcNow, textContent: text))]);
        for (int i = 0; i < 60; i++)
        {
            await _h.CreatePadAsync($"Pad {i}");
        }

        await _h.Main.OpenPadAsync(_other.Id);
        await _h.Main.OpenPadAsync(_pad.Id);
        Card.ToggleAgentCommand.Execute(null);
        ChatElementViewModel card = Card;
        (Window window, _) = await SmallCard.ShowAsync(card);
        _h.Main.SavePicture = () => Task.FromResult<string?>("Pad.png");
        ReadMoment when = new(new DateTime(2030, 1, 14, 15, 30, 0), true, ReminderRepeat.None);
        (string Name, Func<AgentPad, AgentChange> Make)[] all =
        [
            ("first question", p => new(AgentAction.Timer, p, New(p, AgentTimes.Timer, "Timer", "x"), []) { Length = TimeSpan.FromMinutes(1) }),
            ("write", p => new(AgentAction.Write, p, New(p, AgentText.Note, "Mail", text), [])),
            ("translate", p => new(AgentAction.Translate, p, p.With(Find(p, "Card 7") with { Text = text.Replace("Line", "سطر", StringComparison.Ordinal) }), []) { Source = Find(p, "Card 7") }),
            ("fold 10", p =>
            {
                AgentCard[] some = [.. p.Cards.Where(c => c.Title.StartsWith("Card 1", StringComparison.Ordinal)).Take(10).Select(c => c with { Folded = true })];
                return new(AgentAction.Fold, p, some.Aggregate(p, (pad, c) => pad.With(c)), some);
            }),
            ("timer", p => new(AgentAction.Timer, p, New(p, AgentTimes.Timer, "Timer", "x"), []) { Length = TimeSpan.FromMinutes(25) }),
            ("reminder", p => new(AgentAction.Reminder, p, New(p, AgentTimes.Reminder, "Bank", "x"), []) { Name = "Bank", When = when }),
            ("event", p => new(AgentAction.Event, p, New(p, AgentTimes.Calendar, "Calendar", "x"), []) { Name = "Dentist", When = when }),
            ("rename", p => new(AgentAction.RenamePad, p, p, []) { Name = "Plans" }),
            ("theme", p => new(AgentAction.Theme, p, p, []) { Name = p.Theme == "dracula" ? "dark" : "dracula" }),
            ("export question", p => new(AgentAction.Export, p, p, [])),
            ("create", p => new(AgentAction.CreatePad, p, p, []) { Name = "Fresh" })
        ];
        var pauses = new List<(string Name, double Ms)>();
        TimeSpan look = await UiPause.LongestAsync(async () =>
        {
            _h.Main.SelectedTheme = _h.Main.SelectedTheme == AppTheme.Dark ? AppTheme.Light : AppTheme.Dark;
            await Task.Delay(300);
        });
        TimeSpan first = await UiPause.LongestAsync(() => AskAsync("Hi", _ => Task.CompletedTask));
        TimeSpan second = await UiPause.LongestAsync(() => AskAsync("Hi", _ => Task.CompletedTask));
        Task asked = AskAsync("Do all of it", async desk =>
        {
            foreach ((string name, Func<AgentPad, AgentChange> make) in all)
            {
                Assert.True(await MakeAsync(desk, make), name);
            }
        }, wait: false);
        for (int i = 0; i < all.Length; i++)
        {
            int step = i;
            TimeSpan pause = await UiPause.LongestAsync(async () =>
            {
                await UntilAsync(() => Task.FromResult(card.Agent?.Question is not null && card.Agent.Steps.Count == step));
                await HiddenDesktop.SettleAsync();
                card.AcceptCommand.Execute(null);
                await UntilAsync(() => Task.FromResult(card.Agent is null || card.Agent.Steps.Count == step + 1));
                await HiddenDesktop.SettleAsync();
            });
            pauses.Add((all[i].Name, pause.TotalMilliseconds));
        }

        await asked;
        output.WriteLine("longest pause: " + string.Join(", ", pauses.Select(p => $"{p.Name} {p.Ms:F0} ms")));
        Assert.All(pauses, p => Assert.True(p.Ms < UiPause.Allowed.TotalMilliseconds, $"{p.Name}: {p.Ms} ms"));
        await UntilAsync(() => Task.FromResult(_h.Board.ActiveBoard?.Title == "Fresh"));
        TimeSpan back = await UiPause.LongestAsync(() => _h.Main.OpenPadAsync(_pad.Id));
        TimeSpan byHand = await UiPause.LongestAsync(() => _h.Main.OpenPadAsync(_other.Id));
        TimeSpan creating = await UiPause.LongestAsync(() => ((IAgentShell)_h.Main).CreatePadAsync("Alone"));
        output.WriteLine($"first answer without a change {first.TotalMilliseconds:F0} ms, the next {second.TotalMilliseconds:F0} ms; by hand: the look for the first time {look.TotalMilliseconds:F0} ms, opening the big pad {back.TotalMilliseconds:F0} ms, leaving it {byHand.TotalMilliseconds:F0} ms, making a pad {creating.TotalMilliseconds:F0} ms");
        window.Close();
        await _h.DisposeAsync();
    });

    private static AgentPad New(AgentPad pad, string type, string title, string text) =>
        pad with { Cards = pad.Cards.Add(new AgentCard(Guid.NewGuid(), pad.Next, type, title, text, 0, 0, 0, 0)), Next = pad.Next + 1 };

    private static AgentChange Folded(AgentPad pad, string title, bool folded)
    {
        AgentPad after = pad.With(Find(pad, title) with { Folded = folded });
        return new AgentChange(AgentAction.Fold, pad, after, [Find(after, title)]);
    }

    private static async Task<bool> MakeAsync(IPadAgentDesk desk, Func<AgentPad, AgentChange> make)
    {
        CancellationToken ct = ((FakeAgent.Desk)desk).Token;
        AgentChange change = make(await desk.ReadAsync(ct));
        return await desk.AskAsync(change, ct) && await desk.ApplyAsync(change, ct) is null;
    }
}
