using System.Windows.Input;

namespace Maswadda.App.Actions;

/// <summary>When a keyboard shortcut applies.</summary>
public enum ShortcutContext
{
    /// <summary>Always, even while typing (Quick Open, Settings).</summary>
    Global = 0,

    /// <summary>Only when the keyboard is not in a text box (typing keeps the key for the text).</summary>
    NotTyping = 1,

    /// <summary>Not typing, and at least one card is selected (Ctrl+C copies the card, not text).</summary>
    CardSelected = 2,

    /// <summary>While editing a card's text, or with a card selected and not typing (Bold, Italic).</summary>
    CardEditorOrSelection = 3,

    /// <summary>Listed for reference only; another part of the app handles it (mouse gestures, tab keys, terminal).</summary>
    Reference = 4
}

/// <summary>One shortcut: what it does, its keys as shown, and the key that triggers it.</summary>
/// <param name="Id">Stable id; the main view model binds it to a command.</param>
/// <param name="Label">What it does, as shown in Settings › Shortcuts and the command palette.</param>
/// <param name="Section">Navigation, Cards, Editing or View.</param>
/// <param name="Keys">The keys as shown ("Ctrl+Shift+P  or  Ctrl+K").</param>
/// <param name="Key">The key that triggers it (<see cref="System.Windows.Input.Key.None"/> for reference-only entries).</param>
/// <param name="Modifiers">The modifier keys that must be held, exactly.</param>
/// <param name="When">When it applies.</param>
public sealed record ShortcutDefinition(
    string Id,
    string Label,
    string Section,
    string Keys,
    Key Key = Key.None,
    ModifierKeys Modifiers = ModifierKeys.None,
    ShortcutContext When = ShortcutContext.NotTyping)
{
    /// <summary>Other keys that do the same (Ctrl+K for the palette, Ctrl+Shift+Z for redo).</summary>
    public IReadOnlyList<(Key Key, ModifierKeys Modifiers)> Alternates { get; init; } = [];

    /// <summary>True when the dispatcher triggers it (not a reference-only entry).</summary>
    public bool IsDispatched => Key != Key.None && When != ShortcutContext.Reference;

    public bool Matches(Key key, ModifierKeys modifiers) =>
        (Key == key && Modifiers == modifiers) || Alternates.Any(a => a.Key == key && a.Modifiers == modifiers);
}

/// <summary>
/// The ONE list of keyboard and mouse shortcuts. The window dispatches keys from it, the command palette shows each
/// command's keys from it, and Settings › Shortcuts lists it.
/// </summary>
public static class ShortcutCatalog
{
    public const string QuickOpen = "app.quickOpen";
    public const string CommandPalette = "app.commandPalette";
    public const string Find = "app.find";
    public const string AddElement = "app.addElement";
    public const string Settings = "app.settings";
    public const string Sidebar = "app.sidebar";
    public const string Theme = "app.theme";
    public const string NewNote = "card.new";
    public const string Paste = "card.paste";
    public const string PasteClean = "card.pasteClean";
    public const string SelectAll = "card.selectAll";
    public const string Rename = "card.rename";
    public const string Delete = "card.delete";
    public const string Copy = "card.copy";
    public const string CopyFormatted = "card.copyFormatted";
    public const string Duplicate = "card.duplicate";
    public const string Frameless = "card.frameless";
    public const string Format = "card.format";
    public const string Bold = "card.bold";
    public const string Italic = "card.italic";
    public const string ReadAloud = "card.readAloud";
    public const string Undo = "edit.undo";
    public const string Redo = "edit.redo";
    public const string Fit = "view.fit";
    public const string FitSelection = "view.fitSelection";
    public const string ZoomIn = "view.zoomIn";
    public const string ZoomOut = "view.zoomOut";
    public const string Export = "view.export";
    public const string Back = "pad.back";
    public const string Forward = "pad.forward";
    public const string NextTab = "tab.next";
    public const string PreviousTab = "tab.previous";
    public const string CloseTab = "tab.close";
    public const string ReopenTab = "tab.reopen";
    public const string GoToTab = "tab.goTo";
    public const string Terminal = "app.terminal";

