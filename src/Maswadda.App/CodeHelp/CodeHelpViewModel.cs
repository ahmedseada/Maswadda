using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Maswadda.App.Proposals;
using Maswadda.App.Services;
using Maswadda.App.ViewModels;
using Maswadda.App.ViewModels.Ai;
using Maswadda.Application.CodeCheck;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;

namespace Maswadda.App.CodeHelp;

/// <summary>
/// The one window of the code helpers: options, the answer while it is written (with Stop), then the answer to edit, its
/// difference or its picture. It changes nothing itself: only <see cref="AcceptCommand"/> hands the answer to the feature.
/// </summary>
public sealed class CodeHelpViewModel : ObservableObject
{
    /// <summary>The pause in typing after which an edited diagram is drawn again.</summary>
    public static readonly TimeSpan DrawDelay = TimeSpan.FromMilliseconds(400);

    private readonly CodeHelpRequest _request;
    private readonly IUiDeliveryBus _bus;
    private CancellationTokenSource? _asking;
    private AnswerPreview? _preview;
    private bool _isAccepting;
    private bool _closed;
    private bool _hasAnswer;
    private string _answer = string.Empty;
    private string? _problemText;
    private string? _noticeText;
    private string? _writtenBy;
    private IReadOnlyList<DiffLine> _difference = [];
    private ImageSource? _picture;
    private string? _pictureProblem;
    private int _drawing;
    private bool _doesNotFit;

    public CodeHelpViewModel(CodeHelpRequest request, IUiDeliveryBus bus)
    {
        _request = request ?? throw new ArgumentNullException(nameof(request));
        _bus = bus ?? throw new ArgumentNullException(nameof(bus));
        StartCommand = new AsyncRelayCommand(AskAsync, () => !IsBusy && !_isAccepting && Prompt?.IsEmpty != true, ex => ProblemText = ex.Message, allowReentrancy: true);
        StopCommand = new RelayCommand(StopByUser);
        AcceptCommand = new AsyncRelayCommand(AcceptAsync, CanAccept, ex => ProblemText = ex.Message);
        CopyCommand = new RelayCommand(() => _request.Copy?.Invoke(Answer));
        CancelCommand = new RelayCommand(() => CloseRequested?.Invoke(this, EventArgs.Empty));
        if (Prompt is { } prompt)
        {
            prompt.PropertyChanged += (_, _) => NotifyCommands();
        }
    }

    public event EventHandler? CloseRequested;

    public string Title => _request.Title;
    public string About => _request.About;
    public string AcceptLabel => _request.AcceptLabel;
    public string Warning => _request.Warning;
    public CodeHelpChoice? Choice => _request.Choice;
    public IReadOnlyList<ProposalOption> Options => _request.Options;
    public bool StartsAtOnce => _request.StartsAtOnce;
    public CodeHelpPrompt? Prompt => _request.Prompt;
    public ChatModelChoiceViewModel? Models => _request.Models;
    public bool IsReadOnly => _request.IsReadOnly;
    public string CancelLabel => Prompt is null ? "Cancel" : "Close";

    public AsyncRelayCommand StartCommand { get; }
    public ICommand StopCommand { get; }
    public AsyncRelayCommand AcceptCommand { get; }
    public ICommand CopyCommand { get; }
    public ICommand CancelCommand { get; }

    public string StartLabel => HasAnswer || ProblemText is not null ? "Try again" : Prompt is null ? "Start" : "Send";

    /// <summary>The answer being written now, or null.</summary>
    public AnswerPreview? Preview
    {
        get => _preview;
        private set
        {
            if (SetProperty(ref _preview, value))
            {
                OnPropertyChanged(nameof(IsBusy));
                OnPropertyChanged(nameof(IsIdle));
                OnPropertyChanged(nameof(PreviewDirection));
                NotifyCommands();
            }
        }
    }

    public bool IsBusy => _preview is not null;

    public bool IsIdle => !IsBusy;

    public bool HasAnswer
    {
        get => _hasAnswer;
        private set
        {
            if (SetProperty(ref _hasAnswer, value))
            {
                OnPropertyChanged(nameof(ShowsDifference));
                OnPropertyChanged(nameof(ShowsText));
                OnPropertyChanged(nameof(ShowsPicture));
                OnPropertyChanged(nameof(CopyLabel));
                OnPropertyChanged(nameof(StartLabel));
                OnPropertyChanged(nameof(AnswerDirection));
            }
        }
    }

    public bool ShowsDifference => HasAnswer && _request.Original is not null;

    /// <summary>An Arabic page is read from right to left; code never is.</summary>
    public FlowDirection AnswerDirection =>
        _request.IsPage && ScriptDriftGuard.IsPrimarilyArabic(Answer) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

    /// <summary>While it is written nobody knows yet, so the request says it.</summary>
    public FlowDirection PreviewDirection => _request.IsPage && Prompt is { } prompt ? prompt.Direction : FlowDirection.LeftToRight;

    public bool ShowsText => HasAnswer && _request.Original is null;

    public string? CopyLabel => HasAnswer ? _request.CopyLabel : null;

    public bool ShowsPicture => HasAnswer && _request.DrawAsync is not null;

