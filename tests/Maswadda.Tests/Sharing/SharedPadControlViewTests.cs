using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.Elements;
using Maswadda.App.Sharing;
using Maswadda.App.ViewModels;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Sharing;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Infrastructure.Sharing;
using Maswadda.Tests.Elements;
using Maswadda.Tests.TestDoubles;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Maswadda.Tests.Sharing;

/// <summary>Editing together, on both screens without their windows: the guest's board with control and the owner's open pad.</summary>
public sealed class SharedPadControlViewTests
{
    [Fact]
    public void AGuestWithControl_EditsOnTheNormalBoard_AndUndoesOnlyTheirOwnChanges() => ElementScreen.OnUi(async () =>
    {
        CanvasItem note = null!, picture = null!, secret = null!;
        await using ShareFixture owner = await ShareFixture.CreateAsync(before: async f =>
        {
            string png = Path.Combine(f.Root, "chart.png");
            await File.WriteAllBytesAsync(png, SharedPadViewTests.Picture());
            note = await f.AddAsync("Note", text: "one");
            picture = await f.AddAsync("Chart", CanvasItemType.Image, file: png);
            secret = await f.AddAsync("Token", CanvasItemType.Secret, "hush");
        });
        await using SharedPadViewModel view = await EnterAsync(owner);
        CanvasItemViewModel shown = Shown(view, "Note");
        Assert.Equal(("Can control", true, false), (view.RightText, view.MayEdit, view.IsAskShown));

        // Text, a move, a new card, a line.
        shown.IsEditing = true;
        shown.TextContent = "سلام";
        await shown.CommitEditsAsync();
        shown.UpdatePositionFromDrag(640, 200, DateTimeOffset.UtcNow);
        await view.Board.SaveMovedItemsAsync([shown]);
        await SavedAsync(view);
        CanvasItem stored = (await owner.Items.GetByIdAsync(note.Id))!;
        Assert.Equal(("سلام", 640), (stored.TextContent, stored.Bounds.X));
        await view.AddAsync(CanvasItemType.TaskList);
        CanvasItemViewModel tasks = view.Board.Items.Single(i => i.ItemType == CanvasItemType.TaskList);
        await view.Board.ConnectCardsAsync(shown, tasks);
        await SavedAsync(view);
        Assert.Equal(4, (await owner.Items.GetByBoardIdAsync(owner.Pad.Id)).Count);
        Assert.Single(await owner.Lines.GetByBoardIdAsync(owner.Pad.Id));

        // What belongs to the owner cannot be selected, moved, added or connected.
        CanvasItemViewModel hidden = view.Board.Items.Single(i => i.TextContent == SharedCards.HiddenText);
        view.Board.SelectAll();
        Assert.True(hidden is { IsHeld: true, IsSelected: false });
        Assert.NotSame(hidden, view.Board.PrimarySelectedItem);
        await view.AddAsync(CanvasItemType.AppShortcut);
        await view.Board.ConnectCardsAsync(shown, hidden);
        await Task.Delay(100);
        Assert.Single(await owner.Lines.GetByBoardIdAsync(owner.Pad.Id));
        Assert.Single(view.Board.Connections);

        // A copy of a picture would need its file: that one card is left out, and the guest reads why.
        await ((AsyncRelayCommand)view.Board.DuplicateSelectedCommand).ExecuteAsync(null);
        await SavedAsync(view);
        Assert.Equal(6, (await owner.Items.GetByBoardIdAsync(owner.Pad.Id)).Count);
        Assert.Contains("Pictures and files cannot be added", Assert.Single(view.NotSaved).Reason);
        view.NotSaved.Clear();

        // Deleting the picture and taking that back brings the owner's card back with its file.
        view.Board.SelectItem(Shown(view, "Chart"), additive: false);
        await ((AsyncRelayCommand)view.Board.DeleteSelectedCommand).ExecuteAsync(null);
        await SavedAsync(view);
        Assert.Null(await owner.Items.GetByIdAsync(picture.Id));
        Assert.True(await view.Board.UndoAsync());
        await SavedAsync(view);
        Assert.Equal(picture.FilePath, (await owner.Items.GetByIdAsync(picture.Id))!.FilePath);

        // The owner changes a card that the guest changed before: the guest's Undo leaves it alone and says so.
        shown = Shown(view, "Note");
        shown.TextContent = "mine";
        await view.Board.SaveItemTextAsync(shown);
        await SavedAsync(view);
        CanvasItem now = (await owner.Items.GetByIdAsync(note.Id))!;
        now.UpdateText("the owner's", owner.Clock.UtcNow);
        await owner.Items.SaveAsync(now);
        await ShareFixture.Until(() => shown.TextContent == "the owner's", "the owner's change did not come");
        Assert.False(await view.Board.UndoAsync());
        Assert.Contains("somebody else changed the same card", view.Message);
        await Task.Delay(100);
        Assert.Equal("the owner's", (await owner.Items.GetByIdAsync(note.Id))!.TextContent);
        Assert.Equal("hush", (await owner.Items.GetByIdAsync(secret.Id))!.TextContent);
        Assert.Empty(view.NotSaved);
    });

