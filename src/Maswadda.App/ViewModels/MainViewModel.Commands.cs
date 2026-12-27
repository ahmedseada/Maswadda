using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.CanvasIntelligence;
using Maswadda.App.Elements;
using Maswadda.App.Services;
using Maswadda.App.Settings;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Documents;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Search;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.ViewModels;

/// <summary>
/// The app's commands in one place: keyboard shortcuts are dispatched from <see cref="ShortcutCatalog"/>, the command
/// palette lists <see cref="BuildCommandActions"/> (each with its keys from the same catalog), and Quick Open searches pads,
/// every card on every pad, those commands and the Settings rows.
/// </summary>
public sealed partial class MainViewModel
{
    // Elements added since the app started, newest first (the top of "Add an element").
    private readonly List<ElementDefinition> _recentElements = [];
    private IPlaceholderTextPort? _placeholderText;
    private Dictionary<string, (ICommand Command, object? Parameter)>? _shortcutCommands;

    /// <summary>Ctrl+Shift+V: paste, then clean the pasted text (Ctrl+Z restores it as pasted).</summary>
    public ICommand PasteCleanCommand { get; private set; } = null!;

    /// <summary>Adds a note with placeholder text (parameter: <see cref="PlaceholderLanguage"/>).</summary>
    public ICommand InsertPlaceholderTextCommand { get; private set; } = null!;

    /// <summary>Switches to the theme given as parameter.</summary>
    public ICommand SetThemeCommand { get; private set; } = null!;

    private void InitializeAppCommands(IPlaceholderTextPort? placeholderText)
    {
        _placeholderText = placeholderText;
        PasteCleanCommand = new AsyncRelayCommand(PasteCleanAtCenterAsync, onError: ex => ReportFault("Paste Clean Text", ex));
        InsertPlaceholderTextCommand = new AsyncRelayCommand<object>(p => InsertPlaceholderTextAsync(p is PlaceholderLanguage l ? l : PlaceholderLanguage.English),
            _ => _placeholderText is not null && Board.HasActiveBoard, ex => ReportFault("Insert Placeholder Text", ex));
        SetThemeCommand = new RelayCommand<object>(p =>
        {
            if (p is AppTheme theme)
            {
                SelectedTheme = theme;
            }
        }, onError: ex => ReportFault("Switch Theme", ex));
    }

    private Dictionary<string, (ICommand Command, object? Parameter)> ShortcutCommands => _shortcutCommands ??= new(StringComparer.Ordinal)
    {
        [ShortcutCatalog.QuickOpen] = (OpenQuickOpenCommand, null),
        [ShortcutCatalog.CommandPalette] = (OpenCommandPaletteCommand, null),
        [ShortcutCatalog.Find] = (FindCommand, null),
        [ShortcutCatalog.AddElement] = (OpenAddElementCommand, null),
        [ShortcutCatalog.Settings] = (Settings.OpenSettingsCommand, null),
        [ShortcutCatalog.Sidebar] = (ToggleSidebarCommand, null),
        [ShortcutCatalog.Theme] = (ToggleThemeCommand, null),
        [ShortcutCatalog.NewNote] = (NewNoteCommand, null),
        [ShortcutCatalog.Paste] = (PasteCommand, null),
        [ShortcutCatalog.PasteClean] = (PasteCleanCommand, null),
        [ShortcutCatalog.SelectAll] = (Board.SelectAllCommand, null),
        [ShortcutCatalog.Rename] = (Board.RenamePrimaryCommand, null),
        [ShortcutCatalog.Delete] = (Board.DeleteSelectedCommand, null),
        [ShortcutCatalog.Copy] = (Board.CopyPlainCommand, null),
        [ShortcutCatalog.CopyFormatted] = (Board.CopyFormattedCommand, null),
        [ShortcutCatalog.Duplicate] = (Board.DuplicateSelectedCommand, null),
        [ShortcutCatalog.Format] = (Board.FormatSelectedCommand, null),
        [ShortcutCatalog.Frameless] = (Board.ToggleSelectedFramelessCommand, null),
        [ShortcutCatalog.Bold] = (Board.TogglePrimaryBoldCommand, null),
        [ShortcutCatalog.Italic] = (Board.TogglePrimaryItalicCommand, null),
        [ShortcutCatalog.ReadAloud] = (Voice?.ReadAloud?.ToggleCommand ?? new RelayCommand(() => { }, () => false), null),
        [ShortcutCatalog.Undo] = (Board.UndoCommand, null),
        [ShortcutCatalog.Redo] = (Board.RedoCommand, null),
        [ShortcutCatalog.Fit] = (Board.FitToContentCommand, null),
        [ShortcutCatalog.FitSelection] = (Board.FitSelectionCommand, null),
        [ShortcutCatalog.ZoomIn] = (Board.ZoomInCommand, null),
        [ShortcutCatalog.ZoomOut] = (Board.ZoomOutCommand, null),
        [ShortcutCatalog.Export] = (ExportBoardPngCommand, null),
        [ShortcutCatalog.Back] = (NavigateBackBoardCommand, null),
        [ShortcutCatalog.Forward] = (NavigateForwardBoardCommand, null),
        [ShortcutCatalog.NextTab] = (NextTabCommand, null),
        [ShortcutCatalog.PreviousTab] = (PreviousTabCommand, null),
        [ShortcutCatalog.CloseTab] = (CloseActiveTabCommand, null),
        [ShortcutCatalog.ReopenTab] = (ReopenClosedTabCommand, null)
    };

