using System.Windows;
using System.Windows.Input;
using Maswadda.App.ViewModels;

namespace Maswadda.App.Elements;

/// <summary>A pad chosen in a picker.</summary>
public sealed record ElementBoardChoice(Guid BoardId, string Title);

/// <summary>UI services an element may need while creating a new card (prompts and pickers).</summary>
public interface IElementCreationServices
{
    /// <summary>Asks for a line of text; null when cancelled.</summary>
    Task<string?> PromptAsync(string title, string message, string initialValue = "", string? placeholder = null, string confirmLabel = "Add");

    /// <summary>Lets the user pick another pad (creating one when none exists); null when cancelled.</summary>
    Task<ElementBoardChoice?> PickBoardAsync(string title);

    /// <summary>Folder picker; null when cancelled.</summary>
    string? PickFolder(string title);

    /// <summary>File picker; null when cancelled.</summary>
    string? PickFile(string title, string filter);
}

/// <summary>Where and on which board a new element is created.</summary>
public sealed record ElementCreationContext(BoardViewModel Board, Point Center, IElementCreationServices Services)
{
    /// <summary>Top-left corner that centres a card of <paramref name="size"/> on <see cref="Center"/>.</summary>
    public Point TopLeftFor(Size size) => new(Center.X - (size.Width / 2.0), Center.Y - (size.Height / 2.0));
}

/// <summary>An element that takes a paste (Ctrl+V) while it is selected or has the focus.</summary>
public interface IPasteTarget
{
    /// <summary>False when the clipboard has nothing for it: the pad then pastes as usual.</summary>
    Task<bool> PasteAsync();
}

/// <summary>Board-wide settings pushed into every element (elements ignore what they do not use).</summary>
public sealed record ElementBoardSettings(bool ShowCodeLineNumbers);

/// <summary>
/// What an element sees of the surface it lives on when it builds actions: the board's commands (which act on the
/// selected card) and the current AI and double-click preferences.
/// </summary>
public sealed record ElementActionContext(BoardViewModel Board, bool IsAiEnabled, bool OpenPreviewOnDoubleClick);

/// <summary>
/// Adds actions of an app feature to every card's action list (popover, context menu, palette), e.g. the narrated
/// tour and flashcards. Register it in <see cref="BoardViewModel.CardActionProviders"/>; it runs after the element's own
/// <c>ContributeActions</c>, so features never touch element classes. An <see cref="ElementDefinition"/> that implements
/// it is registered automatically from the registry (actions an element type offers on other cards).
/// </summary>
public interface ICardActionProvider
{
    void ContributeCardActions(CanvasItemViewModel element, Actions.ActionList actions, ElementActionContext context);
}

/// <summary>
/// Adds actions of an app feature to single rows of a list card, e.g. "Send this task to Agent…". Register it in
/// <see cref="BoardViewModel.ListRowActionProviders"/>; <see cref="ListRowActions"/> shows them in the row's menu and, for
/// an action with an icon, as a button on the row.
/// </summary>
public interface IListRowActionProvider
{
    /// <summary>The actions for <paramref name="row"/> now; empty when there are none.</summary>
    IEnumerable<Actions.ActionDescriptor> GetRowActions(StructuredListElementViewModel list, ListRowViewModel row);
}

/// <summary>What a row key changed: the row to type in now (null: stay) with the place of the cursor, and the save that follows.</summary>
public sealed record RowEdit(object? Focus, int Caret, Task Saved);

/// <summary>A card of rows, as the shared row keyboard (<see cref="ElementBehaviors"/> RowEditing) and row menu see it.</summary>
public interface IRowKeys
{
    /// <summary>Does what the key means on this row; null leaves the key to the text box.</summary>
    RowEdit? Edit(ElementBehaviors.RowKeyAction action, object row, int caret);

    /// <summary>Takes a pasted text over the selection; null leaves it to the text box.</summary>
    RowEdit? Paste(object row, int start, int length, string text) => null;

    /// <summary>The card's own entries in the menu of a row.</summary>
    IReadOnlyList<Actions.ActionDescriptor> RowActions(object row) => [];
}

/// <summary>An item of a list that shows several rows beside each other.</summary>
public interface IRowGroup
{
    IReadOnlyCollection<object> Rows { get; }
}

/// <summary>
/// The surface hosting element view models (the board). Elements call it to persist themselves and to select
/// themselves; it is null in unit tests that build a view model on its own.
/// </summary>
public interface IElementHost
{
    /// <summary>Selects the element (Ctrl adds to the selection) without starting a drag.</summary>
    void SelectElement(CanvasItemViewModel element, bool additive = false);

    /// <summary>Ends an edit: saves the element's text.</summary>
    Task CommitElementEditAsync(CanvasItemViewModel element);

    /// <summary>Persists every column of the element's model (after the element mutated it).</summary>
    Task SaveElementAsync(CanvasItemViewModel element);

    /// <summary>Persists the element's title (inline rename).</summary>
    Task SaveElementTitleAsync(CanvasItemViewModel element);

    /// <summary>
    /// Card-title inline rename through the shared <c>InlineRename</c> behaviour on the chrome's title (parameter: the
    /// element): begin selects the card and starts renaming (double-click; F2 uses the board's rename command), commit
    /// saves a changed title (Enter or focus loss), cancel restores the stored title (Escape).
    /// </summary>
    ICommand BeginRenameItemCommand { get; }

    /// <inheritdoc cref="BeginRenameItemCommand"/>
    ICommand CommitRenameItemCommand { get; }

    /// <inheritdoc cref="BeginRenameItemCommand"/>
    ICommand CancelRenameItemCommand { get; }

    Task ToggleElementFoldAsync(CanvasItemViewModel element);

    Task ToggleElementTaskDoneAsync(CanvasItemViewModel element);

    /// <summary>Asks, then puts the element's content back to a new card's as one undo step. The card itself stays.</summary>
    Task ClearElementAsync(CanvasItemViewModel element);

    /// <summary>Shows the element in another of its modes as one undo step.</summary>
    Task SwitchElementModeAsync(CanvasItemViewModel element, Domain.Enums.CanvasItemType mode);

    /// <summary>Tidies the element's content as one undo step, or says why it can't.</summary>
    Task FormatElementAsync(CanvasItemViewModel element);

    /// <summary>Asks the user for a line of text (e.g. a custom emoji); null when cancelled or unavailable.</summary>
    Task<string?> PromptAsync(string title, string message, string initialValue = "");

    /// <summary>Fill-in-the-middle completion at the caret of an element editor (Ctrl+Space).</summary>
    Task CompleteFimAsync(CanvasItemViewModel element, string prefix, string suffix);

    ElementActionContext CreateActionContext();

    /// <summary>The card says it is in another panel now, or in none.</summary>
    void OnPanelChanged(CanvasItemViewModel element)
    {
    }
}
