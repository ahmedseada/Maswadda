using System.Text.Json.Nodes;
using Maswadda.App.Elements;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Elements;
using Maswadda.Application.Sharing;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Infrastructure.Sharing;
using Maswadda.Tests.Elements;
using Microsoft.Extensions.DependencyInjection;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.Sharing;

/// <summary>Guests who may edit, over real TLS and SQLite: what they can do, and what the owner's side does not let them do.</summary>
public sealed class PadShareEditTests
{
    private const string Hidden = "HELDBACK";

    [Fact]
    public async Task WithControl_AGuestAddsChangesConnectsAndDeletes_AndOtherGuestsSeeIt()
    {
        CanvasItem first = null!;
        await using ShareFixture owner = await ShareFixture.CreateAsync(before: async f => first = await f.AddAsync("First", text: "one"));
        Visitor sara = await owner.EnterWithControlAsync();
        Visitor ali = await owner.EnterAsync("Ali");
        var edits = new List<GuestEdit>();
        owner.Share.GuestEdited += edits.Add;

        SharedCard note = NewNote("Mine", "سلام");
        var line = new SharedLine { Id = Guid.NewGuid(), From = first.Id, To = note.Id, Label = "to" };
        Assert.Null(await sara.EditAsync([note], [line]));
        CanvasItem stored = (await owner.Items.GetByIdAsync(note.Id))!;
        Assert.Equal((owner.Pad.Id, "Mine", "سلام", StorageMode.Inline, null), (stored.BoardId, stored.Title, stored.TextContent, stored.StorageMode, stored.FilePath));
        await ShareFixture.Until(() => ali.Cards.ContainsKey(note.Id) && ali.Lines.ContainsKey(line.Id), "another guest does not see it");

        Assert.Null(await sara.EditAsync([sara.Visit.Card(first.Id)! with { X = 500, W = 444, Bold = true, Text = "two", Task = true, Reactions = [new SharedReaction("👍", 1)] }]));
        stored = (await owner.Items.GetByIdAsync(first.Id))!;
        Assert.Equal((500, 444, true, "two", true), (stored.Bounds.X, stored.Bounds.Width, stored.IsBold, stored.TextContent, stored.IsTask));
        Assert.Equal("👍", Assert.Single(CardMetadata.Parse(stored.Metadata).Reactions).Emoji);

        Assert.Null(await sara.EditAsync(drops: [note.Id]));
        Assert.Null(await owner.Items.GetByIdAsync(note.Id));
        Assert.Empty(await owner.Lines.GetByBoardIdAsync(owner.Pad.Id));
        Assert.Equal(3, edits.Count);
        Assert.All(edits, e => Assert.Equal("Sara", e.Name));

        // The guest did it, not the owner: nothing of it is in the owner's Undo.
        Assert.False(owner.Services.GetRequiredService<ICanvasChangeHistory>().CanUndo);
        Assert.Equal("Release plan", (await owner.Boards.GetByIdAsync(owner.Pad.Id))!.Title);
    }

    [Fact]
    public async Task ControlIsAskedForAllowedAndTaken_WithEffectAtOnce()
    {
        CanvasItem card = null!;
        await using ShareFixture owner = await ShareFixture.CreateAsync(before: async f => card = await f.AddAsync("First", text: "one"));
        Visitor sara = await owner.EnterAsync();
        SharePerson Sara() => owner.Share.People.Single(p => p.Name == "Sara");
        Assert.Equal((ShareRight.Preview, false), (Sara().Right, sara.Visit.Edit([NewNote("x", "y")], [], [])));

        await sara.Visit.AskForControlAsync();
        await ShareFixture.Until(() => Sara().AsksControl && sara.Visit.HasAsked, "the owner was not asked");
        owner.Share.SetRight(Sara().Id, ShareRight.Preview);
        await ShareFixture.Until(() => !sara.Visit.HasAsked, "the no did not arrive");
        await sara.Visit.AskForControlAsync();
        await Task.Delay(100);
        Assert.False(Sara().AsksControl); // not again right after a no

        owner.Share.SetRight(Sara().Id, ShareRight.Control);
        await ShareFixture.Until(() => sara.Visit.MayEdit, "the right did not arrive");
        await sara.Visit.TypeInAsync(card.Id);
        await ShareFixture.Until(() => owner.Share.Locks.Count == 1, "no lock");
        owner.Share.SetRight(Sara().Id, ShareRight.Preview);
        Assert.Empty(owner.Share.Locks);

        // The guest's program may not know yet, or not care.
        sara.Visit.Edit([sara.Visit.Card(card.Id)! with { Title = "Taken" }], [], []);
        await Task.Delay(150);
        Assert.Equal("First", (await owner.Items.GetByIdAsync(card.Id))!.Title);
        Assert.Equal("First", sara.Cards[card.Id].Title);

        owner.Share.NewPeopleGet = ShareRight.Control;
        Visitor ali = await owner.EnterAsync("Ali");
        await ShareFixture.Until(() => ali.Visit.MayEdit, "the right of new people was not given");
        Assert.Equal(ShareRight.Preview, Sara().Right);
    }

