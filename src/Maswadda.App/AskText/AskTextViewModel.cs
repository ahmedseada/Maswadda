using System.Windows;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.Ai;
using Maswadda.Application.Documents;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;

namespace Maswadda.App.AskText;

/// <summary>A passage under the answer; clicking it opens its place.</summary>
public sealed record AskTextSource(LongTextSource Source, ICommand OpenCommand)
{
    public string Label => $"[{Source.Number}] {Source.Label}";
}

/// <summary>
/// Reads and asks what a card holds: a PDF, a web page or a folder. The panel (question, answer, sources) is over the canvas, or in the
/// card's preview while that is open. Nothing reaches the pad before the user asks for it.
/// </summary>
public sealed partial class AskTextViewModel : ObservableObject, ICardActionProvider
{
    private readonly IPdfTextPort _pdfText;
    private readonly ILongTextAnswerPort _answers;
    private readonly WebPageText _webPages;
    private readonly IAiTextAssistant _assistant;
    private readonly FolderText _folders;
    private readonly IShellLauncherPort _shell;
    private readonly INotificationCenter _notifications;
    private readonly IUiDeliveryBus _bus;
    private BoardViewModel? _board;
    private QuickPreviewViewModel? _preview;
    private CanvasItemViewModel? _previewed;
    private Subject? _subject;
    private AskedText? _text;
    private AnswerPreview? _live;
    private CancellationTokenSource? _running;
    private string _question = string.Empty;
    private string _asked = string.Empty;
    private string? _answer;
    private string? _message;

    public AskTextViewModel(
        IPdfTextPort pdfText,
        ILongTextAnswerPort answers,
        WebPageText webPages,
        IAiTextAssistant assistant,
        FolderText folders,
        IShellLauncherPort shell,
        INotificationCenter notifications,
        IUiDeliveryBus bus)
    {
        (_pdfText, _answers, _webPages, _assistant) = (pdfText, answers, webPages, assistant);
        (_folders, _shell, _notifications, _bus) = (folders, shell, notifications, bus);
        AskCommand = new AsyncRelayCommand(
            () => CanAsk ? RunAsync(Question.Trim(), (text, live, ct) => _answers.AskAsync(_subject!.Feature, text.Parts, _asked, live, ct)) : Task.CompletedTask,
            () => CanAsk);
        AskPreviewedCommand = new RelayCommand(() => OpenFor(_previewed));
        AddAsCardCommand = new AsyncRelayCommand(AddAsCardAsync, () => HasAnswer);
        CloseCommand = new RelayCommand(Close);
    }

    /// <summary>What a card holds, ready to ask: its parts, what to tell about them, and how a source is opened.</summary>
    private sealed record AskedText(IReadOnlyList<LongTextPart> Parts, string? Notice, Action<LongTextSource> Open);

    /// <summary>The card that is asked, what it is called in the panel, and how its text is read (once for the open panel).</summary>
    private sealed record Subject(
        CanvasItemViewModel Card, AiFeatureId Feature, string Name, Func<IProgress<string>, CancellationToken, Task<AiResult<AskedText>>> LoadAsync);

    public AsyncRelayCommand AskCommand { get; }

    /// <summary>Opens the panel for the card in the preview.</summary>
    public ICommand AskPreviewedCommand { get; }

    public AsyncRelayCommand AddAsCardCommand { get; }

    public ICommand CloseCommand { get; }

    public bool IsOpen => _subject is not null;

    /// <summary>Over the canvas while no preview is open: a preview's browser would cover it.</summary>
    public bool ShowOnCanvas => IsOpen && _previewed is null;

    public bool ShowInPreview => IsOpen && _previewed == _subject!.Card;

    /// <summary>Whether the card in the preview can be asked.</summary>
    public bool CanAskPreviewed => _previewed is not null && !ShowInPreview && SubjectFor(_previewed) is not null;

    public string AskPreviewedLabel => _previewed switch
    {
        LinkElementViewModel => "✦ Ask This Page…",
        FolderShortcutElementViewModel => "✦ Ask This Folder…",
        _ => "✦ Ask This PDF…"
    };