    /// <summary>
    /// Extra palette entries of features that build their own (voice input adds "Voice: …" commands); asked each time the
    /// palette opens and listed with the other commands.
    /// </summary>
    public List<Func<IEnumerable<QuickOpenEntry>>> CommandEntryProviders { get; } = [];

    /// <summary>Opens Quick Open with <paramref name="query"/> typed in (voice commands that match no action land here).</summary>
    public void OpenQuickOpenWithQuery(string query) => _ = OpenQuickOpenAsync(commandMode: false, query ?? string.Empty);

    /// <summary>
    /// The palette's commands as Quick Open entries (what voice commands match against): every command descriptor of
    /// <see cref="BuildCommandActions"/> plus the entries of <see cref="CommandEntryProviders"/>.
    /// </summary>
    public IReadOnlyList<QuickOpenEntry> BuildCommandEntries() =>
    [
        .. BuildCommandActions().Select(a => new QuickOpenEntry(QuickOpenKind.Command, "CMD", a.Label, a.Group, a.Shortcut, () => a.TryExecute())
        {
            Group = QuickOpenViewModel.CommandsGroup
        }),
        .. CommandEntryProviders.SelectMany(provider => provider())
    ];

    /// <summary>Runs the shortcut for a key press (see <see cref="ShortcutCatalog.Resolve"/>); true when it was one.</summary>
    public bool TryRunShortcut(Key key, ModifierKeys modifiers, bool isTyping, bool inCardEditor)
    {
        ShortcutDefinition? shortcut = ShortcutCatalog.Resolve(key, modifiers, isTyping, inCardEditor, Board.HasSelection);
        if (shortcut is null || !ShortcutCommands.TryGetValue(shortcut.Id, out (ICommand Command, object? Parameter) binding))
        {
            return false;
        }

        if (binding.Command.CanExecute(binding.Parameter))
        {
            binding.Command.Execute(binding.Parameter);
        }

        return true;
    }

    /// <summary>Ctrl+F: in an open audio/video popup it searches the transcript (C2); everywhere else it opens Quick Open.</summary>
    public ICommand FindCommand => _findCommand ??= new RelayCommand(() =>
    {
        if (!Preview.BeginTranscriptSearch())
        {
            OpenQuickOpenCommand.Execute(null);
        }
    }, onError: ex => ReportFault("Find", ex));

    private ICommand? _findCommand;