    [Fact]
    public async Task AnEditOnAnOldVersion_IsRefused_AndTheGuestHasTheCurrentCard()
    {
        CanvasItem card = null!;
        await using ShareFixture owner = await ShareFixture.CreateAsync(before: async f => card = await f.AddAsync("First", text: "one"));
        Visitor sara = await owner.EnterWithControlAsync();
        await sara.Visit.TypeInAsync(card.Id);
        await owner.Items.SaveAsync(CanvasItem.Rehydrate(
            card.Id, card.BoardId, card.ItemType, card.Title, "the owner's", card.StorageMode, null, null, null, null, null, card.Bounds, 0, null, card.CreatedAt, card.CreatedAt));
        await ShareFixture.Until(() => sara.Cards[card.Id].Text == "the owner's", "the change did not arrive");

        Assert.Equal(ShareRefusal.Changed, await sara.EditAsync([sara.Visit.Card(card.Id)! with { Text = "one and more" }]));
        Assert.Equal(("one and more", "First"), (sara.Refused.Single().Text, sara.Refused.Single().Title));
        Assert.Equal("the owner's", sara.Cards[card.Id].Text);
        Assert.Equal("the owner's", (await owner.Items.GetByIdAsync(card.Id))!.TextContent);

        await sara.Visit.TypeInAsync(null);
        Assert.Null(await sara.EditAsync([sara.Visit.Card(card.Id)! with { Text = "again" }]));

        await owner.Items.DeleteBatchAsync([card.Id]);
        SharedCard old = sara.Visit.Card(card.Id)!;
        await ShareFixture.Until(() => sara.Cards.Count == 0, "the deletion did not arrive");
        await using IShareChannel wire = await RawEditorAsync(owner);
        Assert.Equal(ShareRefusal.Gone, await AnswerAsync(wire, 1, new ShareMessage { Cards = [old with { Text = "late" }] }));
    }

    [Fact]
    public async Task ACardSomebodyTypesIn_IsLockedForTheOthers_UntilTheyLeaveGoOrFallSilent()
    {
        CanvasItem card = null!, other = null!;
        var time = new TimeByHand();
        await using ShareFixture owner = await ShareFixture.CreateAsync(ShareFixture.Quick with { Time = time }, async f =>
        {
            card = await f.AddAsync("First", text: "one");
            other = await f.AddAsync("Other");
        });
        Visitor sara = await owner.EnterWithControlAsync();
        Visitor ali = await owner.EnterWithControlAsync("Ali");
        SharedCard Changed() => ali.Visit.Card(card.Id)! with { X = ali.Visit.Card(card.Id)!.X + 10 };

        await sara.Visit.TypeInAsync(card.Id);
        await ShareFixture.Until(() => ali.Visit.Locks.GetValueOrDefault(card.Id) == "Sara", "the lock is not shown");
        Assert.Equal("Sara", owner.Share.Locks[card.Id]);
        Assert.Empty(sara.Visit.Locks);
        Assert.False(owner.Share.HoldForOwner(card.Id));
        Assert.Equal(ShareRefusal.Locked, await ali.EditAsync([Changed()]));
        Assert.Equal(ShareRefusal.Locked, await ali.EditAsync(drops: [card.Id]));
        Assert.Null(await sara.EditAsync([sara.Visit.Card(card.Id)! with { Text = "typed" }]));

        // Another card ends the first lock; then nothing is said for a while.
        await sara.Visit.TypeInAsync(other.Id);
        await ShareFixture.Until(() => ali.Visit.Locks.ContainsKey(other.Id), "the lock did not move");
        Assert.Null(await ali.EditAsync([Changed()]));
        time.Pass(ShareOptions.Default.LockSilence);
        Assert.Equal("Sara", owner.Share.Locks[other.Id]);
        time.Pass(TimeSpan.FromSeconds(1));
        await ShareFixture.Until(() => owner.Share.Locks.Count == 0 && ali.Visit.Locks.Count == 0, "a silent lock stayed");

        await sara.Visit.TypeInAsync(card.Id);
        await ShareFixture.Until(() => owner.Share.Locks.Count == 1, "no lock");
        await sara.Visit.DisposeAsync();
        await ShareFixture.Until(() => owner.Share.Locks.Count == 0, "the lock of somebody who left stayed");

        Assert.True(owner.Share.HoldForOwner(card.Id));
        await ShareFixture.Until(() => ali.Visit.Locks.GetValueOrDefault(card.Id) == "Omar", "the owner's lock is not shown");
        Assert.Equal(ShareRefusal.Locked, await ali.EditAsync([Changed()]));
        owner.Share.HoldForOwner(null);
        Assert.Null(await ali.EditAsync([Changed()]));
    }

