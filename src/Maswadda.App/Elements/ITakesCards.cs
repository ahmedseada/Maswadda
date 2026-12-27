using Maswadda.App.ViewModels;

namespace Maswadda.App.Elements;

/// <summary>A card on which other cards of the pad can be dropped. The dropped cards stay where they were.</summary>
public interface ITakesCards
{
    bool CanTake(IReadOnlyList<CanvasItemViewModel> cards);

    Task TakeAsync(IReadOnlyList<CanvasItemViewModel> cards);
}