    /// <summary>The command bound to a shortcut id (tests and the palette).</summary>
    public ICommand? CommandForShortcut(string id) => ShortcutCommands.TryGetValue(id, out (ICommand Command, object? Parameter) b) ? b.Command : null;

    /// <summary>
    /// Every command of the palette ("&gt;" in Quick Open): app and pad commands with their keys from the shortcut catalog,
    /// "New …" for every element, tab commands, the selected card's actions, organise and the text tools.
    /// </summary>
    public IReadOnlyList<ActionDescriptor> BuildCommandActions()
    {
        var list = new List<ActionDescriptor>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        void Add(string id, string label, ICommand? command, string group, string? toolTip = null, object? parameter = null, string? keysOf = null)
        {
            if (command is null || !seen.Add(id))
            {
                return;
            }

            list.Add(new ActionDescriptor(id, label, command, parameter)
            {
                Group = group,
                ToolTip = toolTip,
                Shortcut = ShortcutCatalog.KeysOf(keysOf ?? id),
                Scope = ActionScope.App,
                Placement = ActionPlacement.CommandPalette | ActionPlacement.QuickOpen
            });
        }

        // History first: the description says what Undo would revert.
        Add(ShortcutCatalog.Undo, Board.History?.UndoDescription is { } undo ? $"Undo: {undo}" : "Undo (nothing to undo on this pad)", Board.UndoCommand, "Edit");
        Add(ShortcutCatalog.Redo, Board.History?.RedoDescription is { } redo ? $"Redo: {redo}" : "Redo (nothing to redo)", Board.RedoCommand, "Edit");

        // Every shortcut that runs a command, labelled as in Settings › Shortcuts.
        foreach (ShortcutDefinition shortcut in ShortcutCatalog.All)
        {
            if (ShortcutCommands.TryGetValue(shortcut.Id, out (ICommand Command, object? Parameter) binding) && shortcut.Id != ShortcutCatalog.Find)
            {
                Add(shortcut.Id, shortcut.Label, binding.Command, shortcut.Section, parameter: binding.Parameter);
            }
        }

        foreach (OpenPadViewModel tab in OpenPads.Take(9))
        {
            int number = OpenPads.IndexOf(tab) + 1;
            Add($"tab.goTo.{number}", $"Go to tab {number}: {tab.Pad.Title}", GoToTabCommand, "Tabs", parameter: number, keysOf: ShortcutCatalog.GoToTab);
        }

        foreach (AppTheme theme in AvailableThemes)
        {
            Add($"app.theme.{theme}", $"Theme: {theme}", SetThemeCommand, "Appearance", $"Switch to the {theme} theme", theme);
        }

        Add("app.elementsToolbar", IsElementsToolbarGrouped ? "Elements toolbar: Free" : "Elements toolbar: Grouped", ToggleElementsToolbarLayoutCommand, "Appearance",
            IsElementsToolbarGrouped ? "Every element in one row" : "One button per group; each opens its list");

        // An element with modes has a command for each, so "New Task List" is found and can be said.
        foreach (ElementDefinition element in ElementSliderEntries.SelectMany(e => e.Modes.Count == 0 ? [e] : e.Modes.Select(ElementRegistry.Default.Get)))
        {
            if (seen.Add($"new.{element.Type}"))
            {
                list.Add(new ActionDescriptor($"new.{element.Type}", $"New {element.DisplayName}", CreateElementCommand, element)
                {
                    Group = "New", ToolTip = element.Description, Shortcut = element.Shortcut, Scope = ActionScope.Canvas,
                    Placement = ActionPlacement.CommandPalette | ActionPlacement.QuickOpen
                });
            }
        }

        Add("pad.new", "New pad", CreateBoardCommand, "Pads", "Create a pad and open it");
        Add("pad.newFolder", "New folder", CreateFolderCommand, "Pads", "Group pads in a sidebar folder");
        Add("pad.foldAll", "Fold every card on this pad", Board.FoldAllCommand, "Pads");
        Add("pad.unfoldAll", "Unfold every card on this pad", Board.UnfoldAllCommand, "Pads");
        Add("pad.clear", "Clear this pad…", Board.ClearPadCommand, "Pads", "Removes every card after a question; Undo brings them back");
        Add("pad.connect", "Connect two cards (mind-map line)", Board.ToggleConnectModeCommand, "Pads", "Click the first card, then the second; Esc cancels");
        Add("pad.studySheet", "Export a study sheet (PNG)", ExportStudySheetCommand, "Pads", "A printable sheet of the pad's titles and text");
        Add("pad.slides", "Slides from this pad…", SlidesCommand, "Pads", "A short slide show of the pad or the selected cards, to change and show full screen (Idrak)");
        Add("pad.tasks", "Open the tasks dashboard", Tasks?.ToggleDrawerCommand, "Pads", "Every task across all pads");
        if (MyWeek is not null)
        {
            Add("pad.myWeek", "My week in one card", MyWeek.MyWeekCommand, "Pads", "Decisions, finished and open tasks and changed cards of the last seven days, with links");
        }

        if (PadOptions is not null)
        {
            Add("pad.options", "Pad background and snap grid (Pad ▾)", new RelayCommand(() => PadOptions.IsOpen = true), "Pads");
        }

        if (Board.ActiveBoard is not null)
        {
            if (SuggestLinksCommand is not null)
            {
                Add("pad.suggestLinks", "Suggest links between this pad's cards", SuggestLinksCommand, "Pads",
                    "Dotted lines between cards close in meaning; click one to keep it");
            }

            if (IsInboxPadOpen)
            {
                Add("pad.sortInbox", "Sort this Inbox…", SortInboxCommand, "Pads", "One list with a pad for every card here; the ticked cards move together");
            }

            Add("pad.linkFolder", ProjectFolder.HasFolder ? $"Change this pad's project folder… ({ProjectFolder.Name})" : "Link a project folder to this pad…",
                ProjectFolder.ChooseCommand, "Pads", "The default folder for Send to Agent, the code and test writers, the Checker and new terminals");
            if (ProjectFolder.HasFolder)
            {
                Add("pad.openFolder", $"Open this pad's project folder in Explorer ({ProjectFolder.Name})", ProjectFolder.OpenCommand, "Pads");
                Add("pad.unlinkFolder", "Unlink this pad's project folder", ProjectFolder.UnlinkCommand, "Pads", "Only the link is removed; the folder is not changed");
            }
        }

        if (Persona is not null)
        {
            Add("pad.persona", $"AI persona for this pad… ({Persona.ActivePersonaName})", Persona.OpenEditorCommand, ActionGroups.Ai,
                "Choose or edit the prompt preset every AI action on this pad uses");
        }

        Add("app.aiWorkbench", "Open the Idrak AI workbench", AiWorkbench.ToggleDrawerCommand, ActionGroups.Ai);
        Add("app.padChat", "Chat about this pad", PadChat?.ToggleDrawerCommand, ActionGroups.Ai, "Select cards, ask, and keep talking beside the pad");
        Add("app.askPads", "Ask my pads: a question over all your cards", AskPads?.OpenDrawerCommand, ActionGroups.Ai, "The answer names the cards it came from");
        Add("app.notifications", "Open notifications", Notifications.ToggleDrawerCommand, "App");
        Add("app.activity", "Show running and recent operations", Operations.TogglePopoverCommand, "App");
        Add("text.placeholder.en", "Insert placeholder text (English)", InsertPlaceholderTextCommand, "Text", "A note with realistic English filler text", PlaceholderLanguage.English);
        Add("text.placeholder.ar", "Insert placeholder text (Arabic)", InsertPlaceholderTextCommand, "Text", "A note with realistic Arabic filler text", PlaceholderLanguage.Arabic);

        if (CanvasIntelligence is not null)
        {
            foreach (ActionDescriptor action in CanvasIntelligenceActions.ToDescriptors(CanvasIntelligence.Actions))
            {
                if (seen.Add(action.Id))
                {
                    list.Add(action);
                }
            }
        }

        if (_arenaLauncher is not null)
        {
            foreach (ActionDescriptor action in ModelArenaActions.ToDescriptors(_arenaLauncher))
            {
                if (seen.Add(action.Id))
                {
                    list.Add(action);
                }
            }
        }

        // The selected card's own actions (flattened one level), labelled with the card.
        if (Board.PrimarySelectedItem is { Host: not null } card)
        {
            bool aiOn = _settingsService.Current.EnableAiFeatures;
            foreach (ActionDescriptor action in card.GetActions(Board.CreateActionContext(), ActionPlacement.CommandPalette))
            {
                if ((action.RequiresAi && !aiOn) || action.Presentation == ActionPresentation.ColorPicker || seen.Contains(action.Id))
                {
                    continue;
                }

                if (action.Children.Count is > 0 and <= 12 && action.LazyChildren is null)
                {
                    foreach (ActionDescriptor child in action.Children.Where(c => c.Command is not null && seen.Add(c.Id)))
                    {
                        list.Add((child with { Group = "Card", Placement = ActionPlacement.CommandPalette, ToolTip = child.ToolTip ?? action.ToolTip })
                            .WithLabel($"Card: {action.Label} › {child.Label}"));
                    }
                }
                else if (action.Command is not null && !action.HasChildren && seen.Add(action.Id))
                {
                    list.Add((action with { Group = "Card", Placement = ActionPlacement.CommandPalette }).WithLabel($"Card: {action.Label}"));
                }
            }
        }

        return list;
    }

