using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using Maswadda.App.ViewModels;
using Maswadda.Application.Ai;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;

namespace Maswadda.App.AskPads;

/// <summary>A card the answer was made from.</summary>
public sealed class AskPadsSourceRow(PadsAnswerSource source, string padName, ICommand openCommand)
{
    public PadsAnswerSource Source { get; } = source;
    public string Number { get; } = $"[{source.Number}]";
    public string Title { get; } = string.IsNullOrWhiteSpace(source.Title) ? "Untitled" : source.Title;
    public string PadName { get; } = padName;
    public string Passage { get; } = source.Passage.ReplaceLineEndings(" ");
    public ICommand OpenCommand { get; } = openCommand;
    public string ToolTip => $"Go to “\u2068{Title}\u2069” on the pad “\u2068{PadName}\u2069”";

    public FlowDirection Direction { get; } =
        TextDirectionRules.DetectRightToLeft(source.Title, source.Passage) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
}

/// <summary>
/// "Ask my pads": one question over every pad, answered while it is written, with the cards it came from. The answer is only
/// shown; it becomes a card when the user says so.
/// </summary>
public sealed class AskPadsViewModel : DrawerViewModelBase, IDisposable
{
    private readonly IAskPadsPort _port;
    private readonly BoardViewModel _board;
    private readonly IUiDeliveryBus _bus;
    private readonly INotificationCenter _notifications;
    private Func<Guid, string?>? _padName;
    private Func<Guid, Guid, Task>? _openCard;
    private CancellationTokenSource? _running;
    private string _question = string.Empty;
    private string _asked = string.Empty;
    private string? _finished;
    private AnswerPreview? _answer;
    private string? _message;
    private string? _notice;
    private string? _sourcesHeading;

    public AskPadsViewModel(IAskPadsPort port, BoardViewModel board, IUiDeliveryBus bus, INotificationCenter notifications)
        : base(ex => notifications.ReportCrash("Ask my pads", ex))
    {
        _port = port;
        _board = board;
        _bus = bus;
        _notifications = notifications;
        AskCommand = new AsyncRelayCommand(() => AskAsync(Question), () => !string.IsNullOrWhiteSpace(Question), Report, allowReentrancy: true);
        StopCommand = new RelayCommand(Stop, onError: Report);
        SaveCommand = new AsyncRelayCommand(SaveAsync, () => CanSave, Report);
    }

    public ICommand AskCommand { get; }

    public ICommand StopCommand { get; }

    /// <summary>Puts the finished answer and its sources on the open pad as a card.</summary>
    public ICommand SaveCommand { get; }

    public ObservableCollection<AskPadsSourceRow> Sources { get; } = [];

    public string Question
    {
        get => _question;
        set
        {
            if (SetProperty(ref _question, value ?? string.Empty))
            {
                NotifyCommands(AskCommand);
            }
        }
    }

    /// <summary>The answer so far; null before the first question.</summary>
    public AnswerPreview? Answer
    {
        get => _answer;
        private set => SetProperty(ref _answer, value);
    }

    /// <summary>What is going on, or why there is no answer; null while an answer is shown.</summary>
    public string? Message
    {
        get => _message;
        private set => SetProperty(ref _message, value);
    }

    /// <summary>That the search ran by keywords only, and why.</summary>
    public string? Notice
    {
        get => _notice;
        private set => SetProperty(ref _notice, value);
    }

    public string? SourcesHeading
    {
        get => _sourcesHeading;
        private set => SetProperty(ref _sourcesHeading, value);
    }

    public bool IsAsking => _running is not null;

    public bool CanSave => _finished is not null;

    /// <summary>Connects the panel to the shell: pad names and opening a card (its open tab, else a new one).</summary>
    public void AttachShell(Func<Guid, string?> padName, Func<Guid, Guid, Task> openCard) => (_padName, _openCard) = (padName, openCard);

    /// <summary>Opens the panel and answers <paramref name="question"/>; a question still being answered is dropped.</summary>
    public async Task AskAsync(string question)
    {
        question = question.Trim();
        if (question.Length == 0)
        {
            return;
        }

        _running?.Cancel();
        using var running = new CancellationTokenSource();
        Answer?.Close();
        var answer = new AnswerPreview(question, _bus, _ => running.Cancel());
        Question = question;
        _asked = question;
        Sources.Clear();
        (Answer, SourcesHeading, Notice) = (answer, null, null);
        Message = "Searching your pads…";
        answer.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AnswerPreview.HasText) && _running == running)
            {
                Message = answer.HasText ? null : "Writing the answer…";
            }
        };
        SetState(running, null);
        IsOpen = true;

        AiResult<PadsAnswer> result;
        try
        {
            result = await Task.Run(() => _port.AskAsync(question, answer, running.Token));
        }
        catch (OperationCanceledException)
        {
            result = AiResult<PadsAnswer>.Fail(AiGuidance.Cancelled("Ask my pads"));
        }
        catch (Exception ex)
        {
            result = AiResult<PadsAnswer>.Fail($"Your pads could not be asked: {ex.Message}");
        }

        if (_running != running)
        {
            return; // another question took its place
        }

        if (running.IsCancellationRequested)
        {
            Message = answer.HasText ? "Stopped. The answer is not finished." : "Stopped.";
            SetState(null, null);
        }
        else if (result.Value is { } value)
        {
            Show(answer, value);
        }
        else
        {
            answer.Report(string.Empty);
            Message = result.Message;
            SetState(null, null);
        }
    }

    public bool CloseOnEscape()
    {
        bool wasOpen = IsOpen;
        Close();
        return wasOpen;
    }

    /// <summary>Stops the answer being written (the app is closing).</summary>
    public void Dispose() => Stop();

    private void Show(AnswerPreview answer, PadsAnswer value)
    {
        Notice = value.Notice;
        if (value.Text is null)
        {
            Message = ScriptDriftGuard.IsPrimarilyArabic(_asked)
                ? "لا يوجد في لوحاتك شيء عن هذا السؤال."
                : "Your pads do not say anything about this.";
            SetState(null, null);
            return;
        }

        answer.Report(value.Text);
        Message = null;
        bool cites = value.Cited.Count > 0;
        SourcesHeading = cites ? "Sources" : "The answer names no source. It was given these cards:";
        foreach (PadsAnswerSource source in cites ? value.Cited : value.Read)
        {
            Sources.Add(new AskPadsSourceRow(source, _padName?.Invoke(source.BoardId) ?? "another pad",
                new AsyncRelayCommand(() => _openCard?.Invoke(source.BoardId, source.ItemId) ?? Task.CompletedTask, onError: Report)));
        }

        SetState(null, value.Text);
    }

    private void Stop()
    {
        Answer?.Close();
        _running?.Cancel();
    }

    private async Task SaveAsync()
    {
        if (_finished is not { } text)
        {
            return;
        }

        string sources = string.Join('\n', Sources.Select(s => $"{s.Number} {s.Title} ({s.PadName})"));
        if (await AnswerCards.AddAsync(_board, _notifications, _asked, $"{text}\n\n{SourcesHeading?.TrimEnd(':')}:\n{sources}"))
        {
            _notifications.Publish("Answer added", "The answer is a card on the open pad now.", ToastSeverity.Success);
        }
    }

    private void SetState(CancellationTokenSource? running, string? finished)
    {
        (_running, _finished) = (running, finished);
        OnPropertyChanged(nameof(IsAsking));
        OnPropertyChanged(nameof(CanSave));
        NotifyCommands(SaveCommand);
    }

    private void Report(Exception ex) => _notifications.ReportCrash("Ask my pads", ex);
}
