using System.Windows;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.Ports;
using Maswadda.Domain.Enums;

namespace Maswadda.App.AskPads;

/// <summary>Puts an AI answer on the open pad as a card (one undo step), when the user asks for it.</summary>
internal static class AnswerCards
{
    private const int MaxTitle = 60;

    /// <param name="at">Where it was dropped, or null for a free place in the middle of the view.</param>
    public static async Task<bool> AddAsync(BoardViewModel board, INotificationCenter notifications, string title, string text, Point? at = null)
    {
        if (!board.HasActiveBoard)
        {
            notifications.Publish("No pad is open", "Open a pad first, then add the answer to it.", ToastSeverity.Info);
            return false;
        }

        if (at is null)
        {
            Size size = ElementRegistry.Default.Get(CanvasItemType.Text).DefaultSize;
            Point center = board.GetViewportCenterWorld();
            at = board.FreeSpot(center.X - (size.Width / 2), center.Y - (size.Height / 2), size.Width, size.Height);
        }

        string line = title.ReplaceLineEndings(" ").Trim();
        await board.CreateTextNoteWithContentAsync(at.Value.X, at.Value.Y, line.Length > MaxTitle ? line[..MaxTitle] + "…" : line, text);
        return true;
    }
}