    [Fact]
    public void AGuestIsOfferedNoAi_NoFiles_NoProgramsAndNoOtherPads() => ElementScreen.OnUi(async () =>
    {
        await using ShareFixture owner = await ShareFixture.CreateAsync(before: async f =>
        {
            foreach (CanvasItemType type in Enum.GetValues<CanvasItemType>())
            {
                await f.AddAsync(type.ToString(), type, ElementSamples.TextFor(type) ?? "x");
            }
        });
        await using SharedPadViewModel view = await EnterAsync(owner);
        Assert.True(view.Board.Items.Count > 15);
        string[] basic = ["card.edit", "card.rename", "card.connect", "card.direction", "card.delete", "card.clear", "card.format", "edit.duplicate", "panel.put", "panel.out", "panel.arrange.free", "panel.arrange.columns", "panel.arrange.grid"];
        foreach (CanvasItemViewModel item in view.Board.Items)
        {
            IReadOnlyList<ActionDescriptor> actions = [.. All(item.GetActions(view.Board.CreateActionContext()))];
            Assert.All(actions, a => Assert.True(!a.RequiresAi && basic.Contains(a.Id), a.Id));
            Assert.Contains(actions, a => a.Id == "card.delete");
        }

        Assert.False(view.Board.CreateActionContext().IsAiEnabled);

        static IEnumerable<ActionDescriptor> All(IEnumerable<ActionDescriptor> actions) => actions.SelectMany(a => a.HasChildren ? All(a.ResolveChildren()) : [a]);
    });

    [Fact]
    public void AGuestWithControl_IsAskedAndClearsACard_AndTheUndoBringsItBack() => ElementScreen.OnUi(async () =>
    {
        const string Tasks = "[ ] one\n[x] two";
        CanvasItem tasks = null!;
        await using ShareFixture owner = await ShareFixture.CreateAsync(before: async f =>
        {
            tasks = await f.AddAsync("Trip", CanvasItemType.TaskList, Tasks);
            await f.AddAsync("Token", CanvasItemType.Secret, "hush");
        });
        var dialogs = new WritingHelp.ScriptedDialogs(accept: false);
        await using SharedPadViewModel view = await EnterAsync(owner, dialogs: dialogs);
        CanvasItemViewModel shown = Shown(view, "Trip");
        Assert.True(shown.HasContent);
        Assert.All(view.Board.Items.Where(i => i.IsHeld), i => Assert.False(i.HasContent));

        await ((AsyncRelayCommand)shown.ClearContentCommand).ExecuteAsync(null);
        Assert.Equal("Clear “Trip”?", Assert.Single(dialogs.Asked).Title);
        Assert.Equal(Tasks, shown.TextContent);
        dialogs.Accept = true;
        await ((AsyncRelayCommand)shown.ClearContentCommand).ExecuteAsync(null);
        await SavedAsync(view);
        Assert.Equal(string.Empty, (await owner.Items.GetByIdAsync(tasks.Id))!.TextContent ?? string.Empty);
        Assert.True(await view.Board.UndoAsync());
        await SavedAsync(view);
        Assert.Equal(Tasks, (await owner.Items.GetByIdAsync(tasks.Id))!.TextContent);

        // Without the right to edit the canvas takes no click, and the owner's side refuses it all the same.
        owner.Share.SetRight(owner.Share.People.Single().Id, ShareRight.Preview);
        await ShareFixture.Until(() => !view.MayEdit, "the guest still has control");
        await ((AsyncRelayCommand)shown.ClearContentCommand).ExecuteAsync(null);
        await Task.Delay(100);
        Assert.Equal(Tasks, (await owner.Items.GetByIdAsync(tasks.Id))!.TextContent);
    });

