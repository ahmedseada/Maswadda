# Element framework

Every card on the canvas is an **element**. All elements share one base that holds the common properties and
behaviour with defaults; an element only adds or overrides. Adding an element touches **no shared file**.

| Piece | Type | File |
|---|---|---|
| Registry entry (one per element type) | `ElementDefinition` | `Elements/ElementDefinition.cs` |
| Catalogue (discovers every definition) | `ElementRegistry` (`ElementRegistry.Default`) | `Elements/ElementRegistry.cs` |
| Base element view model | `CanvasItemViewModel` (abstract) | `ViewModels/CanvasItemViewModel.cs` |
| Card chrome (the only place drawing it) | `ElementChrome` (templated `Control`) | `Elements/ElementChrome.cs` + `ElementChrome.xaml` |
| Shared element styles and behaviours | resource keys below, `ElementBehaviors` | `Elements/ElementChrome.xaml`, `Elements/ElementBehaviors.cs` |
| The one action/command model of the app | `ActionDescriptor`, `ActionList`, `ActionMenuBuilder` | `Actions/` |
| UI-free element cores | `IElementCore`, `IPersistedElementCore`, `ElementCoreBase<T>`, `ElementJson` | `Maswadda.Application/Elements/` |
| Legacy type migration | `LegacyElementMigration` | `Maswadda.Application/Elements/LegacyElementMigration.cs` |
| Common card metadata (reactions, …) | `CardMetadata` | `Maswadda.Application/Elements/CardMetadata.cs` |

## How it fits together

* `BoardViewModel` builds every card with `ElementRegistry.Default.CreateViewModel(item, services)`, sets
  `vm.Host = board` (`IElementHost`: save, select, fold, task, prompt, FIM) and pushes `ElementBoardSettings`.
* The canvas `ItemTemplate` is just `<elements:ElementChrome/>`. The chrome draws border, colours, the selection ring
  (outside the card, so it coexists with any custom border), the header (task check, badge, title with inline rename
  through the shared `InlineRename` behaviour bound to `IElementHost.Begin/Commit/CancelRenameItemCommand`, header
  extras, RTL/LTR, LINKED, fold), the body, the reaction strip and the eight resize handles on the real edges.
* The body is a `ContentPresenter` whose content is the view model: WPF picks the element's **implicit DataTemplate**
  (keyed by its view-model type) from the element's own ResourceDictionary, merged at startup by
  `ElementRegistry.MergeResources` (called once in `App.OnStartup`).
* The popup/maximized preview hosts the **same body template** (`ElementChrome.IsPreview = true`), so popup parity is
  automatic. Elements with a richer dedicated preview (image zoom/OCR, media player, WebView2) return
  `UsesSpecializedPreview => true`.
* The elements slider and the Quick Open "New …" commands list `ElementRegistry.Default.SliderEntries` and call
  `ElementDefinition.CreateNewAsync`. The grouped toolbar (`GroupedSliderEntries`) builds its groups from `Category`.
* Inside any element template, the inherited attached property `elements:ElementChrome.Owner` is the owning element,
  so shared styles and behaviours work in row templates and in the preview.
* Variables: the stored text keeps `{{name}}`. A read view sets `variables:VariableView.Text` in place of `Text`; text boxes
  with `ElementEditorStyle` show the values by themselves (`VariableView.InEditor="False"` for source code). An element that
  draws or opens its text itself uses `Filled(text)` and overrides `OnVariablesChanged`. A box that offers the names (`VariableView.Offers`)
  also offers quick words: typing the name of one and Tab puts its text there.

## How to add an element (example: a "Counter")

1. **Definition and view model**, in `Elements/Counter/CounterElement.cs`:

```csharp
public sealed class CounterElementDefinition : ElementDefinition
{
    public override CanvasItemType Type => CanvasItemType.Counter;
    public override string DisplayName => "Counter";
    public override string Description => "Tally counter with + and −";
    public override string IconKey => "IconPlus";                 // Geometry key in Themes/Styles.xaml
    public override ElementCategory Category => ElementCategory.Tools;
    public override int SliderOrder => 10;
    public override Size DefaultSize => new(200, 140);
    public override ElementCapabilities Capabilities => ElementCapabilities.TextFormatting;
    public override string? ResourceDictionaryPath => "Elements/Counter/CounterElement.xaml";

    // The UI-free core owns the data and its persistence format (JSON in text_content).
    public override IPersistedElementCore? LoadCore(string? storedText) => CounterElementCore.Load(storedText);

    protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) =>
        new CounterElementViewModel(this, model, services);
}

public sealed class CounterElementViewModel : CanvasItemViewModel
{
    public CounterElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
        IncrementCommand = new AsyncRelayCommand(async () => { Counter.Increment(); OnPropertyChanged(nameof(Value)); await CommitEditsAsync(); });
    }

    private CounterElementCore Counter => (CounterElementCore)PersistedCore!;
    public long Value => Counter.Value;
    public ICommand IncrementCommand { get; }

    protected override void ContributeActions(ActionList actions, ElementActionContext context)
    {
        base.ContributeActions(actions, context);                 // common actions first
        actions.Add("counter.increment", "Increment", IncrementCommand, ActionGroups.Element, 0,
            ActionPlacement.Popover | ActionPlacement.ContextMenu);
    }
}
```

2. **Body template**, in `Elements/Counter/CounterElement.xaml` (a ResourceDictionary, no code-behind):

```xml
<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    xmlns:elements="clr-namespace:Maswadda.App.Elements">
    <DataTemplate DataType="{x:Type elements:CounterElementViewModel}">
        <Border Style="{StaticResource ElementInsetPanelStyle}">
            <DockPanel>
                <Button DockPanel.Dock="Right" Content="+" Command="{Binding IncrementCommand}"
                        Style="{StaticResource ElementInlineButtonStyle}" ToolTip="Add one"/>
                <TextBlock Text="{Binding Value}" Style="{StaticResource ElementPrimaryTextStyle}" FontSize="28"/>
            </DockPanel>
        </Border>
    </DataTemplate>
</ResourceDictionary>
```

That is all: the registry discovers the definition, the slider shows a "Counter" button, Quick Open offers
"Counter" under "Add an element", the card gets chrome, fold, task, colours with readable ink, reactions, 8-direction resize, rename,
the context menu (common actions + yours), Copy plain / with format (from the core), the popup (same body),
save and reload. Do not touch `SpatialCanvasControl`, `MainWindow`, `BoardViewModel` or `QuickPreviewDrawer`.

## `ElementDefinition` (registry entry)

