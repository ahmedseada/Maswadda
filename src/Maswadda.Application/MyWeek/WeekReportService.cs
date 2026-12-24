using Maswadda.Application.CardGraph;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.Application.MyWeek;

/// <summary>A line of the report: a card (or one of its checklist rows) and where it is.</summary>
public sealed record WeekEntry(Guid BoardId, string BoardTitle, Guid ItemId, string Text, bool IsNew = false);

/// <summary>What happened in the last seven days, collected from the cards by their dates; no model is involved.</summary>
/// <param name="OlderOpenTasks">Open tasks on cards that did not change this week.</param>
public sealed record WeekReport(
    DateTimeOffset From,
    DateTimeOffset To,
    IReadOnlyList<WeekEntry> Decisions,
    IReadOnlyList<WeekEntry> Finished,
    IReadOnlyList<WeekEntry> Open,
    IReadOnlyList<WeekEntry> Changed,
    int OlderOpenTasks)
{
    public bool IsEmpty => Decisions.Count + Finished.Count + Open.Count + Changed.Count == 0;

    /// <summary>Written in Arabic when the cards are mainly Arabic.</summary>
    public bool IsArabic => ScriptDriftGuard.IsPrimarilyArabic(string.Join('\n', Decisions.Concat(Finished).Concat(Open).Concat(Changed).Select(e => e.Text)));
}

/// <summary>Collects the week's cards, tasks and decisions of every pad (O10). Secret cards are left out.</summary>
public sealed class WeekReportService(IBoardRepository boards, ICanvasItemRepository items, IDateTimeProvider clock, ICardPlainTextProvider plainText)
{
    public const int Days = 7;
    private const int LabelLength = 90;

    private static readonly string[] DecisionWords = ["decision:", "decided:", "we decided", "قرار:", "القرار:", "قررنا"];

    public async Task<WeekReport> CollectAsync(CancellationToken ct = default)
    {
        DateTimeOffset to = clock.UtcNow;
        DateTimeOffset from = to.AddDays(-Days);
        List<WeekEntry> decisions = [], finished = [], open = [];
        var changed = new List<(DateTimeOffset At, WeekEntry Entry)>();
        int olderOpen = 0;
        foreach (Board board in await boards.GetAllAsync(ct).ConfigureAwait(false))
        {
            List<CanvasItem> cards = (await items.GetByBoardIdAsync(board.Id, ct).ConfigureAwait(false))
                .Where(i => i.ItemType is not (CanvasItemType.Secret or CanvasItemType.Frame or CanvasItemType.BoardPortal) && !WeekReportText.IsReport(i))
                .ToList();
            HashSet<Guid> thisWeek = [.. cards.Where(i => i.UpdatedAt >= from).Select(i => i.Id)];
            foreach (TaskEntry task in TaskDashboardService.CollectTasks(board.Id, cards).Where(t => !string.IsNullOrWhiteSpace(t.Text)))
            {
                if (!thisWeek.Contains(task.ItemId))
                {
                    olderOpen += task.IsDone ? 0 : 1;
                    continue;
                }

                (task.IsDone ? finished : open).Add(new WeekEntry(board.Id, board.Title, task.ItemId, Shorten(task.Text)));
            }

            foreach (CanvasItem card in cards.Where(i => thisWeek.Contains(i.Id)))
            {
                string text = plainText.GetPlainText(card)?.Trim() ?? string.Empty;
                if (text.Length == 0)
                {
                    continue;
                }

                var entry = new WeekEntry(board.Id, board.Title, card.Id, Shorten(text), card.CreatedAt >= from);
                if (IsDecision(card, text))
                {
                    decisions.Add(entry);
                }
                else
                {
                    changed.Add((card.UpdatedAt, entry));
                }
            }
        }

        return new WeekReport(from, to, decisions, finished, open, [.. changed.OrderByDescending(c => c.At).Select(c => c.Entry)], olderOpen);
    }

    /// <summary>A Decision Matrix, a card that Auto-tag marked as a decision, or a text that begins like one.</summary>
    private static bool IsDecision(CanvasItem card, string text) =>
        card.ItemType == CanvasItemType.DecisionMatrix
        || (IsDecisionColor(card.AccentColor) && IsDecisionColor(card.BorderColor))
        || text.Split('\n').Take(2).Any(line => DecisionWords.Any(w => line.TrimStart().StartsWith(w, StringComparison.OrdinalIgnoreCase)));

    private static bool IsDecisionColor(string? hex) => string.Equals(hex, CardClassificationResult.DecisionColorHex, StringComparison.OrdinalIgnoreCase);

    private static string Shorten(string text)
    {
        string line = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return line.Length > LabelLength ? $"{line[..(LabelLength - 1)].TrimEnd()}…" : line;
    }
}