    [Fact]
    public void APhasesCard_IsTickedByAGuestWithTheRight_AndByNoOther() => ElementScreen.OnUi(async () =>
    {
        const string Phases = """{"phases":[{"id":"a","text":"Plan","tasks":[{"text":"Ask"},{"text":"Write"}]},{"id":"b","text":"Build","tasks":[]}],"current":0,"view":"Auto"}""";
        CanvasItem card = null!;
        await using ShareFixture owner = await ShareFixture.CreateAsync(before: async f => card = await f.AddAsync("App", CanvasItemType.Phases, Phases));
        await using SharedPadViewModel view = await EnterAsync(owner, _ => { });
        var shown = (PhasesElementViewModel)Shown(view, "App");
        Assert.Equal(["Ask", "Write"], shown.Tasks.Select(t => t.Text));
        await ((AsyncRelayCommand)shown.ToggleTaskCommand).ExecuteAsync(shown.Tasks[0]);
        await SavedAsync(view);
        string ticked = (await owner.Items.GetByIdAsync(card.Id))!.TextContent!;
        Assert.Contains("\"done\":true", ticked, StringComparison.Ordinal);

        owner.Share.SetRight(owner.Share.People.Single().Id, ShareRight.Preview);
        await ShareFixture.Until(() => !view.MayEdit, "the guest still has control");
        await ((AsyncRelayCommand)shown.NextCommand).ExecuteAsync(null);
        await Task.Delay(100);
        Assert.Equal(ticked, (await owner.Items.GetByIdAsync(card.Id))!.TextContent);
    });