    /// <summary>The whole answer, with the user's edits.</summary>
    public string Answer
    {
        get => _answer;
        set
        {
            if (SetProperty(ref _answer, value ?? string.Empty))
            {
                _doesNotFit &= !HasAnswer; // an edited answer is looked at again when it is accepted
                NotifyCommands();
                if (HasAnswer && _request.DrawAsync is not null)
                {
                    Picture = _request.MustDraw ? null : Picture; // the old one says nothing about the new text
                    NotifyCommands();
                    _ = DrawAsync(DrawDelay);
                }
            }
        }
    }

    public IReadOnlyList<DiffLine> Difference
    {
        get => _difference;
        private set => SetProperty(ref _difference, value);
    }

    public ImageSource? Picture
    {
        get => _picture;
        private set => SetProperty(ref _picture, value);
    }

    /// <summary>Why the answer cannot be shown as a picture, or null.</summary>
    public string? PictureProblem
    {
        get => _pictureProblem;
        private set => SetProperty(ref _pictureProblem, value);
    }

    /// <summary>Why there is no answer, or why it could not be used.</summary>
    public string? ProblemText
    {
        get => _problemText;
        private set
        {
            if (SetProperty(ref _problemText, value))
            {
                OnPropertyChanged(nameof(StartLabel));
            }
        }
    }

    public string? NoticeText
    {
        get => _noticeText;
        private set => SetProperty(ref _noticeText, value);
    }

    public string? WrittenBy
    {
        get => _writtenBy;
        private set => SetProperty(ref _writtenBy, value);
    }

    /// <summary>Asks the model (again).</summary>
    public async Task AskAsync()
    {
        Stop();
        var asking = new CancellationTokenSource();
        _asking = asking;
        HasAnswer = false;
        Answer = string.Empty;
        ProblemText = null;
        NoticeText = null;
        WrittenBy = null;
        Difference = [];
        Picture = null;
        PictureProblem = null;
        _doesNotFit = false;
        _drawing++;
        var preview = new AnswerPreview(Title, _bus, _ => { });
        Preview = preview;
        try
        {
            AiResult<CodeHelpAnswer> result = await Task.Run(() => _request.AskAsync(preview, asking.Token));
            if (_asking != asking)
            {
                return; // stopped, closed, or asked again
            }

            if (result.IsSuccess)
            {
                Show(result.Value!);
            }
            else
            {
                ProblemText = result.Message;
            }
        }
        finally
        {
            preview.Close();
            if (_asking == asking)
            {
                _asking = null;
                Preview = null;
            }

            asking.Dispose();
        }

        if (HasAnswer && _request.DrawAsync is not null)
        {
            await DrawAsync(TimeSpan.Zero);
        }
    }

    /// <summary>The window is closed: stops the model and drops its answer.</summary>
    public void Close()
    {
        _closed = true;
        _drawing++;
        Stop();
    }

    private void Show(CodeHelpAnswer answer)
    {
        Answer = answer.Text;
        WrittenBy = $"Written by {answer.Model}.";
        NoticeText = answer.Notice;
        if (_request.Original is { } original)
        {
            Difference = TextDiff.Compute(original, answer.Text);
            if (answer.Problem is null && Difference.All(l => l.Kind == DiffLineKind.Context))
            {
                ProblemText = "The model changed nothing.";
                return;
            }
        }

        _doesNotFit = answer.Problem is not null;
        ProblemText = answer.Problem is { } problem ? $"This does not fit the card. {problem}" : null;
        HasAnswer = true;
        NotifyCommands();
    }

    private void StopByUser()
    {
        if (IsBusy)
        {
            Stop();
            ProblemText = "Stopped. Nothing was changed.";
        }
    }

    private void Stop()
    {
        CancellationTokenSource? asking = _asking;
        _asking = null;
        asking?.Cancel();
        Preview?.Close();
        Preview = null;
    }

    private async Task DrawAsync(TimeSpan delay)
    {
        int drawing = ++_drawing;
        if (delay > TimeSpan.Zero)
        {
            await Task.Delay(delay);
        }

        if (drawing != _drawing || _closed)
        {
            return;
        }

        string? problem;
        ImageSource? picture = null;
        try
        {
            MermaidRenderResult result = await _request.DrawAsync!(Answer, CancellationToken.None);
            picture = result.Image;
            problem = result.IsSuccess ? null : result.Message.Message;
        }
        catch (Exception ex)
        {
            problem = ex.Message;
        }

        if (drawing == _drawing)
        {
            Picture = picture;
            PictureProblem = problem is null ? null : $"This text cannot be shown as a diagram yet. {(_request.Original is null ? "Edit it below, or try again" : "Try again")}. Reason: {problem}";
            NotifyCommands();
        }
    }

    private bool CanAccept() => !IsBusy && !_isAccepting && HasAnswer && !_doesNotFit && !string.IsNullOrWhiteSpace(Answer) && !(_request.MustDraw && Picture is null);

    private async Task AcceptAsync()
    {
        _isAccepting = true;
        NotifyCommands();
        try
        {
            ProblemText = await _request.AcceptAsync(Answer);
            if (ProblemText is null)
            {
                CloseRequested?.Invoke(this, EventArgs.Empty);
            }
        }
        finally
        {
            _isAccepting = false;
            NotifyCommands();
        }
    }

    private void NotifyCommands()
    {
        AcceptCommand.NotifyCanExecuteChanged();
        StartCommand.NotifyCanExecuteChanged();
    }
}