    private async Task OpenQuickOpenAsync(bool commandMode, string initialQuery = "")
    {
        Guid? openPad = CurrentPadId;
        Dictionary<Guid, string> folders = Folders.ToDictionary(f => f.Id, f => f.Name);
        var catalog = new QuickOpenCatalog
        {
            Pads = Boards
                .Select(b => new QuickOpenPad(b.Id, b.Title, b.IsPinned, b.FolderId is { } f && folders.TryGetValue(f, out string? name) ? name : null, b.LastEditedAt, b.Id == openPad))
                .ToList(),
            OpenPadCards = Board.Items.Select(ToSearchableCard).ToList(),
            LoadOtherCards = ct => LoadOtherPadCardsAsync(openPad, ct),
            Commands = BuildCommandActions(),
            Elements = ElementRegistry.Default.SearchEntries,
            RecentElements = _recentElements.Take(5).ToList(),
            AddElement = element => CreateElementCommand.Execute(element),
            ExtraCommands = CommandEntryProviders.SelectMany(provider => provider()).ToList(),
            Settings = SettingsCatalog.All
                .Select(d => new QuickOpenSetting(d.Key, d.Label, SettingsCatalog.CategoryInfo(d.Category).Title, d.Description, d.Keywords))
                .ToList(),
            OpenPad = pad => _ = OpenPadSafeAsync(pad.Id),
            OpenCard = card => _ = OpenCardSafeAsync(card.BoardId, card.Id),
            OpenSetting = setting => Settings.OpenAt(setting.Key),
            AskPads = AskPadsAction
        };

        QuickOpen.Open(catalog, commandMode, initialQuery);
        await Task.CompletedTask;
    }