    [Fact]
    public void WhatAGuestTypes_IsNeverLostSilently() => ElementScreen.OnUi(async () =>
    {
        CanvasItem note = null!, other = null!;
        await using ShareFixture owner = await ShareFixture.CreateAsync(before: async f => (note, other) = (await f.AddAsync("Note", text: "one"), await f.AddAsync("Other", text: "two")));
        string? clipboard = null;
        await using SharedPadViewModel view = await EnterAsync(owner, text => clipboard = text);
        CanvasItemViewModel shown = Shown(view, "Note"), second = Shown(view, "Other");
        int left = 0;
        view.LeaveCards += () => left++;

        // The owner types in a card: it says so and takes nothing here. Text that was on its way is handed back.
        Assert.True(owner.Share.HoldForOwner(note.Id));
        await ShareFixture.Until(() => shown.IsHeld, "the hold is not shown");
        Assert.Equal("Omar", shown.HeldBy);
        shown.IsSelected = shown.IsEditing = true;
        Assert.False(shown.IsSelected || shown.IsEditing || view.TypeIn(shown.Id));
        shown.TextContent = "too late";
        await view.Board.SaveItemTextAsync(shown);
        await ShareFixture.Until(() => view.NotSaved.Count == 1, "the refusal is not told");
        Assert.Equal(("“Note” was not saved: somebody else is typing in the card.", "too late", "one"), (view.NotSaved[0].Reason, view.NotSaved[0].Text, shown.TextContent));
        view.CopyTextCommand.Execute(view.NotSaved[0]);
        Assert.Equal("too late", clipboard);
        view.DismissCommand.Execute(view.NotSaved[0]);
        owner.Share.HoldForOwner(null);
        await ShareFixture.Until(() => !shown.IsHeld, "the hold did not end");

        // The connection breaks while the guest types: read only, the text waits and arrives later.
        Assert.True(view.TypeIn(shown.Id));
        await ShareFixture.Until(() => owner.Share.Locks.GetValueOrDefault(note.Id) == "Sara", "the owner does not see who types");
        shown.IsEditing = true;
        shown.TextContent = "typed in the tunnel";
        view.LeaveCards += () => view.TypeIn(null);
        await owner.Transport.CutAllAsync();
        await ShareFixture.Until(() => !view.MayEdit, "the pad is not read only");
        await ShareFixture.Until(() => view.UnsavedText is not null || view.IsLive, "it does not say what is not saved");
        Assert.True(left > 0);
        await ShareFixture.Until(() => view.IsLive && view.UnsavedText is null, "the text was not sent again");
        Assert.Equal("typed in the tunnel", (await owner.Items.GetByIdAsync(note.Id))!.TextContent);
        Assert.Empty(view.NotSaved);

        // The owner takes the right away while the guest types.
        second.IsEditing = true;
        second.TextContent = "half a sentence";
        SharePerson sara = owner.Share.People.Single();
        owner.Share.SetRight(sara.Id, ShareRight.Preview);
        await ShareFixture.Until(() => view.NotSaved.Count == 1, "the text is gone");
        Assert.Equal(("half a sentence", "two", "Preview only"), (view.NotSaved[0].Text, second.TextContent, view.RightText));
        Assert.False(await view.SaveBeforeLeavingAsync());

        // Asking again: the owner's no, then a yes.
        Assert.True(view.CanAsk);
        await view.AskCommand.ExecuteAsync(null);
        await ShareFixture.Until(() => owner.Share.People.Single().AsksControl && view.AskText.StartsWith("Asked", StringComparison.Ordinal), "the owner is not asked");
        owner.Share.SetRight(sara.Id, ShareRight.Preview);
        await ShareFixture.Until(() => view.Message.Contains("did not give you control", StringComparison.Ordinal), "the no is not told");
        Assert.False(view.CanAsk);
        owner.Share.SetRight(sara.Id, ShareRight.Control);
        await ShareFixture.Until(() => view.MayEdit, "the yes did not arrive");
        view.NotSaved.Clear();
        Assert.True(await view.SaveBeforeLeavingAsync());
    });

