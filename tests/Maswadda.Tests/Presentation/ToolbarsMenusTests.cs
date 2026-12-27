using System.Windows.Input;
using Maswadda.Ai.Idrak.Extras;
using Maswadda.App.Actions;
using Maswadda.App.Settings;
using Maswadda.App.ViewModels;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Search;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Tests.TestDoubles;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Maswadda.Tests.Presentation;

/// <summary>
/// Wave 2 B1: the popover / context-menu split, Copy formats, the ONE per-pad undo history, the shortcut catalog and
/// Quick Open (grouping, ranking, snippets, empty state).
/// </summary>
[Trait("Category", "Presentation")]
public sealed class ToolbarsMenusTests
{
    // ------------------------------------------------------------------ menu split

    [Fact]
    public void Layout_PutsEachActionInOnePlace_AndGathersAiUnderOneIdrakEntry()
    {
        const ActionPlacement Both = ActionPlacement.Menus | ActionPlacement.CommandPalette;
        var list = new ActionList()
            .Add(new ActionDescriptor("card.fold", "Fold") { Group = ActionGroups.Card, Placement = Both })
            .Add(new ActionDescriptor("card.rename", "Rename") { Group = ActionGroups.Open, Placement = Both })
            .Add(new ActionDescriptor("format.bold", "Bold") { Group = ActionGroups.Format, Placement = Both })
            .Add(new ActionDescriptor("thing.option", "Option") { Group = ActionGroups.Element, Placement = Both })
            .Add(new ActionDescriptor("card.front", "Front") { Group = ActionGroups.Arrange, Placement = Both })
            .Add(new ActionDescriptor("card.delete", "Delete") { Group = ActionGroups.Danger, Placement = Both })
            .Add(new ActionDescriptor("card.openExternal", "Open") { Group = ActionGroups.Open, Placement = Both })
            .Add(new ActionDescriptor("ai.summarize", "Summarize") { Group = ActionGroups.Ai, Placement = Both, RequiresAi = true })
            .Add(new ActionDescriptor("code.check", "Check syntax") { Group = ActionGroups.Ai, Placement = Both })
            .Add(new ActionDescriptor("menu.only", "Menu only") { Group = ActionGroups.Card, Placement = ActionPlacement.ContextMenu });

        IReadOnlyList<ActionDescriptor> on = CardActionLayout.Arrange(list.Build(), primaryActionId: "card.openExternal", isAiEnabled: true);
        string[] popover = Ids(on, ActionPlacement.Popover);
        string[] menu = Ids(on, ActionPlacement.ContextMenu);

        Assert.Equal(["card.openExternal", "card.fold", "thing.option", "format.bold", CardActionLayout.IdrakMenuId, "code.check"], popover);
        Assert.Equal(["card.rename", "menu.only", "card.front", "card.delete"], menu);
        AssertNoActionInBoth(on);
        ActionDescriptor idrak = on.Single(a => a.Id == CardActionLayout.IdrakMenuId);
        Assert.Equal("ai.summarize", Assert.Single(idrak.Children).Id);
        Assert.Contains(on, a => a.Id == "ai.summarize" && a.Placement == ActionPlacement.CommandPalette);

        // AI off: no Idrak entry anywhere, the AI action only stays out of the menus.
        IReadOnlyList<ActionDescriptor> off = CardActionLayout.Arrange(list.Build(), "card.openExternal", isAiEnabled: false);
        Assert.DoesNotContain(off, a => a.Id == CardActionLayout.IdrakMenuId);
        Assert.DoesNotContain("ai.summarize", Ids(off, ActionPlacement.Menus));
    }

    [Fact]
    public async Task EveryElement_SplitsItsActions_WithNoActionInBothMenus()
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        Board pad = await h.CreatePadAsync("Split");
        await h.Main.InitializeAsync();
        await h.Main.OpenPadAsync(pad.Id);
        BoardViewModel board = h.Board;
        await board.CreateElementAtAsync(CanvasItemType.Text, 0, 0, "Note", "hello", enterEditMode: false);
        await board.CreateElementAtAsync(CanvasItemType.Code, 400, 0, "Code", "int x;", codeLanguage: "csharp", enterEditMode: false);
        await board.CreateElementAtAsync(CanvasItemType.BulletList, 0, 300, "List", "a\nb", enterEditMode: false);
        await board.CreateElementAtAsync(CanvasItemType.TaskList, 400, 300, "Tasks", "[ ] a\n[x] b", enterEditMode: false);
        await board.CreateElementAtAsync(CanvasItemType.Link, 800, 0, "Docs", "https://example.com", enterEditMode: false);