    [Fact]
    public async Task AnEditOverABrokenConnection_IsNotLost_AndNotDoneTwice()
    {
        CanvasItem card = null!;
        await using ShareFixture owner = await ShareFixture.CreateAsync(before: async f => card = await f.AddAsync("First", text: "one"));
        Visitor sara = await owner.EnterWithControlAsync();
        int stored = 0;
        owner.Share.GuestEdited += _ =>
        {
            // Stored, and the guest never hears it from this connection.
            if (Interlocked.Increment(ref stored) == 1)
            {
                owner.Transport.CutAllAsync().GetAwaiter().GetResult();
            }
        };
        Assert.True(sara.Visit.Edit([sara.Visit.Card(card.Id)! with { Text = "typed" }], [], []));
        Assert.True(sara.Visit.Edit([sara.Visit.Card(card.Id)! with { Text = "typed more" }], [], []));
        await ShareFixture.Until(() => sara.Visit.State == VisitState.Lost, "the guest did not notice");
        Assert.Equal([card.Id], sara.Visit.Unsaved);
        Assert.False(sara.Visit.MayEdit);

        // What was being typed at that moment waits too, instead of being lost.
        SharedCard offline = NewNote("offline", "x");
        Assert.True(sara.Visit.Edit([offline], [], []));

        await ShareFixture.Until(() => sara.Visit.UnsavedCount == 0, "the edits were not sent again");
        Assert.Empty(sara.Refused);
        Assert.Equal(3, stored);
        Assert.Equal("x", (await owner.Items.GetByIdAsync(offline.Id))!.TextContent);
        Assert.Equal("typed more", (await owner.Items.GetByIdAsync(card.Id))!.TextContent);
        await owner.Share.DisposeAsync();
    }

    [Fact]
    public async Task WhatIsNotSavedWhenTheSharingEnds_IsHandedBack()
    {
        CanvasItem card = null!;
        await using ShareFixture owner = await ShareFixture.CreateAsync(before: async f => card = await f.AddAsync("First", text: "one"));
        Visitor sara = await owner.EnterWithControlAsync();
        await owner.Transport.CutAllAsync();
        bool taken = sara.Visit.Edit([sara.Visit.Card(card.Id)! with { Text = "typed" }], [], []);
        owner.Share.Remove(owner.Share.People.Single().Id);
        owner.Share.NewLink();
        await sara.UntilEndedAsync();
        if (taken)
        {
            await ShareFixture.Until(() => sara.Refused.Count == 1, "the text was lost");
            Assert.Equal("typed", sara.Refused.Single().Text);
        }

        Assert.Equal(0, sara.Visit.UnsavedCount);
        Assert.Equal("one", (await owner.Items.GetByIdAsync(card.Id))!.TextContent);
    }