    [Fact]
    public void TheOwnersOpenPad_ShowsGuestEdits_WithoutTakingAnythingFromTheOwner() => ElementScreen.OnUi(async () =>
    {
        CanvasItem mine = null!, guests = null!;
        await using ShareFixture owner = await ShareFixture.CreateAsync(before: async f => (mine, guests) = (await f.AddAsync("Mine", text: "one"), await f.AddAsync("Theirs", text: "two")));
        await using PadShares shares = owner.NewShares();
        PadShare share = await shares.StartAsync(owner.Pad.Id, "Omar", System.Net.IPAddress.Loopback);
        share.AskFirst = false;
        share.NewPeopleGet = ShareRight.Control;
        Visitor sara = owner.Visit(link: share.Link);
        await ShareFixture.Until(() => sara.Visit.MayEdit, "no control");

        var bus = new SharedPadViewTests.DispatcherBus();
        var told = new RecordingNotificationCenter();
        using BoardViewModel board = NewBoard(owner, bus, told);
        board.LoadSnapshot(new BoardSnapshot(owner.Pad, await owner.Items.GetByBoardIdAsync(owner.Pad.Id), []));
        var open = new OwnerBoard(board, shares, bus, told);
        open.Attach(new Canvas());
        open.Follow(share);
        CanvasItemViewModel typed = board.Items.Single(i => i.Id == mine.Id), theirs = board.Items.Single(i => i.Id == guests.Id);

        // The owner moved the guest's card before; that step must not come back over the guest's change.
        theirs.UpdatePositionFromDrag(50, 60, DateTimeOffset.UtcNow);
        await board.SaveMovedItemsAsync([theirs]);
        await ShareFixture.Until(() => sara.Visit.Card(guests.Id)?.X == 50, "the move did not reach the guest");
        board.SelectItem(typed, additive: false);
        typed.IsEditing = true;
        typed.TextContent = "one and a h";

        Assert.Null(await sara.EditAsync([sara.Visit.Card(guests.Id)! with { Text = "changed" }, new SharedCard { Id = Guid.NewGuid(), Kind = "Text", Title = "New", Text = "x", W = 200, H = 100 }]));
        await ShareFixture.Until(() => board.Items.Count == 3 && theirs.TextContent == "changed", "the owner does not see it");
        Assert.Equal((true, true, "one and a h"), (typed.IsSelected, typed.IsEditing, typed.TextContent));
        Assert.Equal([typed], board.GetSelectedItems());

        await sara.Visit.TypeInAsync(guests.Id);
        await ShareFixture.Until(() => share.Locks.Count == 1, "no lock");
        open.ShowHolds();
        Assert.Equal("Sara", theirs.HeldBy);
        Assert.False(open.Hold(guests.Id));
        await sara.Visit.TypeInAsync(null);
        await ShareFixture.Until(() => share.Locks.Count == 0, "the lock stays");
        open.ShowHolds();
        Assert.False(theirs.IsHeld);

        typed.IsEditing = false;
        Assert.False(await board.UndoAsync());
        Assert.Equal("changed", (await owner.Items.GetByIdAsync(guests.Id))!.TextContent);
        Assert.False(board.CanUndo);

        // A deletion is told of, listed in the panel and taken back from there, also after the sharing.
        using var panel = new SharePanelViewModel(owner.Pad.Id, "Release plan", "Omar", shares, new SharedPadViewTests.Loopback(), bus, _ => { }, _ => { }, open.Mirror);
        Assert.False(panel.HasDeleted);
        Assert.Null(await sara.EditAsync(drops: [guests.Id]));
        await ShareFixture.Until(() => panel.HasDeleted && board.Items.All(i => i.Id != guests.Id), "the deletion is not shown");
        Assert.Contains("Sara deleted “Theirs”", told.Published);
        await shares.StopAsync(owner.Pad.Id);
        await ShareFixture.Until(() => !panel.IsSharing, "it is still shared");
        Assert.StartsWith("Sara deleted “Theirs” at ", Assert.Single(panel.Deleted).Text);
        await ((AsyncRelayCommand<object>)panel.BringBackCommand).ExecuteAsync(panel.Deleted[0].Id);
        Assert.Equal("changed", (await owner.Items.GetByIdAsync(guests.Id))!.TextContent);
        Assert.Contains(board.Items, i => i.Id == guests.Id);
        await ShareFixture.Until(() => !panel.HasDeleted, "the entry stays");
    });