    private const ModifierKeys Ctrl = ModifierKeys.Control;
    private const ModifierKeys CtrlShift = ModifierKeys.Control | ModifierKeys.Shift;

    public static IReadOnlyList<ShortcutDefinition> All { get; } =
    [
        new(QuickOpen, "Quick Open: pads, cards, commands and settings", "Navigation", "Ctrl+P", Key.P, Ctrl, ShortcutContext.Global),
        new(CommandPalette, "Command palette (commands only)", "Navigation", "Ctrl+Shift+P  or  Ctrl+K", Key.P, CtrlShift, ShortcutContext.Global)
        {
            Alternates = [(Key.K, Ctrl)]
        },
        new(Find, "Find text in every pad (Quick Open); in an audio or video popup, search its transcript", "Navigation", "Ctrl+F", Key.F, Ctrl, ShortcutContext.Global),
        new(Settings, "Open Settings", "Navigation", "Ctrl+,", Key.OemComma, Ctrl, ShortcutContext.Global),
        new(Sidebar, "Show or hide the sidebar", "Navigation", "Ctrl+\\", Key.Oem5, Ctrl, ShortcutContext.Global),
        new(Theme, "Next theme (Light, Dark, Dracula)", "Navigation", "Alt+T", Key.T, ModifierKeys.Alt, ShortcutContext.Global),
        new(Back, "Back to the previous pad", "Navigation", "Alt+←  or  mouse Back", When: ShortcutContext.Reference),
        new(Forward, "Forward to the next pad", "Navigation", "Alt+→  or  mouse Forward", When: ShortcutContext.Reference),
        new(NextTab, "Next tab", "Navigation", "Ctrl+Tab", When: ShortcutContext.Reference),
        new(PreviousTab, "Previous tab", "Navigation", "Ctrl+Shift+Tab", When: ShortcutContext.Reference),
        new(CloseTab, "Close the tab", "Navigation", "Ctrl+W", When: ShortcutContext.Reference),
        new(ReopenTab, "Reopen the last closed tab", "Navigation", "Ctrl+Shift+T", When: ShortcutContext.Reference),
        new(GoToTab, "Go to tab 1 to 9", "Navigation", "Ctrl+1 … Ctrl+9", When: ShortcutContext.Reference),
        new(Terminal, "Show or hide the terminal", "Navigation", "Ctrl+`  or  Ctrl+J", When: ShortcutContext.Reference),
        new("app.escape", "Close the open panel, or clear the selection", "Navigation", "Esc", When: ShortcutContext.Reference),

        new(NewNote, "New note at the centre of the view", "Cards", "Ctrl+N", Key.N, Ctrl),
        new(AddElement, "Add an element: find it by name", "Cards", "Ctrl+Shift+A", Key.A, CtrlShift, ShortcutContext.Global),
        new("card.quickText", "New quick text where you click", "Cards", "Double-click empty canvas", When: ShortcutContext.Reference),
        new(Paste, "Paste as cards (copied cards, text, images, files)", "Cards", "Ctrl+V", Key.V, Ctrl),
        new(PasteClean, "Paste as clean text (no invisible characters or odd spaces)", "Cards", "Ctrl+Shift+V", Key.V, CtrlShift),
        new(SelectAll, "Select every card", "Cards", "Ctrl+A", Key.A, Ctrl),
        new("card.addToSelection", "Add or remove a card from the selection", "Cards", "Ctrl+click  or  Shift+click", When: ShortcutContext.Reference),
        new(Rename, "Rename the selected card", "Cards", "F2", Key.F2),
        new(Copy, "Copy the selected cards, to paste on any pad (other programs get their text)", "Cards", "Ctrl+C", Key.C, Ctrl, ShortcutContext.CardSelected),
        new(CopyFormatted, "Copy the selected cards with format (Markdown)", "Cards", "Ctrl+Shift+C", Key.C, CtrlShift, ShortcutContext.CardSelected),
        new(Duplicate, "Duplicate the selected cards", "Cards", "Ctrl+D", Key.D, Ctrl, ShortcutContext.CardSelected),
        new(Frameless, "Frameless on/off for the selected cards (border and header show on hover)", "Cards", "Ctrl+Shift+B", Key.B, CtrlShift, ShortcutContext.CardSelected),
        new(Delete, "Delete the selected cards or line (Ctrl+Z brings them back)", "Cards", "Delete", Key.Delete),
        new(Undo, "Undo the last change on this pad", "Cards", "Ctrl+Z", Key.Z, Ctrl),
        new(Redo, "Redo", "Cards", "Ctrl+Y  or  Ctrl+Shift+Z", Key.Y, Ctrl) { Alternates = [(Key.Z, CtrlShift)] },

        new(Bold, "Bold", "Editing", "Ctrl+B", Key.B, Ctrl, ShortcutContext.CardEditorOrSelection),
        new(Italic, "Italic", "Editing", "Ctrl+I", Key.I, Ctrl, ShortcutContext.CardEditorOrSelection),
        new(Format, "Tidy up the content of the selected card", "Editing", "Shift+Alt+F", Key.F, ModifierKeys.Shift | ModifierKeys.Alt, ShortcutContext.CardEditorOrSelection),
        // Always, so the same keys stop the voice wherever the keyboard is.
        new(ReadAloud, "Read the selected text or card aloud, or stop reading (Idrak)", "Editing", "Ctrl+Shift+U", Key.U, CtrlShift, ShortcutContext.Global),
        new("card.fim", "AI completion at the cursor (Idrak)", "Editing", "Ctrl+Space", When: ShortcutContext.Reference),
        new("card.textUndo", "Undo typing inside a card", "Editing", "Ctrl+Z while editing", When: ShortcutContext.Reference),

        new("view.pan", "Pan the view", "View", "Right-drag  or  middle-drag", When: ShortcutContext.Reference),
        new("view.wheel", "Zoom at the cursor", "View", "Mouse wheel", When: ShortcutContext.Reference),
        new(ZoomIn, "Zoom in", "View", "Ctrl+=", Key.OemPlus, Ctrl) { Alternates = [(Key.Add, Ctrl)] },
        new(ZoomOut, "Zoom out", "View", "Ctrl+-", Key.OemMinus, Ctrl) { Alternates = [(Key.Subtract, Ctrl)] },
        new(Fit, "Fit Pad: all cards in view", "View", "Ctrl+0", Key.D0, Ctrl) { Alternates = [(Key.NumPad0, Ctrl)] },
        // Not Ctrl+Shift+0: Windows keeps that one for switching keyboard languages.
        new(FitSelection, "Fit Selection: the selected cards in view", "View", "Alt+0", Key.D0, ModifierKeys.Alt, ShortcutContext.CardSelected),
        new(Export, "Export the pad as a PNG image", "View", "Ctrl+E", Key.E, Ctrl)
    ];