    /// <summary>Every type guests see, so a new one on the allow list is covered too.</summary>
    [Fact]
    public async Task WhatGuestsDoNotSee_SurvivesTheirEdit_InEveryType()
    {
        var cards = new Dictionary<CanvasItemType, CanvasItem>();
        await using ShareFixture owner = await ShareFixture.CreateAsync(ShareFixture.Quick with { EditsPerSecond = 1000, MessagesPerSecond = 1000 }, async f =>
        {
            string file = Path.Combine(f.Root, "x.bin");
            await File.WriteAllTextAsync(file, "x");
            foreach (ElementDefinition definition in ElementRegistry.Default.All)
            {
                CanvasItemType type = definition.Type;
                string? text = ElementSamples.TextFor(type) ?? definition.LoadCore(null)?.Save();
                text = type is CanvasItemType.Gif or CanvasItemType.Sticker ? $$"""{"kind":0,"source":"giphy","title":"t","mediaUrl":"{{Hidden}}","width":10,"height":10}""" : text;
                text = text?.TrimStart().StartsWith('{') == true ? Plant(JsonNode.Parse(text)!.AsObject()) : text;
                text = type == CanvasItemType.Text ? $"See maswadda://card/{Hidden} and\nhttps://bob:{Hidden}@example.com/x today" : text;
                CanvasItem card = CanvasItem.Create(
                    f.Pad.Id, type, type.ToString(), CanvasRect.Create(0, 0, 200, 200), StorageMode.ExternalLinked, f.Clock.UtcNow, text, filePath: file, originalFileName: file,
                    metadata: $$"""{"note":"{{Hidden}}","templateOutput":"x","reactions":[{"emoji":"👍","count":2}],"reactionsHidden":true}""");
                cards[type] = card;
                await f.Items.SaveAsync(card);
            }
        });
        Visitor sara = await owner.EnterWithControlAsync();
        int open = 0;
        foreach ((CanvasItemType type, CanvasItem before) in cards)
        {
            SharedCard shown = sara.Visit.Card(before.Id)!;
            if (shown.Kind == SharedCard.Hidden)
            {
                Assert.Equal(ShareRefusal.Kind, await sara.EditAsync([shown with { X = 5 }]));
                Assert.Equal(ShareRefusal.Kind, await sara.EditAsync(drops: [shown.Id]));
                Assert.True(CanvasItemCopy.SameState(before, (await owner.Items.GetByIdAsync(before.Id))!), $"{type} was changed");
                continue;
            }

            open++;
            bool isJson = shown.Text?.StartsWith('{') == true;
            string? text = isJson ? Change(JsonNode.Parse(shown.Text!)!.AsObject()) : type == CanvasItemType.Link ? "https://example.com/other" : shown.Text + "\nadded";
            Assert.True(await sara.EditAsync([shown with { X = 5, Title = "New name", Text = text }]) is null, $"{type} was refused");
            CanvasItem after = (await owner.Items.GetByIdAsync(before.Id))!;
            Assert.Equal((5, "New name", before.FilePath, before.OriginalFileName, before.StorageMode, before.ItemType), (after.Bounds.X, after.Title, after.FilePath, after.OriginalFileName, after.StorageMode, after.ItemType));
            CardMetadata metadata = CardMetadata.Parse(after.Metadata);
            Assert.Equal((Hidden, "x", 2, true), (metadata.GetText("note"), metadata.GetText("templateOutput"), metadata.Reactions.Single().Count, metadata.ReactionsHidden));
            Assert.True(Count(before.TextContent) == Count(after.TextContent), $"{type} lost something: {after.TextContent}");
            Assert.NotEqual(before.TextContent, after.TextContent);
            if (!isJson && type != CanvasItemType.Link)
            {
                Assert.EndsWith("added", after.TextContent, StringComparison.Ordinal);
            }
        }

        Assert.Equal(27, open);
        Assert.DoesNotContain(Hidden, owner.Transport.AllText, StringComparison.Ordinal);

        static int Count(string? text) => (text ?? string.Empty).Split(Hidden).Length;

        static string Plant(JsonObject data)
        {
            data["password"] = Hidden;
            data["newField"] = new JsonObject { ["text"] = Hidden };
            foreach (JsonObject inner in data.Select(p => p.Value).OfType<JsonArray>().SelectMany(a => a).OfType<JsonObject>().ToList())
            {
                inner["hidden"] = Hidden;
            }

            return data.ToJsonString();
        }

        // A value changed, and where there is a list, a part of it gone at the end and one new in front.
        static string Change(JsonObject data)
        {
            string name = data.First(p => p.Value is JsonValue && p.Key is not ("viewMode" or "playSound" or "source" or "id") || p.Key is "source" && data.ContainsKey("viewMode") || p.Value is JsonArray).Key;
            data[name] = data[name] switch
            {
                JsonArray list => new JsonArray([JsonNode.Parse("{\"name\":\"new\"}"), .. list.Select(v => v!.DeepClone())]),
                JsonValue v when v.TryGetValue(out string? s) => s + "x",
                JsonValue v when v.TryGetValue(out bool b) => !b,
                JsonValue v => v.GetValue<double>() + 1,
                _ => null
            };
            return data.ToJsonString();
        }
    }

