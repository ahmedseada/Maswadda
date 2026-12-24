using System.Windows;
using System.Windows.Input;
using Maswadda.App.ViewModels;
using Maswadda.Application.Ai;
using Maswadda.Application.MyWeek;
using Maswadda.Application.Ports;
using Maswadda.Domain.Enums;

namespace Maswadda.App.MyWeek;

/// <summary>
/// "My week" (O10) in the tasks panel: Maswadda collects the last seven days, the user's chat model writes only the short
/// text above the lists, and the result becomes one card of the open pad after the user has seen it.
/// </summary>
public sealed class MyWeekViewModel
{
    private const string Feature = "My Week";
    private static readonly Size CardSize = new(460, 520);

    private readonly BoardViewModel _board;
    private readonly WeekReportService _week;
    private readonly IWeekSummaryPort _summary;
    private readonly IDialogService _dialogs;
    private readonly IUiDeliveryBus _bus;
    private readonly INotificationCenter _notifications;
    private readonly ISettingsService _settings;
    private readonly TasksDashboardViewModel? _tasks;

    public MyWeekViewModel(
        BoardViewModel board,
        WeekReportService week,
        IWeekSummaryPort summary,
        IDialogService dialogs,
        IUiDeliveryBus bus,
        INotificationCenter notifications,
        ISettingsService settings,
        TasksDashboardViewModel? tasks = null)
    {
        _board = board ?? throw new ArgumentNullException(nameof(board));
        _week = week ?? throw new ArgumentNullException(nameof(week));
        _summary = summary ?? throw new ArgumentNullException(nameof(summary));
        _dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
        _bus = bus ?? throw new ArgumentNullException(nameof(bus));
        _notifications = notifications ?? throw new ArgumentNullException(nameof(notifications));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _tasks = tasks;
        MyWeekCommand = new AsyncRelayCommand(CreateAsync, onError: ex => _notifications.ReportCrash(Feature, ex));
        if (tasks is not null)
        {
            tasks.MyWeekCommand = MyWeekCommand;
        }
    }

    public ICommand MyWeekCommand { get; }

    public async Task CreateAsync()
    {
        if (_board.ActiveBoard is not { } pad)
        {
            Tell("Open a pad first: the card is put on it.");
            return;
        }

        _tasks?.Close();
        await _board.CommitAllEditsAsync().ConfigureAwait(true);
        WeekReport report = await _week.CollectAsync().ConfigureAwait(true);
        if (report.IsEmpty)
        {
            Tell($"No card changed in the last {WeekReportService.Days} days.");
            return;
        }

        AiResult<string> summary = _settings.Current.EnableAiFeatures
            ? await _board.AnswerPreviews.RunAsync(Feature, (preview, ct) => _summary.SummarizeAsync(WeekReportText.ToFacts(report), report.IsArabic, preview, ct)).ConfigureAwait(false)
            : AiResult<string>.NotConfigured(AiGuidance.AiOff("The summary"));
        if (!summary.IsSuccess && summary.Message == AiGuidance.Cancelled(Feature))
        {
            return; // the user stopped it, so no card either
        }

        string? note = summary.IsSuccess ? null
            : summary.Status == AiCapabilityStatus.NotConfigured
                ? $"{(report.IsArabic ? "الملخص يحتاج إلى نموذج محادثة." : "The summary needs a chat model.")} {summary.Message}"
                : $"{(report.IsArabic ? "لم يُكتب الملخص." : "The summary was not written.")} {summary.Message}";
        string title = WeekReportText.TitleOf(report);
        string card = WeekReportText.ToMarkdown(report, summary.Value, note);
        await _bus.RunOnUiAsync(async () =>
        {
            bool add = await _dialogs.ConfirmDocumentAsync(
                title,
                summary.IsSuccess ? "The lists come from your cards. The text above them is the model's: check it." : "The lists come from your cards.",
                card,
                "Add to this pad",
                "Discard").ConfigureAwait(true);
            if (!add)
            {
                return;
            }

            if (_board.ActiveBoard?.Id != pad.Id)
            {
                Tell("Another pad was opened meanwhile, so the card was not added.");
                return;
            }

            await AddCardAsync(title, card).ConfigureAwait(true);
        }).ConfigureAwait(false);
    }

    private async Task AddCardAsync(string title, string markdown)
    {
        Point center = _board.GetViewportCenterWorld();
        Point at = _board.FreeSpot(center.X - CardSize.Width / 2, center.Y - CardSize.Height / 2, CardSize.Width, CardSize.Height);
        await _board.RunAsOneStepAsync($"Add “{title}”", async () =>
        {
            CanvasItemViewModel? card = await _board.CreateElementAtAsync(
                CanvasItemType.Code, at.X, at.Y, title, markdown, codeLanguage: "markdown", enterEditMode: false, size: CardSize).ConfigureAwait(true);
            if (card is not null)
            {
                _board.SelectByIds([card.Id]);
                _board.CenterOnItem(card.Id);
            }
        }).ConfigureAwait(true);
        Tell("Added to this pad. Open the card to use its links.");
    }

    private void Tell(string message) => _notifications.Publish(Feature, message, ToastSeverity.Info, NotificationCategory.Feature);
}
