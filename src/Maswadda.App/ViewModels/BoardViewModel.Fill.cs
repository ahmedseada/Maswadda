namespace Maswadda.App.ViewModels;

/// <summary>The place of ✦ (W18) on a board.</summary>
public sealed partial class BoardViewModel
{
    /// <summary>Opens the box that fills a card; null in a window that does not offer it.</summary>
    public Func<CanvasItemViewModel, Task>? FillCard { get; set; }
}