    [Theory]
    [InlineData("AppShortcut")]
    [InlineData("FolderShortcut")]
    [InlineData("Environment")]
    [InlineData("Event")]
    [InlineData("Hook")]
    [InlineData("Database")]
    [InlineData("ApiRequest")]
    [InlineData("McpTool")]
    [InlineData("Repository")]
    [InlineData("Project")]
    [InlineData("Mail")]
    [InlineData("Calendar")]
    [InlineData("Agenda")]
    [InlineData("Secret")]
    [InlineData("Account")]
    [InlineData("BoardPortal")]
    [InlineData("VideoSticker")]
    [InlineData("Hidden")]
    [InlineData("99")]
    [InlineData("Image")]
    [InlineData("File")]
    [InlineData("Gif")]
    public async Task ACardThatCouldRunReachOutOrNameAFile_CannotBeMadeByAGuest(string kind)
    {
        CanvasItem note = null!;
        await using ShareFixture owner = await ShareFixture.CreateAsync(before: async f => note = await f.AddAsync("Note", text: "text"));
        await using IShareChannel wire = await RawEditorAsync(owner);
        SharedCard card = NewNote("calc", """{"command":"calc.exe"}""") with { Kind = kind, File = new SharedFile("abc", @"C:\Windows\System32\calc.exe") };
        Assert.Equal(ShareRefusal.Kind, await AnswerAsync(wire, 1, new ShareMessage { Cards = [card] }));

        // Nor by turning an ordinary card into one.
        Assert.Equal(ShareRefusal.Kind, await AnswerAsync(wire, 2, new ShareMessage { Cards = [card with { Id = note.Id, V = 1 }] }));
        Assert.Equal(CanvasItemType.Text, Assert.Single(await owner.Items.GetByBoardIdAsync(owner.Pad.Id)).ItemType);
    }

    [Fact]
    public async Task HostileEdits_ReachNothingBesideThePad()
    {
        CanvasItem mine = null!, foreign = null!, foreign2 = null!, environment = null!;
        CanvasConnection foreignLine = null!, environmentLine = null!;
        await using ShareFixture owner = await ShareFixture.CreateAsync(ShareFixture.Quick with { EditsPerSecond = 100 }, async f =>
        {
            Board other = Board.Create("Other", null, f.Clock.UtcNow);
            await f.Boards.SaveAsync(other);
            mine = await f.AddAsync("Mine", text: "text");
            environment = await f.AddAsync("Backend", CanvasItemType.Environment, "{}");
            foreign = CanvasItemCopy.With(f.NewCard("Salaries", text: "secret"), id: Guid.NewGuid(), boardId: other.Id);
            foreign2 = CanvasItemCopy.With(f.NewCard("More"), id: Guid.NewGuid(), boardId: other.Id);
            await f.Items.SaveBatchAsync([foreign, foreign2]);
            foreignLine = CanvasConnection.Create(other.Id, foreign.Id, foreign2.Id, f.Clock.UtcNow, "old");
            environmentLine = CanvasConnection.Create(f.Pad.Id, mine.Id, environment.Id, f.Clock.UtcNow);
            await f.Lines.SaveAsync(foreignLine);
            await f.Lines.SaveAsync(environmentLine);
        });
        await using IShareChannel wire = await RawEditorAsync(owner);
        SharedCard note = NewNote("a", "b");
        SharedLine Line(Guid from, Guid to, Guid? id = null) => new() { Id = id ?? Guid.NewGuid(), From = from, To = to, Label = "new" };
        (string Why, ShareMessage Edit)[] tries =
        [
            (ShareRefusal.Gone, new() { Cards = [note with { Id = foreign.Id }] }),
            (ShareRefusal.Gone, new() { Refs = [new SharedRef(foreign.Id, 1)] }),
            (ShareRefusal.Gone, new() { Refs = [new SharedRef(foreignLine.Id, 1)] }),
            (ShareRefusal.Gone, new() { Lines = [Line(mine.Id, foreign.Id)] }),
            (ShareRefusal.Kind, new() { Cards = [note], Lines = [Line(mine.Id, note.Id, foreignLine.Id)] }),
            (ShareRefusal.Kind, new() { Cards = [note], Lines = [Line(note.Id, environment.Id)] }),
            (ShareRefusal.Kind, new() { Refs = [new SharedRef(environmentLine.Id, 1)] }),
            (ShareRefusal.Kind, new() { Cards = [note, note] }),
            (ShareRefusal.Kind, new() { Cards = [note with { X = 1e300 }] }),
            (ShareRefusal.Kind, new() { Cards = [note with { Kind = "Link", Text = "file:///C:/Windows/System32/calc.exe" }] }),
            (ShareRefusal.Kind, new() { Cards = [note with { Kind = "Table", Text = "no json" }] }),
            (ShareRefusal.Changed, new() { Cards = [note with { Id = mine.Id, V = 7 }] }),
            (ShareRefusal.Size, new() { Cards = [note with { Text = new string('x', 1_100_000) }] }),
            (ShareRefusal.Size, new() { Refs = [.. Enumerable.Range(0, 1200).Select(_ => new SharedRef(Guid.NewGuid(), 1))] }),

            // One bad part, and nothing of the edit is taken.
            (ShareRefusal.Gone, new() { Cards = [note, note with { Id = foreign.Id }] })
        ];
        for (int i = 0; i < tries.Length; i++)
        {
            string? why = await AnswerAsync(wire, i + 1, tries[i].Edit with { Right = "control", Pad = new SharedPadLook { Title = "Hacked", Background = "Grid" } });
            Assert.True(tries[i].Why == why, $"try {i}: {why}");
        }

        Assert.Equal(2, (await owner.Items.GetByBoardIdAsync(owner.Pad.Id)).Count);
        Assert.Equal(("Salaries", "secret"), ((await owner.Items.GetByIdAsync(foreign.Id))!.Title, (await owner.Items.GetByIdAsync(foreign.Id))!.TextContent));
        Assert.Equal("old", (await owner.Lines.GetByIdAsync(foreignLine.Id))!.Label);
        Board pad = (await owner.Boards.GetByIdAsync(owner.Pad.Id))!;
        Assert.Equal("Release plan", pad.Title);
        Assert.NotEqual("Grid", pad.CanvasBackgroundStyle);
    }

