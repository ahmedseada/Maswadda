using System.Windows;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.Ports;
using Maswadda.Domain.Enums;

namespace Maswadda.App.AskPads;

/// <summary>An answer, or an issue of a repository, being dragged to the pad.</summary>
/// <param name="CanBeTask">Dropped with Shift it becomes a task.</param>
public sealed record DraggedAnswer(string Title, string Text, bool CanBeTask = false);

/// <summary>Puts an AI answer on the open pad as a card (one undo step), when the user asks for it.</summary>
public static class AnswerCards
{
    /// <summary>The drag format of a <see cref="DraggedAnswer"/>.</summary>
    public const string DragFormat = "Maswadda.Answer";

    private const int MaxTitle = 60;

    /// <remarks>The selection stays: a chat beside the pad is about the selected cards.</remarks>
    /// <param name="at">Where it was dropped, or null for a free place in the middle of the view.</param>
    public static async Task AddAsync(BoardViewModel board, INotificationCenter? notifications, string title, string text, Point? at = null, bool asTask = false)
    {
        if (!board.HasActiveBoard)
        {
            notifications?.Publish("No pad is open", "Open a pad first, then add the answer to it.", ToastSeverity.Info);
            return;
        }

        if (at is null)
        {
            Size size = ElementRegistry.Default.Get(CanvasItemType.Text).DefaultSize;
            Point center = board.GetViewportCenterWorld();
            at = board.FreeSpot(center.X - (size.Width / 2), center.Y - (size.Height / 2), size.Width, size.Height);
        }

        string line = title.ReplaceLineEndings(" ").Trim();
        CanvasItemViewModel? card = null;
        await board.RunAsOneStepAsync("Card from an answer", async () =>
        {
            card = await board.CreateTextNoteWithContentAsync(at.Value.X, at.Value.Y, line.Length > MaxTitle ? line[..MaxTitle] + "…" : line, text, select: false);
            if (card is not null && asTask)
            {
                card.Model.SetTask(true, DateTimeOffset.UtcNow);
                card.RefreshFromModel();
                await ((IElementHost)board).SaveElementAsync(card);
            }
        });
        notifications?.Publish("Answer added", "The answer is a card on the open pad now.", ToastSeverity.Success);
    }
}