    [Fact]
    public void ThePanel_GivesAndTakesControl() => ElementScreen.OnUi(async () =>
    {
        await using ShareFixture owner = await ShareFixture.CreateAsync();
        await using PadShares shares = owner.NewShares();
        PadShare share = await shares.StartAsync(owner.Pad.Id, "Omar", System.Net.IPAddress.Loopback);
        using var panel = new SharePanelViewModel(
            owner.Pad.Id, "Release plan", "Omar", shares, new SharedPadViewTests.Loopback(), new SharedPadViewTests.DispatcherBus(), _ => { }, _ => { });
        Assert.Equal(0, panel.NewPeopleIndex);
        share.AskFirst = false;
        Visitor sara = owner.Visit(link: share.Link);
        await sara.UntilLiveAsync();
        await ShareFixture.Until(() => panel.People is [{ RightIndex: 0, AsksControl: false }], "the row is not there");

        await sara.Visit.AskForControlAsync();
        await ShareFixture.Until(() => panel.People is [{ AsksControl: true }], "the request is not shown");
        panel.GiveControlCommand.Execute(panel.People[0].Id);
        await ShareFixture.Until(() => sara.Visit.MayEdit && panel.People is [{ RightIndex: 1, AsksControl: false }], "control was not given");
        panel.People[0].RightIndex = 0;
        await ShareFixture.Until(() => !sara.Visit.MayEdit && panel.People is [{ RightIndex: 0 }], "control was not taken");

        panel.NewPeopleIndex = 1;
        Visitor ali = owner.Visit("Ali", share.Link);
        await ShareFixture.Until(() => ali.Visit.MayEdit, "a new person did not get what the owner chose");
    });

