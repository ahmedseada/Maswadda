using Maswadda.App.Elements;

namespace Maswadda.App.ViewModels;

public sealed partial class BoardViewModel
{
    /// <summary>
    /// Gives dragged cards to the card under the mouse when it takes them, like a Request Chain card. They go back to where they were.
    /// False when nothing takes them, so that this was a normal move.
    /// </summary>
    public async Task<bool> TryDropOnCardAsync(IReadOnlyList<(CanvasItemViewModel Item, double StartX, double StartY)> dragged, double x, double y)
    {
        ArgumentNullException.ThrowIfNull(dragged);
        List<CanvasItemViewModel> cards = [.. dragged.Select(d => d.Item)];
        CanvasItemViewModel? under = Items.Where(i => !cards.Contains(i) && x >= i.X && x <= i.X + i.Width && y >= i.Y && y <= i.Y + i.Height).MaxBy(i => i.ZIndex);
        if (under is not ITakesCards taker || !taker.CanTake(cards))
        {
            return false;
        }

        foreach ((CanvasItemViewModel item, double startX, double startY) in dragged)
        {
            item.UpdatePositionFromDrag(startX, startY, _clock.UtcNow);
        }

        try
        {
            await taker.TakeAsync(cards);
        }
        catch (Exception ex)
        {
            ReportFault("Drop Cards on a Card", ex);
        }

        return true;
    }
}
