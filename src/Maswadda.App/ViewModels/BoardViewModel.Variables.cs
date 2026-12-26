using Maswadda.App.Variables;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Variables;
using Maswadda.Domain.Entities;

namespace Maswadda.App.ViewModels;

/// <summary>The variables of the open pad: telling its cards about changes, where one is used, and renaming it in the cards.</summary>
public sealed partial class BoardViewModel
{
    private PadVariables? _padVariables;

    /// <summary>Set by <see cref="VariablesHost"/>: starts a new variable with this value and name (both may be empty) and gives back its saved name, or null.</summary>
    public Func<string, string, Task<string?>>? NewVariable { get; set; }

    /// <summary>Set by <see cref="VariablesHost"/>: starts a new quick word for this text and ends when it is saved or given up.</summary>
    public Func<string, Task>? NewQuickWord { get; set; }

    private void WatchVariables()
    {
        if (_padVariables is null && AppServices?.GetService(typeof(PadVariables)) is PadVariables variables)
        {
            _padVariables = variables;
            variables.Changed += OnVariablesChanged;
        }
    }

    private void OnVariablesChanged() => _ = _deliveryBus.RunOnUiAsync(() =>
    {
        foreach (CanvasItemViewModel item in Items.Where(i => i.MayUseVariables).ToList())
        {
            item.NotifyVariablesChanged();
        }

        return Task.CompletedTask;
    });

    /// <summary>The cards of the open pad that use the variable, top to bottom, with how often each does.</summary>
    public IReadOnlyList<(CanvasItemViewModel Card, int Count)> UsesOf(string name) =>
        [.. Items.Where(i => i.MayUseVariables)
            .Select(i => (Card: i, Count: StoredVariableText.Count(i.Title, name) + (i.RenamesInBody ? StoredVariableText.Count(i.TextContent, name) : 0)))
            .Where(u => u.Count > 0)
            .OrderBy(u => u.Card.Y).ThenBy(u => u.Card.X)];

    /// <summary>How many cards of the open pad use each name; every card is read once, however many variables there are.</summary>
    public IReadOnlyDictionary<string, int> CardsPerVariable() =>
        Items.Where(i => i.MayUseVariables)
            .SelectMany(i => StoredVariableText.Names(i.Title).Concat(i.RenamesInBody ? StoredVariableText.Names(i.TextContent) : []).Distinct(StringComparer.OrdinalIgnoreCase))
            .CountBy(name => name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(StringComparer.OrdinalIgnoreCase);

    /// <summary>Writes the new name in all cards of the open pad, as one undo step; returns how many cards changed.</summary>
    public async Task<int> RenameVariableInCardsAsync(string oldName, string newName)
    {
        await CommitAllEditsAsync();
        List<CanvasItem> changed = [];
        foreach ((CanvasItemViewModel card, _) in UsesOf(oldName))
        {
            CanvasItem copy = CanvasItemCopy.Clone(card.Model);
            string title = StoredVariableText.Rename(copy.Title, oldName, newName, isJson: false)!;
            if (title != copy.Title)
            {
                copy.Rename(title, _clock.UtcNow);
            }

            if (card.RenamesInBody)
            {
                copy.UpdateText(StoredVariableText.Rename(copy.TextContent, oldName, newName, card.KeepsJson), _clock.UtcNow);
            }

            changed.Add(copy);
        }

        if (changed.Count == 0)
        {
            return 0;
        }

        return await CommitGraphEditAsync(CardGraphEdit.Of($"Rename variable {oldName} to {newName}", changed), syncView: true) is null ? 0 : changed.Count;
    }

    /// <summary>Turns a part of a card's text into a variable: its value is the text, and {{name}} takes its place.</summary>
    public async Task MakeVariableFromSelectionAsync(CanvasItemViewModel item, string fullText, int start, int length)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (NewVariable is null || length <= 0 || start < 0 || start + length > fullText.Length)
        {
            return;
        }

        // Finish editing first, so the editor's own save can't land after the change.
        item.TextContent = fullText;
        await CommitAllEditsAsync();
        await SaveItemTextAsync(item);
        if (await NewVariable(fullText.Substring(start, length), string.Empty) is { } name && string.Equals(item.TextContent, fullText, StringComparison.Ordinal))
        {
            item.TextContent = string.Concat(fullText.AsSpan(0, start), "{{" + name + "}}", fullText.AsSpan(start + length));
            await SaveItemTextAsync(item);
        }
    }
}