        foreach (CanvasItemViewModel card in board.Items)
        {
            board.SelectItem(card, additive: false);
            IReadOnlyList<ActionDescriptor> actions = card.GetActions(board.CreateActionContext());
            AssertNoActionInBoth(actions);

            string[] popover = Ids(actions, ActionPlacement.Popover);
            string[] menu = Ids(actions, ActionPlacement.ContextMenu);
            IReadOnlyList<ActionDescriptor> buttons = CardActionLayout.GroupForPopover(
                card.GetActions(board.CreateActionContext(), ActionPlacement.Popover), card.GetPrimaryAction(board.CreateActionContext())?.Id);
            IReadOnlyList<ActionDescriptor> entries = CardActionLayout.GroupForContextMenu(card.GetActions(board.CreateActionContext(), ActionPlacement.ContextMenu));
            Assert.True(buttons.Count <= 11, $"{card.ItemType}: {buttons.Count} popover controls");
            Assert.True(entries.Count <= 11, $"{card.ItemType}: {entries.Count} menu entries");
            Assert.Equal(popover.Order(), Flat(buttons, popover).Order()); // grouping loses and repeats nothing
            Assert.Equal(menu.Order(), Flat(entries, menu).Order());
            Assert.Equal("card.delete", entries[^1].Id);
            Assert.Contains("card.fold", popover);
            Assert.Contains("card.task", popover);
            Assert.Contains("card.connect", popover);
            Assert.Contains("card.react", popover);
            Assert.Contains("format.background", popover);
            Assert.Contains("card.rename", menu);
            Assert.Contains("edit.copy", menu);
            Assert.Contains("edit.duplicate", menu);
            Assert.Contains("edit.moveToPad", menu);
            Assert.Contains("card.front", menu);
            Assert.Equal("card.delete", menu[^1]);
            Assert.DoesNotContain("card.delete", popover);
            Assert.DoesNotContain("card.rename", popover);
            Assert.DoesNotContain(actions, a => a.RequiresAi && (a.Placement & ActionPlacement.Menus) != 0);
        }

