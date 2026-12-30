using Maswadda.App.ViewModels;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Deploy;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;

namespace Maswadda.App.Elements;

/// <inheritdoc />
public sealed class DeployCards(DeployRuns runs, ICanvasItemRepository items, ICardGraphRewriter rewriter, IDialogService dialogs, IDateTimeProvider clock) : IDeployCards
{
    private const double Gap = 44;

    public async Task<Guid?> ChooseAsync(Guid boardId, Guid nearCardId, CancellationToken ct)
    {
        IReadOnlyList<CanvasItem> all = await Task.Run(() => items.GetByBoardIdAsync(boardId, ct), ct);
        CanvasItem[] cards = [.. all.Where(i => i.ItemType == CanvasItemType.Deploy)];
        if (cards.Length == 1)
        {
            return cards[0].Id;
        }

        if (cards.Length > 1)
        {
            DialogChoice? choice = await dialogs.PickAsync("Which Deploy card?", "The published project goes into it.",
                [.. cards.Select(c => new DialogChoice(c.Id.ToString("D"), c.Title, string.Join(", ", Maswadda.Application.Elements.DeployElementCore.Load(c.TextContent).Data.Projects.Take(5).Select(p => p.Name))))], "Choose");
            return choice is null ? null : Guid.Parse(choice.Key);
        }

        ElementDefinition definition = ElementRegistry.Default.Get(CanvasItemType.Deploy);
        CanvasRect? near = all.FirstOrDefault(i => i.Id == nearCardId)?.Bounds;
        CanvasRect place = CanvasRect.Create(near?.Right + Gap ?? 100, near?.Y ?? 100, definition.DefaultSize.Width, definition.DefaultSize.Height);
        while (all.FirstOrDefault(i => i.Bounds.X < place.Right && place.X < i.Bounds.Right && i.Bounds.Y < place.Bottom && place.Y < i.Bounds.Bottom) is { } other)
        {
            place = CanvasRect.Create(place.X, other.Bounds.Bottom + Gap, place.Width, place.Height);
        }

        CanvasItem card = CanvasItem.Create(boardId, CanvasItemType.Deploy, definition.NewTitle, place, StorageMode.Inline, clock.UtcNow, textContent: definition.InitialContent, zIndex: all.Count == 0 ? 1 : all.Max(i => i.ZIndex) + 1);
        await rewriter.ApplyAsync(CardGraphEdit.Of("Add a Deploy card", [card]), ct);
        return card.Id;
    }

    public async Task<Guid> ProjectIdAsync(Guid boardId, Guid cardId, string source, CancellationToken ct) =>
        (await runs.ReadAsync(cardId, ct).ConfigureAwait(false))?.FindSource(source ?? string.Empty)?.Id ?? Guid.NewGuid();

    public async Task AddVersionAsync(Guid boardId, Guid cardId, DeployProject project, DeployVersion version, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (!await runs.ChangeAsync(cardId, $"Publish {project.Name}", core => core.AddVersion(project, version), ct).ConfigureAwait(false))
        {
            throw new DeployException("The Deploy card is not there any more.");
        }
    }
}
