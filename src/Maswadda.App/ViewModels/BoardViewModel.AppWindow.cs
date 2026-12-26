using Maswadda.App.Actions;
using Maswadda.Application.CardGraph;
using Maswadda.Domain.Entities;

namespace Maswadda.App.ViewModels;

/// <summary>What lets several windows show the same pad: each has its own board, and all of them follow what is stored.</summary>
public sealed partial class BoardViewModel
{
    /// <summary>This board is in the window of a card or pad that runs as an app.</summary>
    public bool IsAppWindow { get; internal set; }

    /// <summary>Which actions the window has no place for; null when all are offered.</summary>
    internal Func<ActionDescriptor, bool>? HidesAction { get; set; }

    /// <summary>Saves what is typed on any card, before the user goes on in another window with the same card.</summary>
    internal async Task CommitTypedInAsync()
    {
        await CommitAllEditsAsync();
        foreach (CanvasItemViewModel item in Items.ToList())
        {
            await item.CommitTypedAsync();
        }
    }

    /// <summary>
    /// Shows stored cards that this board does not have or has older. A card with something newer in this window is left alone.
    /// Returns the ids that have to wait.
    /// </summary>
    internal IReadOnlyList<Guid> TakeStored(IReadOnlyDictionary<Guid, CanvasItem?> cards, IReadOnlyList<CanvasConnection> lines)
    {
        if (ActiveBoard is null)
        {
            return [];
        }

        var waiting = new List<Guid>();
        var gone = new List<CanvasItem>();
        var news = new List<CanvasItem>();
        Dictionary<Guid, CanvasItemViewModel> here = Items.ToDictionary(i => i.Id);
        foreach ((Guid id, CanvasItem? stored) in cards)
        {
            CanvasItemViewModel? shown = here.GetValueOrDefault(id);
            if (stored is null)
            {
                if (shown is not null)
                {
                    gone.Add(shown.Model);
                }
            }
            else if (shown is null)
            {
                news.Add(stored);
            }
            else if (!CanvasItemCopy.SameState(shown.Model, stored))
            {
                if (shown.Model.UpdatedAt > stored.UpdatedAt || shown.IsTypedIn)
                {
                    waiting.Add(id);
                }
                else
                {
                    news.Add(stored);
                }
            }
        }

        HashSet<Guid> storedLines = [.. lines.Select(l => l.Id)];
        HashSet<Guid> shownLines = [.. Connections.Select(c => c.Id)];
        List<CanvasConnection> linesGone = [.. Connections.Where(c => !storedLines.Contains(c.Id)).Select(c => c.Model)];
        List<CanvasConnection> linesNew = [.. lines.Where(l => !shownLines.Contains(l.Id))];
        if (gone.Count + news.Count + linesGone.Count + linesNew.Count > 0)
        {
            MirrorOthers(new CanvasChangeSet("Changed in another window", gone, news, linesGone, linesNew));
        }

        return waiting;
    }
}