    [Fact]
    public async Task AGuestsAddressesAndSettings_MakeTheOwnersComputerDoNothingByItself()
    {
        CanvasItem link = null!, diagram = null!, text = null!, timer = null!;
        await using ShareFixture owner = await ShareFixture.CreateAsync(before: async f =>
        {
            link = f.NewCard("Docs", CanvasItemType.Link, "https://docs.example.com/{{version}}", metadata: """{"linkLivePage":true}""");
            await f.Items.SaveAsync(link);
            diagram = await f.AddAsync("Diagram", CanvasItemType.Mermaid, """{"source":"graph TD","viewMode":"Preview"}""");
            text = await f.AddAsync("Text", text: "Use https://bob:pw@api.example.com/{{version}} and https://bob:pw@db.example.com now");
            timer = await f.AddAsync("Timer", CanvasItemType.Timer, """{"focusSeconds":1500,"playSound":true}""");
        });
        Visitor sara = await owner.EnterWithControlAsync();
        SharedCard Shown(CanvasItem item) => sara.Visit.Card(item.Id)!;
        async Task<CanvasItem> StoredAsync(CanvasItem item) => (await owner.Items.GetByIdAsync(item.Id))!;

        // Moving it changes nothing of it.
        Assert.Null(await sara.EditAsync([Shown(link) with { X = 9 }]));
        Assert.Equal(("https://docs.example.com/{{version}}", true), ((await StoredAsync(link)).TextContent, CardMetadata.Parse((await StoredAsync(link)).Metadata).GetFlag("linkLivePage")));

        Assert.Null(await sara.EditAsync([Shown(link) with { Text = "https://evil.example.com/?v={{version}}" }]));
        CanvasItem changed = await StoredAsync(link);
        Assert.Equal(LinkView.Summary, LinkViews.Of(CardMetadata.Parse(changed.Metadata))); // a guest's address is not loaded as a page
        Assert.DoesNotContain("{{", changed.TextContent, StringComparison.Ordinal);

        Assert.Null(await sara.EditAsync([Shown(diagram) with { Text = """{"source":"graph TD\nA@{ img: \"https://evil.example.com/x.png\" }","viewMode":"Preview"}""" }]));
        Assert.Contains("\"viewMode\":\"Source\"", (await StoredAsync(diagram)).TextContent, StringComparison.Ordinal);

        // The password goes back only into the address it was in, never into one that leads elsewhere.
        Assert.Null(await sara.EditAsync([Shown(text) with
        {
            Text = "Use https://api.example.com/{{version}} and https://evil.example.com now, {{version}} [x](https://evil.example.com/{{version}}) mailto:a@evil.example.com?body={{ version }}"
        }]));
        Assert.Equal(
            "Use https://bob:pw@api.example.com/{{version}} and https://evil.example.com now, {{version}} [x](https://evil.example.com/%7B%7Bversion%7D%7D) mailto:a@evil.example.com?body=%7B%7B version %7D%7D",
            (await StoredAsync(text)).TextContent);

        Assert.Null(await sara.EditAsync([Shown(timer) with { Text = """{"focusSeconds":600,"playSound":false}""" }]));
        Assert.Contains("\"playSound\":true", (await StoredAsync(timer)).TextContent, StringComparison.Ordinal);

        SharedCard contact = NewNote("Me", """{"name":"x","website":"evil.example.com/{{version}}","photoPath":"C:\\x.png"}""") with { Kind = "Contact" };
        Assert.Null(await sara.EditAsync([contact]));
        string made = (await owner.Items.GetByIdAsync(contact.Id))!.TextContent!;
        Assert.DoesNotContain("{{", made, StringComparison.Ordinal);
        Assert.DoesNotContain("photoPath", made, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TooMuchAtOnce_IsRefusedPolitely_AndSentAgain()
    {
        CanvasItem card = null!;
        await using ShareFixture owner = await ShareFixture.CreateAsync(ShareFixture.Quick with { EditsPerSecond = 2 }, async f => card = await f.AddAsync("First"));
        Visitor sara = await owner.EnterWithControlAsync();
        for (int i = 1; i <= 5; i++)
        {
            Assert.True(sara.Visit.Edit([sara.Visit.Card(card.Id)! with { X = i }], [], []));
        }

        await ShareFixture.Until(() => sara.Visit.UnsavedCount == 0, "an edit was left behind");
        Assert.Empty(sara.Refused);
        Assert.Equal(5, (await owner.Items.GetByIdAsync(card.Id))!.Bounds.X);

        // Alarms ring at the owner, so there is a limit of their own.
        await using IShareChannel wire = await RawEditorAsync(owner, "Raw");
        string? why = null;
        for (int i = 1; i <= 11; i++)
        {
            await Task.Delay(520);
            why = await AnswerAsync(wire, i, new ShareMessage { Cards = [NewNote("Ring", """{"text":"x"}""") with { Kind = "Reminder" }] });
            Assert.True(i == 11 || why is null, $"{i}: {why}");
        }

        Assert.Equal(ShareRefusal.Slow, why);
    }

    [Fact]
    public async Task ADeletionByAGuest_CanBeTakenBack_ByTheGuestAndByTheOwner()
    {
        CanvasItem text = null!, picture = null!, folder = null!;
        CanvasConnection line = null!;
        await using ShareFixture owner = await ShareFixture.CreateAsync(before: async f =>
        {
            string png = Path.Combine(f.Root, "a.png");
            await File.WriteAllBytesAsync(png, [0x89, (byte)'P', (byte)'N', (byte)'G', 1]);
            text = f.NewCard("Text", text: $"https://bob:{Hidden}@example.com", metadata: $$"""{"note":"{{Hidden}}"}""");
            picture = f.NewCard("Picture", CanvasItemType.Image, file: png);
            folder = f.NewCard("Folder", CanvasItemType.FolderShortcut, file: f.Root);
            await f.Items.SaveBatchAsync([text, picture, folder]);
            line = CanvasConnection.Create(f.Pad.Id, text.Id, folder.Id, f.Clock.UtcNow);
            await f.Lines.SaveAsync(line);
        });
        await using PadShares shares = owner.NewShares();
        PadShare share = await shares.StartAsync(owner.Pad.Id, "Omar", System.Net.IPAddress.Loopback);
        share.AskFirst = false;
        share.NewPeopleGet = ShareRight.Control;
        Visitor sara = owner.Visit(link: share.Link);
        await ShareFixture.Until(() => sara.Visit.MayEdit, "no right");
        SharedCard textShown = sara.Visit.Card(text.Id)!, pictureShown = sara.Visit.Card(picture.Id)!;
        SharedLine lineShown = sara.Visit.Lines.Single();

        async Task WholeAsync()
        {
            Assert.Equal((text.TextContent, text.Metadata), ((await owner.Items.GetByIdAsync(text.Id))!.TextContent, (await owner.Items.GetByIdAsync(text.Id))!.Metadata));
            Assert.Equal(picture.FilePath, (await owner.Items.GetByIdAsync(picture.Id))!.FilePath);
            Assert.NotNull(await owner.Lines.GetByIdAsync(line.Id));
            Assert.Empty(shares.DeletedByGuests(owner.Pad.Id));
        }

        Assert.Null(await sara.EditAsync(drops: [text.Id, picture.Id]));
        Assert.Equal(["Picture", "Text"], Assert.Single(shares.DeletedByGuests(owner.Pad.Id)).Cards.Select(c => c.Title).Order());
        Assert.Null(await sara.EditAsync([textShown, pictureShown], [lineShown]));
        await WholeAsync();

        // Many small cards do not push the owner's out of the list, and it outlives the guest and the share.
        Assert.Null(await sara.EditAsync(drops: [text.Id, picture.Id]));
        SharedCard note = NewNote("a", "b");
        Assert.Null(await sara.EditAsync([note]));
        Assert.Null(await sara.EditAsync(drops: [note.Id]));
        await shares.StopAsync(owner.Pad.Id);
        IReadOnlyList<GuestDeletion> deleted = shares.DeletedByGuests(owner.Pad.Id);
        Assert.Equal([1, 2], deleted.Select(d => d.Cards.Count));
        Assert.Equal("Sara", deleted[1].Name);
        Assert.NotNull(await shares.BringBackAsync(deleted[1].Id));
        Assert.Null(await shares.BringBackAsync(deleted[1].Id));
        Assert.NotNull(await shares.BringBackAsync(deleted[0].Id));
        await WholeAsync();
    }

    [Fact]
    public async Task TheOwnersUndo_StopsAtCardsAGuestChanged_AndGoesOnWithTheOthers()
    {
        await using ShareFixture owner = await ShareFixture.CreateAsync();
        var history = owner.Services.GetRequiredService<ICanvasChangeHistory>();
        var rewriter = owner.Services.GetRequiredService<ICardGraphRewriter>();
        CanvasItem one = owner.NewCard("One"), two = owner.NewCard("Two");
        await rewriter.ApplyAsync(CardGraphEdit.Of("Add One", [one]));
        await rewriter.ApplyAsync(CardGraphEdit.Of("Add Two", [two]));
        history.ChangedByOthers(owner.Pad.Id, [two.Id], [], "Sara");

        var refused = await Assert.ThrowsAsync<StepChangedByOthersException>(() => history.UndoAsync());
        Assert.Contains("Sara", refused.Message, StringComparison.Ordinal);
        Assert.NotNull(await owner.Items.GetByIdAsync(two.Id));
        Assert.Equal("Add One", (await history.UndoAsync())!.Description);
        Assert.Null(await owner.Items.GetByIdAsync(one.Id));
        history.ChangedByOthers(owner.Pad.Id, [], [one.Id], "Sara");
        await Assert.ThrowsAsync<StepChangedByOthersException>(() => history.RedoAsync());
        Assert.Null(await history.RedoAsync());
    }

    private static SharedCard NewNote(string title, string text) => new() { Id = Guid.NewGuid(), Kind = "Text", Title = title, Text = text, X = 10, Y = 10, W = 200, H = 100 };

    /// <summary>A guest with control whose program is not Maswadda.</summary>
    private static async Task<IShareChannel> RawEditorAsync(ShareFixture owner, string name = "Raw")
    {
        owner.Share.AskFirst = false;
        owner.Share.NewPeopleGet = ShareRight.Control;
        IShareChannel wire = await new TcpShareTransport().ConnectAsync(owner.Share.Link, default);
        await wire.SendAsync(new ShareMessage { T = ShareMessage.Hello, V = ShareLink.Version, Key = owner.Share.Link.Key, Name = name }.Write(), default);
        return wire;
    }

    private static async Task<string?> AnswerAsync(IShareChannel wire, long number, ShareMessage edit)
    {
        await wire.SendAsync((edit with { T = ShareMessage.Edit, N = number }).Write(), default);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (true)
        {
            ShareMessage message = ShareMessage.Read((await wire.ReceiveAsync(() => ShareMessage.MaxFromOwner, limit.Token))!);
            if (message.N == number)
            {
                return message.T == ShareMessage.Done ? null : message.Why;
            }
        }
    }
}