        Assert.Contains(ConversionActionsIds(board), id => id == "convert.to");
    }

    // ------------------------------------------------------------------ copy formats

    [Fact]
    public async Task Copy_GivesPlainTextOrMarkdownPerElement_AndArabicCopiesOnlyForRtlText()
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        Board pad = await h.CreatePadAsync("Copy");
        await h.Main.InitializeAsync();
        await h.Main.OpenPadAsync(pad.Id);
        BoardViewModel board = h.Board;

        CanvasItemViewModel code = (await board.CreateElementAtAsync(CanvasItemType.Code, 0, 0, "Snippet", "int x = 1;", codeLanguage: "csharp", enterEditMode: false))!;
        CanvasItemViewModel tasks = (await board.CreateElementAtAsync(CanvasItemType.TaskList, 0, 300, "Todo", "[ ] buy\n[x] call", enterEditMode: false))!;
        CanvasItemViewModel link = (await board.CreateElementAtAsync(CanvasItemType.Link, 0, 600, "Docs", "https://example.com/docs", enterEditMode: false))!;
        CanvasItemViewModel arabic = (await board.CreateTextNoteWithContentAsync(0, 900, "ملاحظة", "مرحبا بالعالم"))!;

        board.SelectItem(code, additive: false);
        Assert.Equal("int x = 1;", board.BuildCopyText(CardCopyFormat.Plain));
        Assert.Contains("```csharp", board.BuildCopyText(CardCopyFormat.Markdown));
        board.CopyFormattedCommand.Execute(null);
        Assert.Contains("```csharp", h.Clipboard.LastSetText);

        board.SelectItem(tasks, additive: false);
        string taskMarkdown = board.BuildCopyText(CardCopyFormat.Markdown);
        Assert.Contains("- [ ] buy", taskMarkdown);
        Assert.Contains("- [x] call", taskMarkdown);

        board.SelectItem(link, additive: false);
        Assert.Contains("](https://example.com/docs)", board.BuildCopyText(CardCopyFormat.Markdown));
        Assert.DoesNotContain(CopyChoices(board, link), id => id == "edit.copy.bidi");

        board.SelectItem(arabic, additive: false);
        Assert.Contains("edit.copy.bidi", CopyChoices(board, arabic));
        Assert.Contains("edit.copy.preshaped", CopyChoices(board, arabic));

        // Ctrl+C / Ctrl+Shift+C on a selected card (not typing) copy; typing keeps Ctrl+C for the text box.
        Assert.True(h.Main.TryRunShortcut(Key.C, ModifierKeys.Control, isTyping: false, inCardEditor: false));
        Assert.Equal("مرحبا بالعالم", h.Clipboard.LastSetText);
        Assert.False(h.Main.TryRunShortcut(Key.C, ModifierKeys.Control, isTyping: true, inCardEditor: true));
    }

    // ------------------------------------------------------------------ undo / redo

    [Fact]
    public async Task EveryCardOperation_UndoesAndRedoesExactly_OnThePadsOwnHistory()
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        Board pad = await h.CreatePadAsync("Undo");
        Board other = await h.CreatePadAsync("Other");
        await h.Main.InitializeAsync();
        await h.Main.OpenPadAsync(pad.Id);
        BoardViewModel board = h.Board;

        string empty = await Describe(h, pad.Id);
        CanvasItemViewModel card = (await board.CreateTextNoteWithContentAsync(10, 10, "First", "body"))!;
        await AssertUndoRedo(h, board, pad.Id, empty, "create");

        board.SelectItem(board.Items.Single(), additive: false);
        card = board.Items.Single();
        await Step(h, board, pad.Id, "move", async () =>
        {
            card.UpdatePositionFromDrag(300, 200, h.Clock.UtcNow);
            await board.SaveMovedItemsAsync([card]);
        });
        await Step(h, board, pad.Id, "resize", async () =>
        {
            card = board.Items.Single();
            card.UpdateBoundsFromResize(card.X, card.Y, 420, 260, h.Clock.UtcNow);
            await board.SaveResizedItemAsync(card);
        });
        await Step(h, board, pad.Id, "style", () => Run(board.SetPrimaryBackgroundColorCommand, "#FEF3C7"));
        await Step(h, board, pad.Id, "bold", () => Run(board.TogglePrimaryBoldCommand, null));
        await Step(h, board, pad.Id, "fold", () => Run(board.TogglePrimaryFoldCommand, null));
        await Step(h, board, pad.Id, "task", () => Run(board.TogglePrimaryTaskCommand, null));
        await Step(h, board, pad.Id, "reaction (card metadata, like frameless)", () => Run(board.Items.Single().AddReactionCommand, "👍"));
        await Step(h, board, pad.Id, "delete", () => Run(board.DeleteSelectedCommand, null));

        // The other pad has its own (empty) history.
        Assert.True(board.CanUndo);
        await h.Main.OpenPadAsync(other.Id);
        Assert.False(board.CanUndo);
        await h.Main.OpenPadAsync(pad.Id);
        Assert.True(board.CanUndo);
    }

    [Fact]
    public async Task Delete_KeepsTheVaultFile_UntilTheUndoStepExpires()
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        Board pad = await h.CreatePadAsync("Files");
        await h.Main.InitializeAsync();
        await h.Main.OpenPadAsync(pad.Id);
        BoardViewModel board = h.Board;

        string relative = await h.Vault.SaveBytesAsync(pad.Id, ".png", [1, 2, 3]);
        CanvasItem image = CanvasItem.Create(pad.Id, CanvasItemType.Image, "Photo", Maswadda.Domain.ValueObjects.CanvasRect.Create(0, 0, 200, 150),
            StorageMode.VaultManaged, h.Clock.UtcNow, filePath: relative, originalFileName: "photo.png");
        await h.Items.SaveAsync(image);
        board.LoadSnapshot((await h.Workspace.LoadBoardAsync(pad.Id))!);

        board.SelectItem(board.Items.Single(), additive: false);
        await Run(board.DeleteSelectedCommand, null);
        Assert.Empty(board.Items);
        Assert.True(h.Vault.FileExists(relative), "the file stays while Ctrl+Z can bring the card back");

        Assert.True(await board.UndoAsync());
        Assert.Single(board.Items);
        Assert.True(await board.RedoAsync());
        Assert.True(h.Vault.FileExists(relative));

        await h.History.ExpireAllAsync();
        Assert.False(h.Vault.FileExists(relative), "the step expired, so the deleted card's file is released");
    }

    [Fact]
    public async Task Closing_RemovesDeletedCardFiles_AndKeepsFilesStillOnACard()
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        Board pad = await h.CreatePadAsync("Files");
        await h.Main.InitializeAsync();
        await h.Main.OpenPadAsync(pad.Id);
        BoardViewModel board = h.Board;

        CanvasItem File(string title, string path) => CanvasItem.Create(pad.Id, CanvasItemType.File, title,
            Maswadda.Domain.ValueObjects.CanvasRect.Create(0, 0, 200, 150), StorageMode.VaultManaged, h.Clock.UtcNow, filePath: path, originalFileName: title);
        string deleted = await h.Vault.SaveBytesAsync(pad.Id, ".bin", [1]);
        string restored = await h.Vault.SaveBytesAsync(pad.Id, ".bin", [2]);
        string shared = await h.Vault.SaveBytesAsync(pad.Id, ".bin", [3]);
        await h.Items.SaveBatchAsync([File("deleted", deleted), File("restored", restored), File("shared", shared), File("shared copy", shared)]);
        board.LoadSnapshot((await h.Workspace.LoadBoardAsync(pad.Id))!);

        foreach (string title in new[] { "deleted", "shared", "restored" })
        {
            board.SelectItem(board.Items.Single(i => i.Title == title), additive: false);
            await Run(board.DeleteSelectedCommand, null);
        }

        Assert.True(await board.UndoAsync()); // "restored" comes back
        Assert.True(h.Vault.FileExists(deleted), "the file stays while the app is open");

        await h.Main.PrepareForCloseAsync();

        Assert.False(h.Vault.FileExists(deleted));
        Assert.True(h.Vault.FileExists(restored), "the card came back, so its file stays");
        Assert.True(h.Vault.FileExists(shared), "another card still uses the file");
    }

    [Fact]
    public async Task ExpiredStep_RetriesAFileThatIsBrieflyInUse()
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        Board pad = await h.CreatePadAsync("Files");
        string path = await h.Vault.SaveBytesAsync(pad.Id, ".bin", [1, 2, 3]);
        CanvasItem card = CanvasItem.Create(pad.Id, CanvasItemType.File, "Busy", Maswadda.Domain.ValueObjects.CanvasRect.Create(0, 0, 200, 150),
            StorageMode.VaultManaged, h.Clock.UtcNow, filePath: path, originalFileName: "busy.bin");
        h.History.Record(new CanvasChangeSet("Delete", [card], [], [], []));

        Task expire;
        using (new FileStream(h.Vault.ResolveAbsolutePath(path), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            expire = h.History.ExpireAllAsync();
            await Task.Delay(100);
            Assert.False(expire.IsCompleted, "it waits for the file instead of giving up");
            Assert.True(h.Vault.FileExists(path));
        }

        await expire;
        Assert.False(h.Vault.FileExists(path));
    }

    [Fact]
    public async Task Duplicate_And_MoveToPad_AreUndoable()
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        Board pad = await h.CreatePadAsync("Source");
        Board target = await h.CreatePadAsync("Target");
        await h.Main.InitializeAsync();
        await h.Main.OpenPadAsync(pad.Id);
        BoardViewModel board = h.Board;
        CanvasItemViewModel card = (await board.CreateTextNoteWithContentAsync(0, 0, "Card", "text"))!;

        board.SelectItem(card, additive: false);
        Assert.True(h.Main.TryRunShortcut(Key.D, ModifierKeys.Control, isTyping: false, inCardEditor: false));
        await WaitFor(() => board.Items.Count == 2);
        Assert.True(await board.UndoAsync());
        Assert.Single(board.Items);

        board.SelectItem(board.Items.Single(), additive: false);
        await Run(board.MoveSelectedToPadCommand, target.Id);
        Assert.Empty(board.Items);
        Assert.Single(await h.Items.GetByBoardIdAsync(target.Id));
        Assert.True(await board.UndoAsync());
        Assert.Single(board.Items);
        Assert.Empty(await h.Items.GetByBoardIdAsync(target.Id));
    }

    // ------------------------------------------------------------------ shortcuts

    [Fact]
    public void Shortcuts_FollowTheTypingRules()
    {
        Assert.Equal(ShortcutCatalog.Bold, Resolve(Key.B, ModifierKeys.Control, typing: true, cardEditor: true));
        Assert.Null(Resolve(Key.B, ModifierKeys.Control, typing: true, cardEditor: false)); // Quick Open box, settings search
        Assert.Equal(ShortcutCatalog.Bold, Resolve(Key.B, ModifierKeys.Control, typing: false, selection: true));
        Assert.Null(Resolve(Key.E, ModifierKeys.Control, typing: true, cardEditor: true));     // no export while typing
        Assert.Equal(ShortcutCatalog.Export, Resolve(Key.E, ModifierKeys.Control));
        Assert.Equal(ShortcutCatalog.Theme, Resolve(Key.T, ModifierKeys.Alt));                 // Alt+T works
        Assert.Equal(ShortcutCatalog.CommandPalette, Resolve(Key.K, ModifierKeys.Control, typing: true));
        Assert.Equal(ShortcutCatalog.Redo, Resolve(Key.Z, ModifierKeys.Control | ModifierKeys.Shift));
        Assert.Null(Resolve(Key.Z, ModifierKeys.Control, typing: true));                       // the text box's own undo
        Assert.Null(Resolve(Key.C, ModifierKeys.Control));                                     // nothing selected
        Assert.Equal(ShortcutCatalog.Sidebar, Resolve(Key.Oem5, ModifierKeys.Control));        // the sidebar left Ctrl+B

        // No two dispatched shortcuts share a key.
        var keys = ShortcutCatalog.All.Where(s => s.IsDispatched)
            .SelectMany(s => s.Alternates.Prepend((s.Key, s.Modifiers)).Select(k => (k, s.Id)))
            .GroupBy(t => t.k)
            .Where(g => g.Select(t => t.Id).Distinct().Count() > 1)
            .ToList();
        Assert.Empty(keys);

        // Settings › Shortcuts is the same list.
        Assert.Equal(ShortcutCatalog.All.Count, SettingsCatalog.Shortcuts.Count);
        Assert.Contains(SettingsCatalog.Shortcuts, s => s.Keys == "Ctrl+Shift+C");
    }

    [Fact]
    public async Task EveryDispatchedShortcut_HasACommand_AndThePaletteShowsItsKeys()
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        await h.CreatePadAsync("Pad");
        await h.Main.InitializeAsync();

        foreach (ShortcutDefinition shortcut in ShortcutCatalog.All.Where(s => s.IsDispatched))
        {
            Assert.NotNull(h.Main.CommandForShortcut(shortcut.Id));
        }

        IReadOnlyList<ActionDescriptor> palette = h.Main.BuildCommandActions();
        Assert.Contains(palette, a => a.Id == ShortcutCatalog.Duplicate && a.Shortcut == "Ctrl+D");
        Assert.Contains(palette, a => a.Id == ShortcutCatalog.ReopenTab && a.Shortcut == "Ctrl+Shift+T");
        Assert.Contains(palette, a => a.Id == ShortcutCatalog.NextTab);
        Assert.Contains(palette, a => a.Id.StartsWith("tab.goTo.", StringComparison.Ordinal));
        Assert.Contains(palette, a => a.Id == "text.placeholder.ar");
        Assert.Equal(palette.Count, palette.Select(a => a.Id).Distinct().Count());
    }

    // ------------------------------------------------------------------ Quick Open

    [Fact]
    public async Task QuickOpen_GroupsAndRanks_WithArabicRomanizedAndTypoTolerantMatches()
    {
        QuickOpenViewModel quickOpen = CreateQuickOpen();
        quickOpen.Open(Catalog());

        // Empty query: recent pads, pinned pads and recent cards, never an empty list.
        Assert.Equal([QuickOpenViewModel.RecentPadsGroup, QuickOpenViewModel.PinnedPadsGroup, QuickOpenViewModel.RecentCardsGroup],
            quickOpen.FilteredEntries.Select(e => e.Group).Distinct().ToArray());

        quickOpen.Query = "report";
        await quickOpen.PendingSearch;
        Assert.Equal([QuickOpenViewModel.PadsGroup, QuickOpenViewModel.CardsGroup, QuickOpenViewModel.CommandsGroup],
            quickOpen.FilteredEntries.Select(e => e.Group).Distinct().ToArray());
        List<QuickOpenEntry> cards = quickOpen.FilteredEntries.Where(e => e.Group == QuickOpenViewModel.CardsGroup).ToList();
        Assert.Equal("Report draft", cards[0].Title);                 // title hit before a content hit
        Assert.Equal("Notes", cards[1].Title);
        Assert.Equal("report", cards[1].Snippet!.Match, ignoreCase: true); // highlighted snippet from the content
        Assert.Equal("Report", cards[0].TitleParts.Match);

        quickOpen.Query = "taqrir";                                  // romanized Arabic finds تقرير
        await quickOpen.PendingSearch;
        Assert.Contains(quickOpen.FilteredEntries, e => e.Title == "تقرير الربع");

        quickOpen.Query = "recieve";                                 // typo
        await quickOpen.PendingSearch;
        Assert.Contains(quickOpen.FilteredEntries, e => e.Title == "Receive goods");

        quickOpen.Query = "grid snap";                               // settings are searchable too
        await quickOpen.PendingSearch;
        Assert.Contains(quickOpen.FilteredEntries, e => e.Group == QuickOpenViewModel.SettingsGroup);

        quickOpen.Query = ">theme";                                  // commands only
        await quickOpen.PendingSearch;
        Assert.All(quickOpen.FilteredEntries, e => Assert.Equal(QuickOpenViewModel.CommandsGroup, e.Group));
        Assert.NotEmpty(quickOpen.FilteredEntries);

        quickOpen.Query = "zzqxv";
        await quickOpen.PendingSearch;
        Assert.Empty(quickOpen.FilteredEntries);
        Assert.True(quickOpen.IsEmptyResult);
        Assert.Contains("zzqxv", quickOpen.EmptyStateText);
    }

    [Fact]
    public async Task QuickOpen_OpensPadsCardsAndSettings()
    {
        QuickOpenPad? opened = null;
        SearchableCard? openedCard = null;
        QuickOpenSetting? openedSetting = null;
        QuickOpenViewModel quickOpen = CreateQuickOpen();
        quickOpen.Open(Catalog(p => opened = p, c => openedCard = c, s => openedSetting = s));

        quickOpen.Query = "Quarter";
        await quickOpen.PendingSearch;
        quickOpen.ExecuteEntry(quickOpen.FilteredEntries.First(e => e.Group == QuickOpenViewModel.PadsGroup));
        Assert.Equal("Quarter plan", opened?.Title);

        quickOpen.Open(Catalog(p => opened = p, c => openedCard = c, s => openedSetting = s));
        quickOpen.Query = "goods";
        await quickOpen.PendingSearch;
        quickOpen.ExecuteEntry(quickOpen.FilteredEntries.First(e => e.Group == QuickOpenViewModel.CardsGroup));
        Assert.Equal("Receive goods", openedCard?.Title);

        quickOpen.Open(Catalog(p => opened = p, c => openedCard = c, s => openedSetting = s));
        quickOpen.Query = "snap";
        await quickOpen.PendingSearch;
        quickOpen.ExecuteEntry(quickOpen.FilteredEntries.First(e => e.Group == QuickOpenViewModel.SettingsGroup));
        Assert.Equal("GridSize", openedSetting?.Key);
    }

    [Fact]
    public async Task QuickOpen_StartsSearchByMeaning_AndShowsTheWordMatchesFirst()
    {
        var meaning = new FirstMeaningSearch();
        var matcher = new IdrakTextSearchService(NullLogger<IdrakTextSearchService>.Instance);
        QuickOpenViewModel quickOpen = CreateQuickOpen(new HybridCardSearchProvider(meaning, new KeywordCardSearchProvider(matcher)));
        QuickOpenCatalog catalog = Catalog();
        meaning.Finds = catalog.OpenPadCards[0]; // "Notes" holds no word of the query
        quickOpen.Open(catalog);

        quickOpen.Query = "draft";
        await WaitFor(() => meaning.Asked && quickOpen.FilteredEntries.Any(e => e.Title == "Report draft") && quickOpen.FilteredEntries.All(e => e.Title != "Notes")); // before the search every card is listed
        Assert.DoesNotContain(quickOpen.FilteredEntries, e => e.Title == "Notes");
        QuickOpenEntry chosen = quickOpen.FilteredEntries[^1];
        quickOpen.SelectedEntry = chosen;

        meaning.Loaded.SetResult();
        await quickOpen.PendingSearch;
        Assert.Equal(["Report draft", "Notes"], quickOpen.FilteredEntries.Where(e => e.Group == QuickOpenViewModel.CardsGroup).Select(e => e.Title));
        Assert.Same(chosen, quickOpen.SelectedEntry);
        Assert.False(quickOpen.IsSearching);
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>Search by meaning before its first search: the status says keywords only until the model is loaded.</summary>
    private sealed class FirstMeaningSearch : IHybridSearchPort
    {
        public SearchableCard? Finds { get; set; }

        public bool Asked { get; private set; }

        public TaskCompletionSource Loaded { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public HybridSearchStatus Status { get; } = new(0, HybridSearchMode.KeywordOnly, null, null, false);

        public event Action<HybridSearchStatus>? StatusChanged
        {
            add { }
            remove { }
        }

        public async Task<HybridSearchResult> SearchAsync(string query, int top = 20, Guid? boardId = null, CancellationToken ct = default)
        {
            Asked = true;
            await Loaded.Task.WaitAsync(ct);
            return new HybridSearchResult([new HybridSearchHit(Finds!.BoardId, Finds.Id, Finds.ItemType, Finds.Title, string.Empty, 1, null, 1)], HybridSearchMode.Hybrid, null);
        }

        public Task RebuildAsync(CancellationToken ct = default) => Task.CompletedTask;
    }

    private static QuickOpenViewModel CreateQuickOpen(ICardSearchProvider? cardSearch = null)
    {
        var bus = new SynchronousUiDeliveryBus();
        var matcher = new IdrakTextSearchService(NullLogger<IdrakTextSearchService>.Instance);
        var notifications = new NotificationCenterViewModel(bus, new FakeClipboardPort(), new FakeDateTimeProvider(), new InMemorySettingsService(),
            NullLogger<NotificationCenterViewModel>.Instance);
        return new QuickOpenViewModel(notifications, ask: null, matcher: matcher, cardSearch: cardSearch);
    }

    private static QuickOpenCatalog Catalog(
        Action<QuickOpenPad>? openPad = null,
        Action<SearchableCard>? openCard = null,
        Action<QuickOpenSetting>? openSetting = null)
    {
        DateTimeOffset now = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);
        Guid padA = Guid.NewGuid(), padB = Guid.NewGuid();
        SearchableCard Card(string title, string body, Guid padId, int minutesAgo, bool open) =>
            new(Guid.NewGuid(), padId, open ? "Work" : "Archive", title, body, "NOTE", CanvasItemType.Text, now.AddMinutes(-minutesAgo), open);
        return new QuickOpenCatalog
        {
            Pads =
            [
                new QuickOpenPad(padA, "Work", false, null, now, true),
                new QuickOpenPad(padB, "Quarter plan", true, "Planning", now.AddDays(-1), false),
                new QuickOpenPad(Guid.NewGuid(), "Report pad", false, null, now.AddDays(-2), false)
            ],
            OpenPadCards =
            [
                Card("Notes", "first line\nwe should write the report on friday", padA, 5, true),
                Card("Report draft", "intro", padA, 10, true)
            ],
            LoadOtherCards = _ => Task.FromResult<IReadOnlyList<SearchableCard>>(
            [
                Card("تقرير الربع", "ملخص", padB, 60, false),
                Card("Receive goods", "warehouse", padB, 120, false)
            ]),
            Commands =
            [
                new ActionDescriptor("app.theme", "Next theme (Light, Dark, Dracula)", new RelayCommand(() => { })) { Group = "Navigation", Shortcut = "Alt+T" },
                new ActionDescriptor("pad.export", "Export the pad as a PNG image", new RelayCommand(() => { })) { Group = "View", Shortcut = "Ctrl+E" },
                new ActionDescriptor("report.open", "Open the report wizard", new RelayCommand(() => { })) { Group = "App" }
            ],
            Settings = [new QuickOpenSetting("GridSize", "Snap grid size", "Canvas", "Distance between snap points", ["grid", "snap"])],
            OpenPad = openPad,
            OpenCard = openCard,
            OpenSetting = openSetting
        };
    }

    private static string? Resolve(Key key, ModifierKeys modifiers, bool typing = false, bool cardEditor = false, bool selection = false) =>
        ShortcutCatalog.Resolve(key, modifiers, typing, cardEditor, selection)?.Id;

    /// <summary>The ids of <paramref name="wanted"/> found at the top or one level down, as often as they are there.</summary>
    private static IEnumerable<string> Flat(IReadOnlyList<ActionDescriptor> grouped, string[] wanted) =>
        grouped.SelectMany(a => a.Children.Append(a)).Select(a => a.Id).Where(wanted.Contains);

    [Fact]
    public void Grouping_PutsCodeAndStudyActionsInSubmenus_AndLeavesAGroupOfOneAsAPlainEntry()
    {
        ActionDescriptor Of(string id, string group) => new(id, id) { Group = group };

        IReadOnlyList<ActionDescriptor> menu = CardActionLayout.GroupForContextMenu(
        [
            Of("card.rename", ActionGroups.Open), Of("card.reveal", ActionGroups.Open), Of("checker.check", ActionGroups.Code),
            Of("claudeCode.send", ActionGroups.Code), Of("edit.duplicate", ActionGroups.Edit), Of("card.front", ActionGroups.Arrange),
            Of("other", "Unknown"), Of("card.delete", ActionGroups.Danger)
        ]);

        Assert.Equal(["card.rename", "card.reveal", "edit.duplicate", "menu.code", "card.front", "other", "card.delete"], menu.Select(a => a.Id));
        Assert.Equal(["checker.check", "claudeCode.send"], menu.Single(a => a.Id == "menu.code").Children.Select(a => a.Id));
    }

    [Fact]
    public void PopoverGrouping_KeepsThePrimaryActionAndIdrakAsButtons_AndGifsInReact()
    {
        ActionDescriptor Of(string id, string group) => new(id, id) { Group = group };

        IReadOnlyList<ActionDescriptor> popover = CardActionLayout.GroupForPopover(
        [
            Of("card.react", ActionGroups.Card) with { Children = [Of("like", "Quick")] }, Of("card.reactGif", ActionGroups.Card),
            Of("thing.run", ActionGroups.Element), Of("thing.a", ActionGroups.Element), Of("thing.b", ActionGroups.Ai),
            Of("format.bold", ActionGroups.Format), Of("card.direction", ActionGroups.Format),
            Of("format.border", ActionGroups.Format) with { Presentation = ActionPresentation.ColorPicker },
            Of("format.accent", ActionGroups.Format) with { Presentation = ActionPresentation.ColorPicker },
            Of(CardActionLayout.IdrakMenuId, ActionGroups.Ai)
        ], primaryActionId: "thing.run");

        Assert.Equal(["card.react", "thing.run", "popover.tools", "popover.text", "popover.colours", CardActionLayout.IdrakMenuId], popover.Select(a => a.Id));
        Assert.Equal(["like", "card.reactGif"], popover[0].Children.Select(a => a.Id));
        Assert.Equal(["thing.a", "thing.b"], popover[2].Children.Select(a => a.Id));
        Assert.Equal(["format.border", "format.accent"], popover[4].Children.Select(a => a.Id));
    }

    private static string[] Ids(IEnumerable<ActionDescriptor> actions, ActionPlacement placement) =>
        actions.Where(a => (a.Placement & placement) != 0).Select(a => a.Id).ToArray();

    private static void AssertNoActionInBoth(IEnumerable<ActionDescriptor> actions)
    {
        foreach (ActionDescriptor action in actions)
        {
            Assert.False(
                (action.Placement & ActionPlacement.Popover) != 0 && (action.Placement & ActionPlacement.ContextMenu) != 0,
                $"{action.Id} is in both the popover and the context menu");
        }
    }

    private static IReadOnlyList<string> ConversionActionsIds(BoardViewModel board)
    {
        board.SelectItem(board.Items.First(i => i.ItemType == CanvasItemType.Text), additive: false);
        return board.Items.First(i => i.ItemType == CanvasItemType.Text).GetActions(board.CreateActionContext(), ActionPlacement.ContextMenu)
            .Select(a => a.Id).ToList();
    }

    private static IReadOnlyList<string> CopyChoices(BoardViewModel board, CanvasItemViewModel card) =>
        card.GetActions(board.CreateActionContext()).Single(a => a.Id == "edit.copy").Children.Select(c => c.Id).ToList();

    private static async Task Run(ICommand command, object? parameter)
    {
        Assert.True(command.CanExecute(parameter));
        if (command is AsyncRelayCommand async)
        {
            await async.ExecuteAsync(parameter);
        }
        else
        {
            command.Execute(parameter);
        }
    }

    private static async Task Step(PadWorkspaceHarness h, BoardViewModel board, Guid padId, string name, Func<Task> operation)
    {
        string before = await Describe(h, padId);
        await operation();
        await AssertUndoRedo(h, board, padId, before, name);
        if (board.Items.Count > 0)
        {
            board.SelectItem(board.Items.Single(), additive: false);
        }
    }

    private static async Task AssertUndoRedo(PadWorkspaceHarness h, BoardViewModel board, Guid padId, string before, string name)
    {
        string after = await Describe(h, padId);
        Assert.NotEqual(before, after);
        Assert.True(await board.UndoAsync(), $"undo {name}");
        Assert.Equal(before, await Describe(h, padId));
        Assert.Equal(before, DescribeView(board, padId, h), StringComparer.Ordinal);
        Assert.True(await board.RedoAsync(), $"redo {name}");
        Assert.Equal(after, await Describe(h, padId));
    }

    private static async Task<string> Describe(PadWorkspaceHarness h, Guid padId) =>
        string.Join("\n", (await h.Items.GetByBoardIdAsync(padId)).OrderBy(i => i.Id).Select(Line));

    private static string DescribeView(BoardViewModel board, Guid padId, PadWorkspaceHarness h) =>
        string.Join("\n", board.Items.Select(i => i.Model).Where(m => m.BoardId == padId).OrderBy(i => i.Id).Select(Line));

    private static string Line(CanvasItem i) =>
        $"{i.Id}|{i.ItemType}|{i.Title}|{i.TextContent}|{i.Bounds}|{i.BackgroundColor}|{i.IsBold}|{i.IsCollapsed}|{i.IsTask}|{i.IsTaskDone}|{i.Metadata}";

    private static async Task WaitFor(Func<bool> condition)
    {
        for (int i = 0; i < 100 && !condition(); i++)
        {
            await Task.Delay(20);
        }

        Assert.True(condition());
    }
}