    public static ShortcutDefinition? Get(string id) => All.FirstOrDefault(d => d.Id == id);

    /// <summary>The keys of a shortcut as shown ("Ctrl+D"), or null.</summary>
    public static string? KeysOf(string id) => Get(id)?.Keys;

    /// <summary>
    /// The dispatched shortcut for a key press in the given state, or null. <paramref name="isTyping"/>: focus is in a
    /// text box; <paramref name="inCardEditor"/>: that text box belongs to a card; <paramref name="hasSelection"/>: a
    /// card is selected.
    /// </summary>
    public static ShortcutDefinition? Resolve(Key key, ModifierKeys modifiers, bool isTyping, bool inCardEditor, bool hasSelection) =>
        All.FirstOrDefault(d => d.IsDispatched && d.Matches(key, modifiers) && Applies(d.When, isTyping, inCardEditor, hasSelection));

    private static bool Applies(ShortcutContext when, bool isTyping, bool inCardEditor, bool hasSelection) => when switch
    {
        ShortcutContext.Global => true,
        ShortcutContext.NotTyping => !isTyping,
        ShortcutContext.CardSelected => !isTyping && hasSelection,
        ShortcutContext.CardEditorOrSelection => inCardEditor || (!isTyping && hasSelection),
        _ => false
    };
}
