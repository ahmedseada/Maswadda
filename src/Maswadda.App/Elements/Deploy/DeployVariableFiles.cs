using Maswadda.Application.CardGraph;
using Maswadda.Application.Deploy;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Microsoft.Extensions.Logging;

namespace Maswadda.App.Elements;

/// <summary>
/// The files with the variables of Deploy cards follow their cards: a copied card gets one of its own, and what no undo can bring back
/// leaves none behind.
/// </summary>
public sealed class DeployVariableFiles : IDisposable
{
    private readonly DateTime _started = DateTime.UtcNow;
    private readonly ICanvasItemRepository _items;
    private readonly IVariableStore _store;
    private readonly VariableSetter _setter;
    private readonly ICanvasChangeHistory _history;
    private readonly ILogger<DeployVariableFiles> _logger;

    public DeployVariableFiles(ICanvasItemRepository items, IVariableStore store, VariableSetter setter, ICanvasChangeHistory history, ILogger<DeployVariableFiles> logger)
    {
        (_items, _store, _setter, _history, _logger) = (items, store, setter, history, logger);
        _history.Changed += OnHistoryChanged;
    }

    /// <summary>At the start of the program no undo can bring a card or project back.</summary>
    public Task CleanUpAsync() => Task.Run(async () =>
    {
        try
        {
            foreach (Guid card in await _store.CardsAsync(_started).ConfigureAwait(false))
            {
                CanvasItem? item = await _items.GetByIdAsync(card).ConfigureAwait(false);
                if (item?.ItemType != CanvasItemType.Deploy)
                {
                    await _store.DeleteAsync(card).ConfigureAwait(false);
                    continue;
                }

                DeployElementCore core = DeployElementCore.Load(item.TextContent);
                if (core.Data.Projects.Count > 0)
                {
                    HashSet<Guid> there = [.. core.Data.Projects.Select(p => p.Id)];
                    HashSet<string> lists = [.. core.Lists.Select(l => DeployVariables.KeyOf(l.Id))];
                    DeployVariables all = await _store.ReadAsync(card).ConfigureAwait(false);
                    if (all.Projects.Keys.Concat(all.Asked.Keys).Concat(all.Suggested.Select(s => s.Project)).Any(p => !there.Contains(p)) || all.SameAs.Count > 0 || all.Card.Keys.Any(k => !lists.Contains(k)))
                    {
                        await _store.ChangeAsync(card, v => v.OnlyFor(there).OnlyLists(lists)).ConfigureAwait(false);
                    }
                }
                else if (string.IsNullOrWhiteSpace(item.TextContent) || core.Save() == item.TextContent)
                {
                    await _store.DeleteAsync(card).ConfigureAwait(false); // it was cleared; one that can't be read is not for this to judge
                }
            }
        }
        catch (Exception ex) when (ex is DeployException or System.IO.IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("The variables of deleted Deploy cards could not be removed ({Type}).", ex.GetType().Name);
        }
    });

    public void Dispose() => _history.Changed -= OnHistoryChanged;

    private void OnHistoryChanged(CanvasChangeEvent evt)
    {
        CanvasChangeSet change = evt.Kind == CanvasChangeKind.Undone ? evt.Change.Inverse() : evt.Change;
        foreach (CanvasItem item in change.ItemsAfter.Where(i => i.ItemType == CanvasItemType.Deploy))
        {
            if (DeployElementCore.Load(item.TextContent).Data.CopyOf is { } copy && copy.Card != item.Id)
            {
                _ = CopyAsync(item.Id, copy);
            }
        }
    }

    private async Task CopyAsync(Guid card, DeployCopy copy)
    {
        try
        {
            await _setter.CopyAsync(copy.Card, card, copy.OldProjectOf).ConfigureAwait(false);
        }
        catch (DeployException ex)
        {
            _logger.LogWarning("The variables of a copied Deploy card could not be copied ({Type}).", ex.GetType().Name);
        }
    }
}