    /// <summary>The open pad's card with its live text (Secret cards are found by title only).</summary>
    private SearchableCard ToSearchableCard(CanvasItemViewModel vm) =>
        new(vm.Id, vm.BoardId, Board.BoardTitle, vm.Title,
            vm.ItemType == CanvasItemType.Secret ? string.Empty : vm.SearchText,
            vm.TypeBadge, vm.ItemType, vm.Model.UpdatedAt, IsOnOpenPad: true);

    private async Task<IReadOnlyList<SearchableCard>> LoadOtherPadCardsAsync(Guid? openPad, CancellationToken ct)
    {
        List<(Guid Id, string Title)> pads = Boards.Where(b => b.Id != openPad).Select(b => (b.Id, b.Title)).ToList();
        return await Task.Run(async () =>
        {
            var cards = new List<SearchableCard>();
            foreach ((Guid padId, string padTitle) in pads)
            {
                ct.ThrowIfCancellationRequested();
                BoardSnapshot? snapshot = await _workspace.LoadBoardAsync(padId, ct).ConfigureAwait(false);
                foreach (CanvasItem item in snapshot?.Items ?? [])
                {
                    cards.Add(ToSearchableCard(item, padTitle));
                }
            }

            return (IReadOnlyList<SearchableCard>)cards;
        }, ct).ConfigureAwait(false);
    }