    public string Title => _subject is null ? string.Empty : $"Ask “\u2068{_subject.Name}\u2069”";

    public string Question
    {
        get => _question;
        set
        {
            if (SetProperty(ref _question, value))
            {
                OnPropertyChanged(nameof(QuestionDirection));
                AskCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public FlowDirection QuestionDirection => DirectionOf(Question);

    /// <summary>What is done and written now, or null when nothing runs.</summary>
    public AnswerPreview? Live
    {
        get => _live;
        private set
        {
            if (SetProperty(ref _live, value))
            {
                AskCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public string? Answer
    {
        get => _answer;
        private set
        {
            if (SetProperty(ref _answer, value))
            {
                OnPropertyChanged(nameof(HasAnswer));
                OnPropertyChanged(nameof(AnswerDirection));
                AddAsCardCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public bool HasAnswer => Answer is not null;

    public FlowDirection AnswerDirection => DirectionOf(Answer);

    /// <summary>Why there is no answer, or what to know about it; null when there is nothing to say.</summary>
    public string? Message
    {
        get => _message;
        private set => SetProperty(ref _message, value);
    }

    /// <summary>The passages the answer cites; the ones it was given when it cites none.</summary>
    public IReadOnlyList<AskTextSource> Sources { get; private set; } = [];

    public bool HasSources => Sources.Count > 0;

    public string SourcesHeading => Sources.Any(s => s.Source.IsCited) ? "Sources" : "The answer names no source. These passages were read:";

    private bool CanAsk => IsOpen && Live is null && !string.IsNullOrWhiteSpace(Question);

    /// <summary>Adds the actions to the board's cards; <paramref name="preview"/> opens the sources.</summary>
    public void Attach(BoardViewModel board, QuickPreviewViewModel preview)
    {
        ArgumentNullException.ThrowIfNull(board);
        (_board, _preview) = (board, preview);
        board.CardActionProviders.Add(this);
        board.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(BoardViewModel.ActiveBoard) && _subject is { } subject && board.ActiveBoard?.Id != subject.Card.BoardId)
            {
                Close();
            }
        };
    }

    /// <summary>The preview says which card it shows, or null when it closes.</summary>
    public void PreviewShows(CanvasItemViewModel? card)
    {
        _previewed = card;
        PlaceChanged();
    }

    public void ContributeCardActions(CanvasItemViewModel element, ActionList actions, ElementActionContext context)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(actions);
        switch (element)
        {
            case PdfElementViewModel pdf:
                AddPdfActions(pdf, actions);
                break;
            case LinkElementViewModel link:
                AddPageActions(link, actions);
                break;
            case FolderShortcutElementViewModel folder:
                AddFolderActions(folder, actions);
                break;
        }
    }

    /// <summary>Closes the panel on Esc; false when it is not open.</summary>
    public bool CloseOnEscape()
    {
        bool open = IsOpen;
        Close();
        return open;
    }

    private Subject? SubjectFor(CanvasItemViewModel? card) => card switch
    {
        PdfElementViewModel pdf => new Subject(pdf, AiFeatureId.AskPdf, pdf.Title, (progress, ct) => LoadPdfAsync(pdf, progress, ct)),
        LinkElementViewModel link => new Subject(link, AiFeatureId.AskPage, link.Title, (progress, ct) => LoadPageAsync(link, progress, ct)),
        FolderShortcutElementViewModel folder => new Subject(folder, AiFeatureId.AskFolder, folder.Title, (progress, ct) => LoadFolderAsync(folder, progress, ct)),
        _ => null
    };

    private static void Add(ActionList actions, string id, string label, int order, ICommand command, string toolTip) =>
        actions.Add(new ActionDescriptor(id, label, command)
        {
            Group = ActionGroups.Ai,
            Order = order,
            RequiresAi = true,
            Placement = ActionPlacement.Popover | ActionPlacement.CommandPalette,
            ToolTip = toolTip
        });

    private void OpenFor(CanvasItemViewModel? card)
    {
        if (SubjectFor(card) is not { } subject)
        {
            return;
        }

        if (_subject?.Card != card)
        {
            Close();
            _subject = subject;
        }

        PlaceChanged();
    }

    private void Close()
    {
        Live?.CancelCommand.Execute(null);
        _running = null;
        Live = null;
        _subject = null;
        _text = null;
        Question = string.Empty;
        Show(null, null, []);
        PlaceChanged();
    }

    private void PlaceChanged()
    {
        OnPropertyChanged(nameof(IsOpen));
        OnPropertyChanged(nameof(ShowOnCanvas));
        OnPropertyChanged(nameof(ShowInPreview));
        OnPropertyChanged(nameof(CanAskPreviewed));
        OnPropertyChanged(nameof(AskPreviewedLabel));
        OnPropertyChanged(nameof(Title));
        AskCommand.NotifyCanExecuteChanged();
    }

    private void Show(string? answer, string? message, IReadOnlyList<AskTextSource> sources)
    {
        Answer = answer;
        Message = message;
        Sources = sources;
        OnPropertyChanged(nameof(Sources));
        OnPropertyChanged(nameof(HasSources));
        OnPropertyChanged(nameof(SourcesHeading));
    }

    /// <summary>Reads the card's text if this is the first run, and shows what <paramref name="answerFrom"/> makes of it.</summary>
    private async Task RunAsync(string asked, Func<AskedText, IProgress<string>, CancellationToken, Task<AiResult<LongTextAnswer>>> answerFrom)
    {
        Subject subject = _subject!;
        _asked = asked;
        Show(null, null, []);
        using var running = new CancellationTokenSource();
        _running = running;
        var live = new AnswerPreview("Ask", _bus, _ => running.Cancel());
        Live = live;
        AiResult<LongTextAnswer> result;
        try
        {
            AiResult<AskedText> loaded = await LoadAsync(subject, live, running.Token);
            result = loaded.Value is { } read ? await answerFrom(read, live, running.Token) : AiResult<LongTextAnswer>.Fail(loaded.Message ?? AiGuidance.Unavailable);
        }
        catch (OperationCanceledException)
        {
            result = AiResult<LongTextAnswer>.Fail(AiGuidance.Cancelled("Ask"));
        }

        live.Close();
        if (_running != running)
        {
            return; // the panel was closed, or it asks another card by now
        }

        _running = null;
        Live = null;
        if (running.IsCancellationRequested || result.Value is not { } answer)
        {
            if (_subject == subject)
            {
                Show(null, running.IsCancellationRequested ? AiGuidance.Cancelled("Ask") : result.Message, []);
            }

            return;
        }

        IEnumerable<LongTextSource> shown = answer.Sources.Any(s => s.IsCited) ? answer.Sources.Where(s => s.IsCited) : answer.Sources;
        AskedText text = _text!;
        string notice = $"{text.Notice} {answer.Notice}".Trim();
        Show(answer.Text, notice.Length == 0 ? null : notice,
            [.. shown.Select(s => new AskTextSource(s, new RelayCommand(() => text.Open(s), onError: ex => _board!.ReportFault("Open source", ex))))]);
    }

    private async Task<AiResult<AskedText>> LoadAsync(Subject subject, IProgress<string> live, CancellationToken ct)
    {
        if (_text is not null)
        {
            return AiResult<AskedText>.Ok(_text);
        }

        AiResult<AskedText> loaded = await subject.LoadAsync(live, ct);
        ct.ThrowIfCancellationRequested();
        _text = loaded.Value;
        return loaded;
    }

    private async Task AddAsCardAsync()
    {
        if (_subject is not { } subject || Answer is not { } answer)
        {
            return;
        }

        string sources = string.Join('\n', Sources.Where(s => s.Source.IsCited).Select(s => s.Label));
        await _board!.AddLinkedTextCardAsync(subject.Card, _asked, sources.Length == 0 ? answer : $"{answer}\n\nSources:\n{sources}", $"Add the answer of “{subject.Name}”");
    }

    private static FlowDirection DirectionOf(string? text) =>
        ScriptDriftGuard.IsPrimarilyArabic(text) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
}