| Member | Default | Purpose |
|---|---|---|
| `Type`, `DisplayName` | abstract | Persisted type; slider label and default title |
| `Description`, `Shortcut` | name, null | Slider tooltip, Quick Open subtitle, display-only gesture |
| `OtherNames` | none | Other plain words that find it in "Add an element", English and Arabic ("photo", "صورة") |
| `SettingsKey` | none | The setting that "Settings…", the last entry of the card's right-click menu, opens. None: the Elements page |
| `Modes`, `ModeName`, `NewTitle` | none, name, name | Types that are one element with a switch: List (bullets, tasks, tree), Date & Time (timer, reminder, calendar, agenda; the scheduler also reads those that are not shown), Shortcut (app, folder, pad; its switch is on the empty card and in the menu). The first is the element in the slider; each word finds the mode it names. The type stays the stored one; `CanvasItemViewModel.Mode.cs` switches it in one undo step and keeps in the metadata (`ModeContent`) what the new mode cannot show. Show the switch with `ElementModeSwitchStyle` |
| `SearchedAs(word)` | this | Another way to make the card for the typed word: "markdown" gives a Code card that starts as Markdown |
| `BadgeText`, `BadgeColor`, `IconKey` | NAME, slate, `IconNote` | Header badge and slider/menu icon |
| `Category`, `SliderOrder`, `ShowInSlider`, `IsPrimaryInSlider` | Text, 100, true, false | Slider grouping and order |
| `DefaultSize` | `FileTypeClassifier` size | Size of a new card |
| `Capabilities` | TextFormatting \| Direction | `TextFormatting`, `EditableText`, `Caption`, `Direction`, `LineNumbers`, `FileBacked`, `Minimal` |
| `ChromeMode` | `Standard` | The element's DEFAULT frame. `Frameless`: no background, border, accent or header until hovered/selected (stickers); still selectable and resizable. Every card can override it with its own "Frame" property (below) |
| `DefaultMediaFit` | null | Fit or Cover for a picture or video body (below) |
| `ResourceDictionaryPath` | null | The element's body-template dictionary |
| `LoadCore(string?)` | null | Tolerant factory of the element's `IPersistedElementCore` |
| `Create(model, services)` | abstract | Constructs the view model (registry calls `CreateViewModel`, which initializes it) |
| `NeedsTarget`, `ChooseLabel`, `ChooseAsync` (view model) | false | A card that shows a file, folder, app, pad or GIF is placed empty and asks for it: `CanvasItemViewModel.Target.cs` with the body `EmptyCard.xaml`. No dialog before the card is there |
| `CreateInitialContent()` | null | The stored text of a new card. Only what the card needs to work (an empty grid, a shape), never sample content |
| `CreateNewAsync(context)` | element at the viewport centre | Creation from the slider / Quick Open; override for prompts and pickers (`context.Services`) |
| implement `ICardActionProvider` | — | Actions this type offers on OTHER cards ("React with a GIF…" on every card, "QR Code from This Link" on links, "Compare Selected Cards", "Apply Palette Colour"); the board registers such definitions from the registry and runs them after the element's own actions |

## Base element view model: virtual members