    /// <summary>A stored card of another pad: its plain text from the shared card-text provider (nothing for Secret).</summary>
    internal static SearchableCard ToSearchableCard(CanvasItem item, string padTitle)
    {
        string? text = DefaultCardPlainTextProvider.Instance.GetPlainText(item);
        string body = string.Join('\n', new[] { text, PdfCardText.SearchText(item), item.OriginalFileName }.Where(s => !string.IsNullOrWhiteSpace(s)));
        string badge = ElementRegistry.Default.Find(item.ItemType)?.BadgeText ?? item.ItemType.ToString().ToUpperInvariant();
        return new SearchableCard(item.Id, item.BoardId, padTitle, item.Title, body, badge, item.ItemType, item.UpdatedAt, IsOnOpenPad: false);
    }

    private async Task OpenPadSafeAsync(Guid padId)
    {
        try
        {
            await ShowPadAsync(padId);
        }
        catch (Exception ex)
        {
            ReportFault("Open Pad", ex);
        }
    }

    private async Task OpenCardSafeAsync(Guid padId, Guid cardId)
    {
        try
        {
            if (CurrentPadId != padId)
            {
                await ShowPadAsync(padId);
            }

            Board.CenterOnItem(cardId);
            Board.SelectByIds([cardId]);
        }
        catch (Exception ex)
        {
            ReportFault("Open Card", ex);
        }
    }

    private async Task PasteCleanAtCenterAsync()
    {
        System.Windows.Point center = Board.GetViewportCenterWorld();
        await Board.PasteAtAsync(center.X - 120, center.Y - 80, clean: true);
    }

    private async Task InsertPlaceholderTextAsync(PlaceholderLanguage language)
    {
        if (_placeholderText is null || !Board.HasActiveBoard)
        {
            return;
        }

        string text = _placeholderText.Generate(language, PlaceholderUnit.Paragraphs, 2);
        System.Windows.Point center = Board.GetViewportCenterWorld();
        CanvasItemViewModel? card = await Board.CreateTextNoteWithContentAsync(
            center.X - 140, center.Y - 90, language == PlaceholderLanguage.Arabic ? "نص تجريبي" : "Placeholder text", text);
        if (card is not null && language == PlaceholderLanguage.Arabic)
        {
            card.Direction = System.Windows.FlowDirection.RightToLeft;
        }
    }
}

/// <summary>Small helpers for building palette entries from descriptors.</summary>
internal static class ActionDescriptorLabelExtensions
{
    /// <summary>A copy of <paramref name="action"/> with another label (the id and everything else stay).</summary>
    public static ActionDescriptor WithLabel(this ActionDescriptor action, string label) =>
        new(action.Id, label, action.Command, action.CommandParameter)
        {
            ToolTip = action.ToolTip,
            IconKey = action.IconKey,
            Shortcut = action.Shortcut,
            Group = action.Group,
            Order = action.Order,
            Scope = action.Scope,
            Placement = action.Placement,
            RequiresAi = action.RequiresAi,
            IsChecked = action.IsChecked,
            IsEnabled = action.IsEnabled,
            IsDestructive = action.IsDestructive
        };
}