    [Fact]
    public void TypingKeepsTheCard_AndASilenceSavesAndFreesIt() => ElementScreen.OnUi(async () =>
    {
        await using ShareFixture owner = await ShareFixture.CreateAsync(before: f => f.AddAsync("Note", text: "one"));
        using BoardViewModel board = NewBoard(owner, new SharedPadViewTests.DispatcherBus(), new RecordingNotificationCenter());
        board.LoadSnapshot(new BoardSnapshot(owner.Pad, await owner.Items.GetByBoardIdAsync(owner.Pad.Id), []));
        CanvasItemViewModel note = board.Items.Single();
        var editor = new TextBox();
        ElementChrome.SetOwner(editor, note);
        editor.SetBinding(TextBox.TextProperty, new System.Windows.Data.Binding(nameof(note.TextContent)) { Source = note });
        var canvas = new Canvas { Children = { editor } };
        var holds = new List<Guid?>();
        bool isFree = true;
        int left = 0;
        var typing = new CardTyping(canvas, id =>
        {
            holds.Add(id);
            return isFree;
        }, () => left++);

        Focus(editor, Keyboard.GotKeyboardFocusEvent, editor);
        Assert.Equal(note.Id, typing.Card);
        await ShareFixture.Until(() => holds is [{ }], "the card is not kept");
        note.IsEditing = true;
        editor.Text = "typed";
        await typing.PauseAsync();
        Assert.Equal([note.Id, null], holds);
        Assert.True(note.IsEditing);
        Assert.Equal("typed", (await owner.Items.GetByIdAsync(note.Id))!.TextContent);

        // Somebody else took it in between: the next key does nothing.
        isFree = false;
        Assert.True(Key(editor).Handled);
        Assert.Equal(1, left);
        isFree = true;
        Assert.False(Key(editor).Handled);
        Focus(editor, Keyboard.LostKeyboardFocusEvent, canvas);
        Assert.Null(typing.Card);
        await ShareFixture.Until(() => holds[^1] is null, "the card is still kept");

        static void Focus(UIElement from, RoutedEvent what, IInputElement to) =>
            from.RaiseEvent(new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, 0, from, to) { RoutedEvent = what });

        static TextCompositionEventArgs Key(TextBox box)
        {
            var e = new TextCompositionEventArgs(Keyboard.PrimaryDevice, new TextComposition(InputManager.Current, box, "x")) { RoutedEvent = UIElement.PreviewTextInputEvent };
            box.RaiseEvent(e);
            return e;
        }
    });

    [Fact]
    public void AMermaidCardInTheSourceView_IsNotDrawnBeforeAClick() => ElementScreen.OnUi(async () =>
    {
        await using SqliteBoardFixture fixture = await SqliteBoardFixture.CreateAsync();
        await fixture.LoadPadAsync("Pad", id => CanvasItem.Create(
            id, CanvasItemType.Mermaid, "Flow", CanvasRect.Create(0, 0, 300, 200), StorageMode.Inline, DateTimeOffset.UnixEpoch, """{"source":"graph TD; A-->B","viewMode":"Source"}"""));
        MermaidElementViewModel card = Assert.IsType<MermaidElementViewModel>(fixture.Board.Items.Single());
        int drawn = 0;
        card.UseRenderer((_, _, _, _) =>
        {
            drawn++;
            return Task.FromResult(Maswadda.App.Services.MermaidRenderResult.Failure("test"));
        });
        CanvasItem changed = CanvasItemCopy.Clone(card.Model);
        changed.UpdateText("""{"source":"graph TD; A-->C","viewMode":"Source"}""", DateTimeOffset.UnixEpoch);
        fixture.Board.MirrorOthers(new CanvasChangeSet("Shared", [], [changed], [], []));
        await card.CaptureExportImageAsync(default);
        await Task.Delay(700);
        Assert.Equal(0, drawn);
        card.SetViewModeCommand.Execute("Preview");
        await ShareFixture.Until(() => drawn == 1, "the click did not draw it");
    });

    private static CanvasItemViewModel Shown(SharedPadViewModel view, string title) => view.Board.Items.First(i => i.Title == title);

    private static async Task SavedAsync(SharedPadViewModel view)
    {
        await Task.Delay(30);
        await ShareFixture.Until(() => view.UnsavedText is null, "it was not saved");
        await Task.Delay(30);
    }

    private static async Task<SharedPadViewModel> EnterAsync(ShareFixture owner, Action<string>? copyText = null, IDialogService? dialogs = null)
    {
        owner.Share.AskFirst = false;
        owner.Share.NewPeopleGet = ShareRight.Control;
        var view = new SharedPadViewModel(
            new PadVisit(new TcpShareTransport(), owner.Share.Link, "Sara", NullLogger.Instance, ShareFixture.Quick), new SharedPadViewTests.DispatcherBus(), new InMemorySettingsService(),
            new FakeDateTimeProvider(), Path.Combine(owner.Root, "Guest"), copyText: copyText, dialogs: dialogs);
        view.Start();
        await ShareFixture.Until(() => view.MayEdit, "the guest did not get control");
        return view;
    }

    /// <summary>A board as the app builds it, over the owner's database.</summary>
    private static BoardViewModel NewBoard(ShareFixture owner, IUiDeliveryBus bus, INotificationCenter notifications)
    {
        IServiceProvider p = owner.Services;
        var vault = p.GetRequiredService<IVaultStorageService>();
        var operations = p.GetRequiredService<IOperationTracker>();
        var settings = new InMemorySettingsService();
        var shell = new FakeShellLauncher();
        return new BoardViewModel(
            new Maswadda.Application.Services.BoardWorkspaceService(owner.Boards, owner.Items, owner.Lines, vault, owner.Clock, NullLogger<Maswadda.Application.Services.BoardWorkspaceService>.Instance, operations),
            new Maswadda.Application.Services.ItemCaptureService(owner.Items, owner.Lines, vault, new FakeClipboardPort(), owner.Clock, NullLogger<Maswadda.Application.Services.ItemCaptureService>.Instance, operations),
            new Maswadda.Application.Services.SpatialSelectionService(owner.Items, owner.Lines, vault, owner.Clock, operations),
            vault, shell, owner.Clock, settings, operations, bus, notifications,
            new QuickPreviewViewModel(new Maswadda.Application.Services.QuickPreviewResolver(vault), shell, settings, bus, notifications, NullLogger<QuickPreviewViewModel>.Instance),
            NullLogger<BoardViewModel>.Instance, cardGraph: p.GetRequiredService<ICardGraphRewriter>(), history: p.GetRequiredService<ICanvasChangeHistory>());
    }
}