| Member | Default | Override to… |
|---|---|---|
| `LoadElementData()` | nothing | read element state from `Model` / `TextContent` (called after construction and refresh) |
| `WriteElementData()` | saves `PersistedCore` into `TextContent` | serialize your own state before persisting |
| `OnTextContentChanged()` | forces LTR without the Direction capability | rebuild rows, clear diagnostics (call base) |
| `CommitEditsAsync()` | `IsEditing = false`, `WriteElementData()`, host saves | rarely |
| `Core` / `PersistedCore` | the core from `Definition.LoadCore`, reloaded when the text changes from outside | supply a core built differently |
| `ToPlainText()` | core's text, else `TextContent` | "Copy plain", search, AI context |
| `ToMarkdown()` | core's Markdown, else `MarkdownBlocks.Heading(Title) + ToPlainText()` | "Copy with format" (code fenced, `- [ ]` tasks, `[title](url)` links…) |
| `SearchText` | title + plain text + file name | what Quick Open matches |
| `AiContextText` | title + plain text | text given to AI; return null to opt out (Secret) |
| `GetPrimaryAction(ctx)` | Edit for notes, else Preview (double-click setting), else Edit Caption | Open / Launch / Navigate (double-click and the body's main button via `PrimaryActionCommand`) |
| `ContributeActions(list, ctx)` | common actions (below) | call base, then add / replace (same id) / remove |
| `CanEditText`, `CanEditCaption` | from capabilities | |
| `CanPreviewInApp` | true | false when the popup adds nothing |
| `UsesSpecializedPreview` | false | true to use the drawer's dedicated view |
| `CanOpenLink`, `HasFileOnDisk` | false, `File.Exists` | links; folders (`Directory.Exists`) |
| `FoldedHeight` | 40 (34 minimal) | taller headers |
| `ApplyBoardSettings(s)` | nothing | react to pad-level settings |
| `StopMedia()`, `ReloadMedia()` | nothing, reload thumbnail | inline playback, waveform |
| `LoadsThumbnail`, `DecodeThumbnail(path)`, `ReportsThumbnailErrors` | false, null, false | off-UI-thread thumbnails |
| `OnModelRefreshed()`, `OnThumbnailChanged()`, `OnDisposing()` | nothing | extra notifications, cleanup |

### New cards are empty

A new card has no sample content. Its first box shows a hint: a `TextBlock` with `ElementHintStyle` and
`Tag="{Binding ElementName=TheBox}"` over the box, never a value that could be saved. The first box also has
`elements:ElementBehaviors.TypeHereFirst="True"`: it takes the cursor once, when the card was just made (`StartTyping()`).
A list keeps an empty row to type in; rows without text are not saved. `NewCardTests` checks every registered type.

### Clear

The header of every card has one Clear button (`ElementContentActionsTemplate`), and "Clear Content…" is in its menu. The
board asks, saves what is typed, and makes one undo step. An element only overrides what differs:

| Member | Default | Override to… |
|---|---|---|
| `CanClear` | true, for a file card only with a caption | say that there is nothing of its own |
| `HasOwnContent` | what would be stored differs from a new card | leave out choices that are not content |
| `EmptyContent` | a new card's text | keep a choice of its look, such as a shape or a colour |
| `ContentName`, `ClearNote` | "its content", null | name what goes ("its 3 tasks") and what stays; never a secret |
| `StopWork()` | cancels the card's job, stops media | end what runs and drop a shown answer |
| `ResetContent(now)` | sets `EmptyContent` on the model | content that is kept outside the text |

### Fill (✦)

The same buttons start with ✦: the user types or says what the card should hold, sees the answer and accepts it (W18). It is in the
shared header and in "Fill with Idrak…", so an element does nothing for it. Which cards have it is said in one place,
`CardFills` (Application/FillCard): a new type needs either a `CardFill` there (one short instruction, `Read` and `Write`)
or a line in `CardFills.LeftOut` with the reason; `FillCardTests` fails without one of both.

| Member of `CardFill` | Say… |
|---|---|
| `Form` | `Text`, `Code`, or `Json` for a card of fields (`FillFields` reads them and refuses unknown names) |
| `Read`, `Write` | the stored text as the model reads it, and the stored text with an answer in it, or why it does not fit |
| `OnlyAdds` | the answer is put beside what is there |
| `NotYet` | what is missing before the card can be filled |

`Write` may never run, switch on or send anything, and a card in `PrivateCards` gives nothing of its content to the model.

### Format

The button beside Clear, "Format Content" in the menu, and Shift+Alt+F tidy a card as one undo step. An element that has
something to lay out overrides `CanFormat` and one of these; the rules themselves are in `ContentTidy` (Application):

| Member | Override to… |
|---|---|
| `Tidy(text)` | turn the stored text into the tidied stored text. It runs off the UI thread: read nothing of the view model. `TidyCore` helps cards with a core |
| `TidyAsync(text, ct)` | do it with the view model, or with a program (Code: `CodeToolFormatter`, only what is installed; set `FormatsWithProgram`) |

Never change a word, a number, a text in quotes, a `{{variable}}` or the order. Broken content: return
`TidyResult.Broken(why)`, nothing changes and the user reads why. Tidying twice must give the same as once. The button is off
when a try in the background found nothing to do.

Common (non-virtual) state on the base: `Id`, `Model`, `ItemType`, `Definition`, `Host`, `Title` + `IsRenamingTitle`,
`X/Y/Width/Height`, `EffectiveHeight` (use it for all geometry: connections, fit, marquee, toolbar placement),
`ZIndex`, `IsSelected`, `IsEditing`, `IsCollapsed`, `IsTask`/`IsTaskDone`, typography, `TextColor`/`BackgroundColor`/
`BorderColor`/`AccentColor`, `EffectiveTextColor` (custom ink, else black/white by WCAG contrast with the custom
background via `ColorValue.ReadableForeground`), `Direction`, `Reactions`, `IsFrameless`, thumbnails, file metadata.
`BoardCommand(b => b.SomeCommand)` gives body buttons a command that selects the card and runs a board command.

## Shared services of the new elements

* **Element alerts** (`Services/ElementNotificationService.cs`, `Services/ScheduledAlertService.cs`): ONE notification
  service (in-app toast + Windows tray balloon while Maswadda is not the active window) and ONE scheduler with a single
  UI timer that sleeps until the next due Timer, Reminder or Calendar/Agenda event (from every pad) and drives live clocks
  (`SubscribeLive(onTick, Second | Minute)`); cards call `RequestCheck()` after changing a schedule. Notifications only
  inform; clicking one brings the card forward.
* **Mermaid rendering** (`Services/MermaidRenderService.cs`): one hidden WebView2 with the bundled
  `Assets/Mermaid/mermaid.min.js` (virtual host, no CDN) rasterizes diagrams to PNG, so cards zoom and export normally.

## App services

Elements reach optional app services without touching a shared file: `ElementServices.AppServices` (the app's
`IServiceProvider`, null in tests) and, in a view model, `GetAppService<T>()` (e.g. `IClipboardPort`,
`IJsonRepairPort`, `IShellLauncherPort`, `IElementFilePicker`, `GiphyPickerLauncher`). Definitions use
`context.Board.AppServices`. Tests pass their own provider (`DictionaryServiceProvider` in the test doubles).

## Core-backed elements: `CoreElementViewModel<TCore>`

Elements whose data lives in an `IPersistedElementCore` derive from `CoreElementViewModel<TCore>` (DataViewer, TextDiff,
ColorPalette, Counter, QrCode, Contact): implement `OnCoreReloaded()` (rebuild rows, raise
properties); change data with `ApplyAsync(core => …)` / `CoreCommand(…)` (change → refresh → persist); `PersistCommand`
saves without leaving edit mode (bind it to editors' `LostFocusCommand` when a card has several fields), and
`DoneEditingCommand` / `StartEditingCommand` toggle `IsEditing`. Outside text changes (undo, AI, refresh) reload the
view; the element's own saves do not, so a focused editor keeps its caret. Helpers: `CopyText`, `CopyPng`, `SaveFile`
(through `IElementFilePicker`), `OpenUri` (vetted http(s) / mailto: / tel: only), `RaiseCanExecute`.

## Actions: the one action/command model

`ActionDescriptor` (immutable): `Id` (stable, e.g. `card.fold`, `image.ocr`), `Label`, `Command`, `CommandParameter`,
`ToolTip`, `IconKey`, `Shortcut`, `Group` (`ActionGroups`: Open, Card, Element, Code, Format, Arrange, AI, Danger; hosts draw
separators between groups), `Order`, `Scope` (`Card`, `Canvas`, `App`), `Placement` flags (`Popover`, `ContextMenu`,
`Toolbar`, `CommandPalette`, `QuickOpen`), `RequiresAi`, `IsChecked` (null = not checkable), `IsEnabled`,
`IsDestructive`, `Children` (submenus / dropdowns). Build them when a menu opens so checks reflect current state.

* Elements: `element.GetActions(board.CreateActionContext(), ActionPlacement.ContextMenu)`.
* `ActionList` collects contributions (`Add` replaces by id, `Remove`, `Build(placement)` sorts by group then order).
* `CardActionLayout` puts each card action in the popover or the context menu, never both. `GroupForPopover` (Tools, Text,
  Colours) and `GroupForContextMenu` (Card Options, Code Tools, Convert, Arrange, Organize, Study & Tour) keep both short.
* `ActionMenuBuilder.Populate(menu, actions)` renders any list into a WPF menu (the card context menu uses it).
* Canvas/app commands (toolbar, palette, Quick Open) use the same record with `Scope = Canvas/App`.

Common card actions (base): `card.preview`, `card.edit`, `card.rename` (F2), `card.openExternal`, `card.reveal`,
`card.embed`, `card.fold`, `card.task`, `card.react`, `card.reactions.hide`, `card.connect`, `card.minimal`,
`card.direction`, `format.align`, `format.typography`, `format.border`, `format.textColor`, `format.background`,
`card.front`, `card.back`, `ai.autoClassify`, `ai.branch`, `ai.batchEnrich`, `card.delete`.
Element actions: Text `text.stylePreset`, `text.clean` (Clean Text, previewed), `text.copyAsImage` (Arabic-shaped
sticker PNG), `ai.translate`, `ai.autoTitle`, `ai.rewrite`, `ai.suggestBullets`, `ai.summarize`, `ai.speak`, `ai.fim`;
Code `code.lineNumbers`, `code.lineNumbers.cycle`, `code.verifySyntax`, `ai.fim`;
Bullets `bullets.marker` ("Marker ▾", one child per style; the card's own marker button uses the same list);
Image `ai.ocr`, `image.optimize`, `image.vision` (7 workflows);
Audio `audio.transcribe`, `audio.enhance` ("Enhance ▸" presets; Clean voice replaces the old `audio.clean`),
`audio.trimSilence`, `audio.exportMp3`, `audio.splitSilence`; Portal `portal.open`;
Folder `folder.openTerminal` (integrated terminal, also the body's "Terminal" button).
Feature action on every card with text, and on a selection: `claudeCode.send` ("Send to Agent…", context menu and
palette, `ClaudeCode/`): types the cards' text into an AI agent (the pad's, else the one from Settings, else Claude Code; the user can type another) in a chosen project folder, never Enter; Secret cards are left out.
Feature action on cards the Checker can read, and on a selection: `checker.check` ("Check…", context menu and palette, `Checker/`).

Actions on one list row: `IListRowActionProvider` in `BoardViewModel.ListRowActionProviders`, shown by `ListRowActions` (row menu,
plus an icon beside the microphone). `claudeCode.sendTask` sends one task of a task list with its sub-tasks.

Long-running element actions (Enhance, Trim silence, Copy as image) run through the card's `Job` (`ElementJob`): the
body shows what runs and a Cancel button (`Elements/ElementJob.xaml`, host it with `<ContentPresenter Content="{Binding Job}"/>`),
and results that add or change content are shown for approval first (`ElementTools.ConfirmAsync`). Tools come from
`ElementServices.Tools` (`ElementTools`: G's text/audio/image/font ports, settings, dialogs, clipboard), null in tests.

The modes of List (bullets, tasks, tree) share `StructuredListElementViewModel` + `ListRowViewModel` (nesting,
checks, fold) and `Elements/Lists/ListElement.xaml`: Enter adds / splits a row, Backspace on an empty row removes it,
Tab / Shift+Tab indent, Alt+↑/↓ or the drag grip (`RowGrip` + `DragReorder`) move a row with its children; lines are
stored with two spaces per level (a folded tree node starts with "▸ ").

## Shared styles and behaviours (use them; do not restyle per element)

Styles (in `ElementChrome.xaml`): `ElementInsetPanelStyle` (translucent inset whose border follows the card border; the
panel around a body or a part of it), `ElementFieldPanelStyle` (the same look for a box that must also show on a frameless card),
`ElementSurfaceStyle`, `ElementPrimaryTextStyle`, `ElementSecondaryTextStyle`, `ElementMutedTextStyle`,
`ElementAccentTextStyle` (card accent colour), `ElementEditorStyle`, `ElementRowEditorStyle`, `ElementInlineButtonStyle`,
`ElementActionButtonStyle`, `ElementCaptionTemplate`, `ElementReactionStripTemplate`; converter `ResourceKeyToGeometry`.
Header extras: a `DataTemplate` keyed `"{ViewModelTypeName}.HeaderExtras"` in your dictionary (see `CodeElement.xaml`).

Behaviours (`ElementBehaviors`): `CommitOnLostFocus`, `CommitOnEnter` (single-line editors), `FocusWhenVisible`,
`FocusWhenEditing` (always-visible editors focus when Edit starts), `FimShortcut` (Ctrl+Space), `LostFocusCommand`,
`ReactPickerOnClick`, `RowEditing` (the row keyboard of list elements), `ActionsMenuOnClick` (a button that opens a menu
of `ActionDescriptor`s). Also: `CodeGutter.Gutter` (line numbers that follow wrapping), `LongText.Text` (instead of `Text` for a box whose text may be very long; the box must scroll itself), `CardWebView` (a live web page in a
card, registered with `CardSnapshotRegistry` for PNG export; `LivePages` decides which cards on screen have one of the few
browsers, `PageBrowser` holds them and refuses what a page may not do; the others show the page's last picture),
`ReaderList` with `ReaderParts` (a long text in short parts, of which only those on screen are laid out),
`MarkdownView` (formatted Markdown, Markdig), `CodeBehaviors.ChooseCommand` (a dropdown that can be typed in, taken as a whole), `AllTrueToVisibilityConverter`.

Rule: **no code-behind event handlers in element templates** (the XAML compiler cannot wire template events on
controls defined in this assembly); use commands and the behaviours above.

## Persistence

* Integer type values and existing columns never change. Common columns are saved by the board.
* Element data lives in `text_content`, in the format each element already uses (lines for lists/tasks/trees, URL for
  links, caption for files) or as JSON through its core (`ElementCoreBase<T>`, `ElementJson`).
* **Common card metadata** is JSON in the `canvas_items.metadata` column (schema v7, nullable), owned by
  `CardMetadata`: `reactions` (`[{emoji, count}]`), `reactionsHidden`, `direction` (`"rtl"`/`"ltr"` once the user
  or an action they ran chose the card's direction; null = detected from the text on load) and `frame` (below); unknown
  properties are preserved. Elements keep small per-card settings there with `GetFlag/WithFlag` and `GetText/WithText`
  (e.g. Link `linkView`, Code `templateOutput`, and `autoLanguage`, see `AutoCodeLanguage`: `code_language` always holds a real language, never "auto"), read through `Metadata` and changed with `UpdateMetadataAsync` in the base.
* **Direction:** setting `CanvasItemViewModel.Direction` stores the choice; `TextAlign` is the WPF value (Left/Right
  mirrored on RTL cards) of the on-screen `VisualTextAlign`; code typed into an RTL card switches it to LTR once
  (`TextDirectionRules`, Application layer), and list rows that read as code are laid out LTR on their own.

## Frame: Standard | Frameless (every element)

Each card has a "Frame" property in its metadata (`"frame": "standard" | "frameless"`, absent = the element's
`ChromeMode`). Frameless hides the border, header, accent bar and resize handles until the card is hovered or selected,
keeps the card's own background colour (transparent otherwise), keeps the header when folded, and never applies in the
popup. `card.frameless` (context menu, palette; Ctrl+Shift+B) toggles the whole selection through
`BoardViewModel.ToggleSelectedFramelessCommand`; `CanvasItemViewModel.ApplyFrame/IsFrameless/EffectiveFrame` are the API.

A box that the body draws would still look like a frame, so the shared parent takes it away too: the chrome sets the inherited
`ElementChrome.IsBodyFrameless` on the body, and the outermost `ElementInsetPanelStyle` panels turn transparent. They keep their
room, so nothing moves. An element does nothing for this except use that style for its outer box, with no background or border of
its own on it (a size, padding, corner radius or thickness is fine). What stays: a panel inside a panel, `ElementFieldPanelStyle`
(input fields, forms over the body) and the insides of controls, such as a data grid. `FramelessDrawnCardTests` draws every
registered type and fails for a body that still shows a box. On a pad with a picture, frameless text has only the pad's dimming
behind it.

## Media fit: Fit | Cover (cards that show a picture or video)

An element whose definition gives a `DefaultMediaFit` (Image, GIF, Sticker, Video sticker, Link: Fit; Video: Cover) offers
`card.mediaFit` under the card toolbar's Tools. The choice is `"mediaFit": "fit" | "cover"` in the metadata, absent = the
default; `BoardViewModel.SetSelectedMediaFitCommand` sets every selected media card in one undo step. The body binds
`MediaStretch`, centres its picture and sits in a `RoundedGrid`, which cuts it to round corners. Popup and preview always show
the whole picture.

## Edit

The board's Edit runs the element's own `card.edit` action and is disabled where there is none: text/caption editing
(base), Edit URL (Link), Change Folder…/Change App… (shortcuts), Change Target Pad… (Portal, list picker). Lists edit
their rows in place and offer no Edit.

## Folder card

`FolderTreeViewModel` with its template (`Shortcuts/FolderTreeView.xaml`) is a small Explorer for one path and knows nothing of
cards; the Folder card is its `IFolderTreeHost` (what a double-click on a file and the row menu do). It reads through
`IFolderDisk`, always with `FolderDisk.RunAsync` and a limit, as a network drive can take half a minute to answer; an element
must not ask the disk in a property or an action. The listing is shown and kept nowhere: not in the card, search, exports,
MCP, AI input or a shared pad.

## Calc, Clipboard Shelf and Command

- **Calc**: only the text is stored; `CalcSheet` (Application) computes it in the background and `CalcAnswers` draws the answers
  level with the lines. `decimal`: 28 to 29 digits; powers with a fraction go through `double`.
- **Clipboard Shelf**: `IPasteTarget.PasteAsync` is the only place that reads the clipboard. `SensitiveData` knows the marks of
  password managers; what has one is refused. Its pictures are in the vault, and `CardGraphRewriter` copies them to another pad.
- **Command**: `CommandRuns` (Infrastructure) holds the runs, each in one `ProcessJob`, so a run goes on while another pad is open
  and ends with its card or the app. Only `RunCommand` and an allowed hook (`CommandRunner`) start one. `CommandApprovals` keeps marks of what the user of this
  computer wrote or allowed; any other command is asked about once. Output, exit code and duration are never stored.
- **Agentic Code**: `AgenticCodeRuns` holds the runs by card, so a run goes on while another pad is open and ends with its card.
  `AgenticCodeRun` makes the safe copy (`IsolatedWorkspaceOptions.FilesOnly`: no repository, no files that look like credentials),
  gives it to an `ICodeWorker`, and then reads the differences and runs the tests itself. Only `ApplyAsync` writes the user's
  folder, and only what the user looked at. `TerminalAgentWorker` is the user's own agent in a terminal tab; `ICodeModelWorkers`
  gives a model on this computer, run by Idrak, that edits files of the copy and starts no program.
- `PrivateCards.Has` names the types whose content no model, agent, export or guest gets. Add a type there when it holds such.

## Terminal

The terminal panel in a card: `TerminalSurface` (`App/Terminal`) is the part that both show. `TerminalCardSessions` holds the
sessions, so a shell runs on while another pad is open, and ends with its card, its pad or the app. Only a click in the card (or
Enter) starts one: never start or type into one from loading, a hook, an agent or a shared pad, and do not add an `ICardRunner`.
The card stores the name of a shell and a folder, and nothing that was typed or shown. `TerminalCardView` gives the session to the
newest view of the card, and sets `IsSeen` so that a card outside the window draws nothing.

**SSH** is the same terminal (`ITerminalCard`) with Windows' own `ssh.exe` in it. Only `ConnectCommand` starts it: a `TerminalSession`
with a `launch` never starts again by Enter, and ignores what the server says about folders. `SshElementCore` checks every part when it is
read and again when variables are filled, and gives ssh a list of arguments: never add an option from a text, `-o` least of all. After the
server's name ssh still reads options, so what runs after connecting stands behind `--`. That command is allowed once per card
(`SshElementCore.Mark` has the card's id). `SshTalk` guesses the state from ssh's words, for show only. Of the `.ssh` folder only `config` is
read, only when the list is opened, and only its names.

## Environment

- The card stores which environment it shows, never services: `environmentId`, and `own` for a list of its own. A new card and a
  cleared one are `own` without an id. The first service makes the environment (`InListAsync`), so empty cards leave none behind.
  A card without `own` is from before or was switched on purpose: no id is all services, the same on every card.
- Clear, "Remove from This Card", Start all, Stop all and Restart are for the services of one card. "Delete Service…" is the only
  thing that deletes one. A service is one program, so stopping it shows on every card that has it.
- `CardGraphRewriter` gives a copied card a new environment id and `copyOf`; the copy makes its environment when it is opened.
- Removing a service from a list has its own **Undo** in the card (`RemovedText`): a list belongs to several cards, so the pad's undo does not
  know it. A card with all services has no list; there "×" is "Delete Service…", which asks.
- `LauncherRunner.StopAllAsync` leaves the apps it stops out of the launches going on. The other apps of a launch go on.
- **Publish** puts a project into a Deploy card. `PublishPlan` (Application/Deploy) says what a folder publishes and with which
  environments: configurations of `angular.json`, build scripts such as `build:staging`, and for Vite the names of the `.env.<mode>`
  files. Never open a `.env` file. A mode is offered only when the build script can take it: a build for the wrong environment must not
  happen without a word. `DeployPublisher` runs the project's own build and copies only the website that this build wrote; an older one is
  refused. It never installs packages.
- `PublishRuns` holds the publishes, so one goes on while another pad is open. `DeployFiles` keeps the newest version of a project; one that somebody reads (`Hold`) goes afterwards.
  The Deploy card is reached only through `IDeployCards`; without one registered there is no Publish. The Deploy card's name and publish
  folder count, not those of the service (`CopyToFolderAsync`).

## Test Server

Runs a published folder with the user's own nginx in a `TestServerBox` (Infrastructure): a Windows AppContainer without any permission,
in a job with limits, with a folder of its own that holds the copy. If the box can't be made nothing starts; do not add a way without it.
`TestServerRuns` holds the servers, so one runs on while another pad is open, and ends with its card, its pad or the app. Only
`StartCommand` starts one: never from loading, a hook, an agent or a shared pad, and do not add an `ICardRunner`. Windows closes loopback
to the box, so `TestServerDoor` listens on 127.0.0.1 (and one network address, see below) and goes through a named pipe to `BoxForwarder`
(LauncherHost) inside.

- **Port…** (`Port` in the card): exactly this port, with HTTPS on the next one, or nothing starts. `TestServerPortChoice` first asks
  Windows for every listener, because a bind of 127.0.0.1 succeeds beside a program that has the same port on all addresses.
- **Open to Your Network** and **Let It Reach a Port…** need the user's yes, which `TestServerSwitches` keeps outside the card under its
  id, pad and text: a copy, an import, a shared card and a card somebody else changed are closed. Never store the yes in the card, and
  never switch it on from a hook, an agent, FillCard or a guest. Both close at once while the server runs, and open only before a start.
- The network door listens on one address (`IShareAddresses`, as for a shared pad), never on all, with the same port. It has nginx
  listeners of its own that read the PROXY protocol, so that the app sees the visitor's address and not 127.0.0.1. If the PC is no longer
  at that address, nothing starts and the switch goes off. Maswadda never changes the firewall. In tests ::1 stands for the network:
  never open another address there.
- The way out goes from a port in the box over a pipe, which only this box and the user can open, to `TestServerWayOut`. That joins it with
  127.0.0.1 and the one port. The port in the box (`PortInBox`) is another number, always the same for a card: the box shares the ports of the
  PC, so with the same number it would take the visitors of that service. For SQL Server the site needs `Server=127.0.0.1,<port in the
  box>` and a SQL login; a Windows login, LocalDB and `server\instance` do not go this way.
- Rights are given on the box's folder only, never on one of the user. The box's name has the data folder in it, and its lock file is
  there as long as its Maswadda lives: `CleanUp` removes only boxes with this name and without a lock.
- nginx reads the key of the certificate, then the file is deleted, and only then the app starts. The password of an own `.pfx` and its
  path are never stored. The card stores the folder, the name, switches and the two ports that the user wrote.
- nginx is not in the repository and Maswadda does not download it. Its tests need `MASWADDA_TEST_NGINX` (the folder with
  `nginx.exe`) and `MASWADDA_TEST_WEBAPP` (a published ASP.NET Core app), and are skipped without.

## Account, Repository and Project

- **Account** stores nothing. `IRepositorySignIn` (`GitHubSignIn`, `GitLabSignIn`, `AzureDevOpsSignIn`, each a `RepositoryDeviceSignIn`) owns the
  sign-in of this PC: tokens are encrypted in a file of their own, renewed once at a time, and leave it only through `RepositoryApi`. Registration: `docs/SIGN-IN-REGISTRATION.md`.
- **Repository** reads through `IRepositoryPort`, which never changes anything. Every change goes through `RepositoryControl.RunAsync`:
  it checks the switch, the account and the state, asks, checks again and sends once. A new caller uses it too, never
  `IRepositoryControlPort`. The switch (`RepositoryControlSwitch`) is in memory only; do not store it.
- A `RepositorySite` is one server of a service; tokens belong to a site and go to no other. The only server a user can add is
  the GitLab server in Settings (`GitLabServers`). `RepositoryAddress.ParseStored` shows a card of an unknown server, and
  `RepositoryApi` sends nothing to it. What a service calls its things is in `RepositoryWords`; what it can't change, in
  `IRepositoryControlPort.Can`.
- **Project** reads through `IProjectPort`: columns are the states of the current sprint (Azure DevOps), the lists of a board
  (GitLab) or milestones (GitHub). It stores only the address (`ProjectAddress`) and the filters. What it shares with the
  Repository card (calls, rows, the form, the switch and the question) is in `RepositoryCardViewModel`.

## Settings of a chat's model

The gear beside the model of the Chat card (also in Agent mode) and of the chat with the pad is `Controls/Ai/ChatModelSettings`
over `ChatModelSettingsViewModel` (M11). Its context is `ChatElementViewModel.ModelSettings`, null for a guest of a shared pad, and
then there is no gear. `IChatModelSettingsPort` reads the fit of each format, loads the model as chosen and saves a copy; Idrak does
that work. The choices belong to the model's path, for every chat: `ChatModelChoices.Of` and `.With` over
`AppSettings.ChatModelChoices`. A model without choices has no entry there. Numbers are read by `ChatNumbers`.

## Teams Chat

One chat through `ITeamsPort` (`TeamsChats`, Microsoft Graph v1.0) with `TeamsSignIn`, which shares the application ID with Azure DevOps
but has its own token. It is not registered as an `IRepositorySignIn`: the Account card lists those. **No timer:** Microsoft lets an app
look for changes in Teams only once a day, so messages are read when the user opens, comes back, writes or refreshes. After a 429
nothing is asked until `Retry-After`. A message is sent once; without an answer it is `Unsure`, the card looks for it once, and only
the user sends it again. The card stores `ChatId` and `Name`; drafts and messages on their way are in `TeamsOutboxes`, in memory.
`TeamsText` turns HTML into text and links: never show a message as HTML or load a picture of it.

## Assumptions, Steps and Phases

Three lists on one base (`TextRows/`): `TextRowsCore<TData, TRow>` holds the rows (a text and an optional second line) and
`TextRowsElementViewModel` the keys, paste, drag and undo. A new card of short texts starts from these two.
`PlacedRowsCore` adds the row somebody is at (Steps, Phases).

- The row keys in `ElementBehaviors.Rows.cs` ask `IRowKeys`, which the list cards have too. Do not write a second set of keys.
- **Steps** is one type with a mode in its data. Element search offers Process and Stepper apart (`SearchedAs`); the current step is kept
  in both modes.
- `StepFlow` draws lines of boxes, a few at a time and only those in sight. A row is put in sight with `RowToShow`.
- **Phases** has a second list in each row: `PhaseTasks` is a `TextRowsCore` too, and `EditRowOf`, `PasteIntoRowOf` and `DropIn` give its rows
  the same keys, paste and drag. Only the tasks of one phase have views and are drawn.
- `GradualList` is a list whose new rows come a few at a time, behind input. Use it when a card can show dozens of text boxes at once.
- A move of the place is an event (`PhasesElementCore.Moves`, by the phases' IDs); undo, Clear and removing a phase are not.

## Panel

A card that holds other cards. The cards stay normal cards of the pad, with places on the pad.

- **Who is in it** is stored on the member, as `inPanel` in its metadata (`PanelRules.PanelOf`), so there is no list that can break. An ID of a
  panel that is not on the pad means the card is loose. Deleting a panel leaves the ID, so undo needs no more than the panel.
- **`PanelRules.Follow` is the one place that decides what follows from a change**: a moved panel takes its cards, a card that something else moved joins the
  panel it lands on, columns and grid are arranged, the panel grows, a panel never goes in a panel. The board, hooks, guests and MCP tools all
  save through it. A new writer of cards must too.
- `PanelLayout` is the arithmetic. The order is where the cards lie; a dropped card says that it was dropped.
- The board draws two layers from its one list: panels under the lines (`PanelsView`), the other cards above (`CardsView`).
- Folding only hides the members (`IsHiddenInPanel`); they stay loaded, so what runs in them goes on. Use `ShownItems` where hidden cards must
  not count, and `DrawnAs` for the card a line ends at.

## Deploy

Only a click of the user of this computer publishes, deploys or changes IIS. Agents, hooks, MCP tools and guests never do.

- `DeployElementCore` stores the projects, their versions and places, and whom a pool runs as. A state is never stored, and a password never leaves the
  window but for `IIisManager`: `DeployAccountBox.Take` reads the box once and empties it.
- `DeployRuns` is what all Deploy cards share: the connection, what IIS last said, the publishes and deploys going on, and the published files.
  Write a card through `DeployRuns.ChangeAsync`; it works with the pad closed.
- **`GetStatusAsync` visits every project's first page.** `WatchAsync` (every few seconds, only in view) reads IIS alone, and asks the projects when
  something changed there or a minute is over. Do not ask more often: it fills their logs and keeps idle pools awake.
- Windows asks for an administrator only after "Connect" or an action. An exported app that runs as administrator connects by itself.
- `DeployPlaceViewModel` holds the rules of the place window. What no Deploy card made needs a yes that names it (`DeployPlace.Replaces`).
- The windows (place, account, variables, small IIS forms, export) take their look from `Themes/Forms.xaml`: a label on the left of each value, what is
  wrong right under it, and the window's own title as the only one. Use those styles in a new window.
- The files are at `Deploy/<card>/<project>/<version>`. A copied card gets new project ids and `copyOf`, and `DeployRuns` copies its files. Files of
  deleted cards go at the next start (`CleanUpAsync`), so undo always finds them.
- In an exported card a version is one `files.zip` in that folder (`DeployVersion.Packed` has its hash and size). Never look for the folder's files
  yourself: `DeployRuns.FilesOf` or `DeployVersion.FilesIn` give the folder or the zip file, `PublishedFiles` reads some of them from either, and
  the helper unpacks straight into a closed folder outside every website. `VersionZip` refuses every name that leads out of the folder, because the helper is an
  administrator. The hash covers names, dates and content and is checked while unpacking, before IIS is switched.
- The folder that IIS runs an app from is `DeployProject.IisFolder`, or one with the app's name in `DeployElementData.IisFolder`
  (`DeployElementCore.IisFolderOf`). `IIisManager.FindFolderAsync` says which one a deploy would use, why the helper refuses it and what
  moves, and `InstalledProject.Folder` where the app is now. The helper decides alone; its rules are in `IisWork.Homes.cs`.
- Guests get the names and states through `DeployStates`, which is only in memory.
- `IDeployCards` is the way in for whoever publishes (`DeployCards`).
- **Nothing publishes or deploys by itself.** Adding only puts projects on the card and asks nothing. "Publish all" asks nothing either and builds the
  projects, never IIS. "Update" opens `DeployUpdate` in the card: what waits, with a tick for the publish and the deploy of each app.
  Only its button acts, and it names what would be lost. A deploy follows its own publish when it is ticked, or when the user clicks the way to Live meanwhile (`DeployRow.Then`). Do not call a publish from a drop, a paste or a load.
- Lists (`DeployList`) are parts of one card: a project has the id of its list, an empty id is the first one. Names are unique per list.
- The environment variables of a card are not in its text but in `Deploy/<card>/variables.json` (`IVariableStore`), so no search, undo, share or
  agent sees them. `IDeployVariables` is all that the card calls; `DeployVariableCard` is one list of the card for it, and keeps to that list
  when the card shows another one. The window opens, and scans, only when the user clicks "Environment Variables…"; a deploy never opens it. `PutAsync` reads the
  values (`ForDeployAsync`) when the version is there. `ProgramVariables` finds the names in the published programs. Every publish passes `ForBuildAsync`; `PublishRuns` gets it from `IDeployCards`.
- `DeployVariables.ReachOf` is the one rule for who gets a secret of the card: those that read it. `VariableSheet` shows it, `VariableSetter` and
  the helper (`VariableChange.Reach`) do it. The restart notice compares what IIS started with, not whether something was changed.
- A button with a text as its content loses the first "_" of its accessible name. Bind such a name with `AccessKeyConverter`.
- Values are kept under `DeployVariables.KeyOf(list)` ("" for the first list) and under the project's id. Whoever gives a project a new id tells it:
  `KeepForAsync` for the same project (both ids then have the same values, for undo and redo), `CopyProjectsAsync` for a copy. Clear gives the
  card a new list, so the old values are found only after an undo. `DeployVariableFiles` drops what nothing uses at the next start.
- The publish folder is on the list or the project (`DeployElementCore.FolderFor`). `IPublishFolder` copies after the version is in the card,
  so its failure is a warning and never loses a version. Its path is left out of exports, shares, copies for agents and search
  (`WithoutFolders`), as `Source` is.
- "Clear published" (`DeployElement.Clearing.cs`) looks first, asks once, and runs as work of the project (`RunAsync` with `isClearing`), so it
  never meets a publish. `IPublishFolder.RemoveAsync` deletes only what `PublishMark` knows. `ISourceOutputs` finds build output by `PublishPlan`
  and looks again before `IRecycleBin` takes it; what git keeps is source. `DeployRow.WhyNotDeleted` and `DeleteVersionsAsync` are the one way
  to delete published files of the card. Tests use `PretendBin`: nothing of a test goes into the user's Recycle Bin.
- "Publish" of a row, the first time and later, is `PublishAllAsync` of one row.
- **Who publishes when** is decided in `PublishLine` (Infrastructure/Deploy) alone: give the publisher everything at once and never queue before it.
  `PublishTouch` and `DotNetTouch` find the folders that a publish reads and writes, from the project files; what they can't be sure of counts as
  the whole repository. .NET projects that meet only in libraries are a `PublishGroup`: `DeployPublisher.Shared.cs` restores and builds the
  libraries once (`ResolveProjectReferences` of each app), then each app gets its own whole `dotnet publish --no-restore
  -p:BuildProjectReferences=false`. Do not publish several apps in one MSBuild run: `PublishDir` reaches the libraries, and they are built
  several times at once (CS2012). `PublishRoom` counts processors and free memory. `PublishRequest.Waits` says what a publish waits for.
- In the helper `Turns` lets one command change IIS at a time. Only a deploy that waits for its app's first answer lets other deploys go on, and
  it changes nothing until it has its turn again. A new command that changes something waits for all, unless you give it a `DeployTouch`.
- The card says "app" to the user; the code and the saved card say project.
- An app is drawn from `DeployStop` and `DeployWay` (`DeployPipeline.cs`): `DeployRow.Line.cs` decides what they say, `DeployRow.Sheet.cs` what a stop opens
  (`DeployFact`). They are records, and a new one is set only when it differs, so nothing under the mouse is made anew at every look.
- `DeployApps` arranges the apps by `DeployRank`: what needs something first. It never does it while the pointer is on the list, and never moves the app
  with the keyboard (`DeployAppList`). `HasKeyboard` and `IsHeld` are that rule; do not sort anywhere else.
- `DeployMap` shows the same rows in the websites of `DeployRuns.Picture` (`DeployMap.xaml`; `DeployMapView` finds the place under a dragged app). A drop only starts
  what the menu does, with a `DeployWish` for the place window. It asks IIS nothing and nothing changes its place while an app is held.
- "Changes" come from `ISourceChanges`, which reads file times and never builds. Null means unknown, and then nothing is said (`DeployElement.Changes.cs`).
- `DeployIisFolderBox` is the folder in IIS in the sheet and in the place window. It asks the helper a moment after the last key; do not check a folder in the card.
- An open card is changed itself when a publish ends (`DeployRuns.Open`, from the moment it is on a pad), so nothing that the user changed meanwhile is lost.
- `DeployLogView` shows the lines of a run without waiting for IIS.
- The card and its files hold the newest version only. What there is to go back to is in IIS: `IisWork.Backup.cs` in the helper keeps the last
  working version at each deploy, a folder of ours as it is and anything else as a copy with the same rights. Files that were there before
  (`InstalledProject.WasThere`) are never written to and run in `TheirPool`, so ask `LivePool` for the pool that runs a project now;
  `Target.Pool` is that of the next deploy. It is a value in the sheet of Live.
- No action is blocked because IIS has the version already (`DeployRow.IsNewestLive`): it is called "Deploy again" and always asks. The helper makes a
  clean folder, keeps the backup from before, and puts back what ran when the new files do not start (`IisWork.PutBackAsync`). `IisWork.Changed`
  finds what somebody changed in the live folder; a helper that writes a web.config notes it with `WithConfigTimes`.
- `DeployElementViewModel.ChangePoolAsync` is the one way to another application pool, for the row, a move that changes only the pool, and the IIS view.
- `DeployNames` makes the names. A rename also renames the folder in the publish folder, never anything in IIS.
- A disabled action has its reason in a `WhyNot…` of `DeployRow`, and buttons and menu both show it. Give a new action one too.
- The lines of the Deploy and Environment cards are `CardLinePanel`s. Delete is for the line with the keyboard and never for the card; the
  windows ask `CardLinePanel.TakesKey` before their own shortcuts. After a removal the next line gets the keyboard.
- The IIS view is `DeployIisView` (parts: `Actions`, `Several`, `Logins`) with `DeployIis.xaml`. `DeployIisLines` is the one place that finds,
  filters and groups; rows are kept from look to look, so the selection and an open pool stay. The list draws only the lines it shows: a test
  asks `Rows`, not the visual tree. A change goes through `RunAsync`, which gives it Cancel.
- Logins are tried only by a click, one at a time (`IIisTools`). Never call them from a refresh, a timer or a loop: wrong passwords lock accounts.
- `DeployRow.Twin` is what another card put into IIS at the same place or with the same name, compared with `DeployRuns.Installed` only.
  `TakeOverAsync` copies the version folders to the new id first and then changes the id, so undo needs no files moved back.

## Request Chain

Steps are API Request cards (by ID, read when it runs) or requests of its own. `RequestChainRunner` (Application) does the work
without a window: `PlanAsync` reads and checks everything at one moment, `NewRun(plan).RunAsync` sends it through `IApiRequestPort`.
- **Allowed once:** `ChainPlan.Mark` covers the card, methods, addresses, headers, bodies, order, table and what is kept. A run refuses
  a plan that is not allowed, a hook needs exactly that mark, and only the user's click calls `AllowAsync`. "This PC" is localhost and
  loopback addresses only. A server that comes from an answer is asked about just before the request; without `ChainOptions.Ask` it fails.
- **Kept values** live in `ChainMemory`, never in the card, a log or a file. Show an answer only through `ChainAnswers.Lines` and a request
  through `ChainStepResult.Sent`: both are masked. A kept value is put in once, so a `{{name}}` inside an answer stays text.
- The form of a step is the API Request form with `IsInChain`; its secrets are in the same store under the chain's card (`StepSecrets`).
- A card that takes dropped cards implements `ITakesCards`.
- For many runs at once set `ChainOptions.KeepsAnswers = false`: a run holds up to 20 million characters of answers otherwise. Compare
  runs only when `ChainPlan.Content` is the same; `Mark` leaves out checks and tries.

## Event and Hook

- Both only store what they do. The switch, the permission and the short history are in `AutomationSwitches` (ui-state), tied to
  the card's id, its pad and the hash of its text, so a copy, an import or a change from outside is off.
- `AutomationEngine` (Application) watches only what a switched-on card asks for, works through its own inbox and never on the
  thread of the window. `HookChain` carries which hooks led to a change, so none starts itself again.
- To let a hook run another kind of card, register an `ICardRunner`: one per card type, `DescribeAsync` and `RunAsync`.
  API Request, Request Chain, Environment, Command and MCP Tool have one.
- Repository events (a build failed, my review is requested, a new issue) are polled by `RepositoryEvents` through
  `IRepositoryPort`: every 5 minutes while the card is on, one request for all cards that watch the same thing, one at a time
  per server. It keeps `Retry-After`, asks less often after errors, and never asks the same thing twice in a minute.
  Choosing such an event never switches the card on; only the switch does.
- `RepositoryMemory` (at most 200 ids, beside the switch) makes the first look silent and each happening fire once, also after a
  restart. More than 3 at once are 3 events and one that counts the rest.
- The hook action "create an issue" goes through `RepositoryControl.RunAsync` with the switch of the linked Repository card, and
  shows its question on the Hook card each time. There is no way to skip it. `MadeIssue` keeps such an issue from starting the
  Event that led to it.
- **An agent finished** (`EventKind.AgentFinished`): whoever starts an agent tells `AgentRuns` its cards and open tasks (`AgentWork`),
  and its end only when that is known. Agentic Code: Apply is good, Discard or Stop is a stop, failed tests or no start a failure.
  The pad agent: its answer. Send to Agent (`TerminalAgentEnds`): the program ended and PowerShell's prompt says its code (OSC 133);
  other shells give no code, so the result is unknown. Never add an end from silence or from words on the screen. Runs that were
  open when Maswadda closed end as stopped at the next start.
- `HookAction.TickWorked` ticks only after a good end, and only rows that are certainly those that were given (`AgentWork.Tick`).
- **"When…" on a card or a task** (`CardHook`, `CardHooksHost`, `CardHookWindow`) is stored in the card's metadata (`when`), which
  guests and exported apps never get. The switch is in `AutomationSwitches` under `CardHook.KeyOn(card)`; from there on it runs as a Hook card does.
  A new hook has nothing chosen, and is stored once an event and an action are.
- `CardHookOffers` is what "When…" offers: every `EventKind` and `HookAction`, for this card or task, its list, the linked card, a chosen
  one or the pad (`HookPlace`). What cannot work in a place has its reason in `WhyNot` there. `CardHookOffersTests` fails for a new event
  or action until it is offered and works, or has such a reason. Nothing that happens on a private card goes to a model.
- The settings of an event or action are menus in `EventChoices` and `HookChoices`, shared by the Event card, the Hook card and "When…".
  The lists of the window are `HookPicker`; the cards of a pad are read in the background when the list opens.

## Ruler and Screen to GIF

Both take the screen only after a click on their button: no `ICardRunner`, no palette entry, nothing on load, undo or paste.
The parts are in `ScreenTools/`: `IScreenPicker` (the user marks a line or an area), `ScreenGifs` (one recording at a time, kept
as a temporary file until it is put on the pad), `ScreenRecorder` and `GifWriter` on a thread of their own. Tests give a pretend
`IScreenPicker` and `IScreenSource`; no test may read the real screen. The app sees scaled pixels, so code that needs real ones
runs inside `RealPixels.Use()`, never across an `await`.

## TODO Finder and Load Test

- **TODO Finder** keeps its folder and words, never what it found. `TodoScanner` (Application) lets git say what `.gitignore`
  names, also in a folder without a repository, and reads only on a click or for a newly chosen folder.
- **Load Test** keeps numbers only. `LoadPlan` holds all limits, `LoadRun` measures off the window's thread, and the card asks it
  for its state four times a second. `LoadTargets` (Infrastructure) builds the request or command with the code and permissions of
  the API Request, Request Chain and Command cards. Another computer is asked about each time; do not add a way to allow one for good.
- **A chain in a Load Test:** one answer is one whole run (`ChainLoadSender`), so times, failures and "at once" are of runs. `LoadBudget`
  still counts every HTTP request (tries, rows, redirects) before it goes out; `LoadPlan.MostSent` is what the card shows and asks about,
  10,000 at most. A run that the budget or Stop cuts off is neither good nor failed. The test never allows a chain or a server: it goes
  only to this PC and to servers its question named. Failures are `ChainBroken` in a few words ("Step 2: 500"), never text of an answer.
- `LoadComparison` calls two runs different only when a rank test (5 %) says so and the difference is at least 2 %.

## Explain Error

- The Checker's service (`CodeTaskChecker.ExplainErrorAsync`, C2) does the work; the card stores the error, the answer, the
  language and the model. The text can hold a password: never put it, or the message of an exception about it, into a log.
- `PastedError.Command` takes the paste away from the box: a new error replaces the old one and is explained at once.
- Files that the error names by their whole path on a drive with a letter become links. One is read only by a click, into a Code
  card (`CodeFileCards`, shared with the Folder card), and the model never gets it. Network paths are not even looked for.

## Reactions

Every card can carry emoji reactions: the `card.react` action (quick picks 😂 👍 ❤️ 🔥 🎉 ✅ ❓ 👀, a "More…" submenu
and "Custom emoji…"), a strip on the card and in the popup (click a chip to remove one; counts show above 1), and
`card.reactions.hide` per card. Commands: `AddReactionCommand`, `RemoveReactionCommand`, `ToggleReactionsHiddenCommand`,
`AddCustomReactionCommand`.

## Export as App

A new type is not in exported apps until it is named in `ExportRules` (`Maswadda.Application/AppExport`). Name it only when its
card means something on another PC and its text holds nothing about this PC or an account. If it keeps JSON, `SharedCards` lists
the properties that may leave; a type that needs more care gets a case in `ExportedPad.ContentOf`. See `docs/DEPLOY-CARDS.md`.

## Legacy types (migrated when read from storage; the next save persists the new type)

| Old type | Becomes |
|---|---|
| Markdown (14) | Code with language `markdown` (Copy with format emits the Markdown itself) |
| SectionHeader (15) | Text |
| Frame, FlowShape, DecisionMatrix (42) | a note with the description, where the frame's header was; a note with the label; a table with the scores and totals (`RetiredCards`) |
| Callout (16) | Text with the Callout style preset (`ElementStylePresets.Callout`) unless colours were customised |
| EmbedBrowser (17) | Link |

Legacy types have no definition and never appear in the slider; registering one throws.
