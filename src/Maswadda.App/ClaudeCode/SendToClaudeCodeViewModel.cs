using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Input;
using Maswadda.App.StagedWriting;
using Maswadda.App.Terminal;
using Maswadda.App.ViewModels;
using Maswadda.Application.ClaudeCode;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Maswadda.Application.StagedWriting;

namespace Maswadda.App.ClaudeCode;

/// <summary>The "Send to Agent" dialog: the agent (Claude Code unless the user names another), the project folder, the prompt to check and edit, and how the launch goes.</summary>
public sealed class SendToClaudeCodeViewModel : ObservableObject
{
    /// <summary>
    /// The longest prompt typed, in UTF-8 bytes. The terminal carries far more (200,000 characters arrived unchanged through
    /// ConPTY), but Claude Code's input box on Windows is reported to drop part of a paste from about 2 KB on
    /// (anthropics/claude-code issues 61836, 49337, 50250). Other agents were not measured: the same limit is used for them.
    /// </summary>
    public const int MaxPromptBytes = 2048;

    private readonly ClaudeCodeReviewLauncher _launcher;
    private readonly TerminalSessionService _terminals;
    private readonly IClipboardPort _clipboard;
    private readonly INotificationCenter _notifications;
    private readonly ISettingsService _settings;
    private readonly Action<TerminalSession> _revealTerminal;
    private readonly ProjectFileFinder? _fileFinder;
    private readonly ITokenCounterPort? _tokens;
    private readonly RelatedCardFinder? _cardFinder;
    private readonly IReadOnlySet<Guid> _sentCards;
    private readonly string _task;
    private readonly SynchronizationContext? _ui = SynchronizationContext.Current;
    private readonly CancellationTokenSource _cancel = new();
    private CancellationTokenSource? _fileSearch;
    private CancellationTokenSource? _tokenCount;
    private string _additionsText = string.Empty;
    private string? _filesStatus;
    private string? _cardsStatus;
    private int? _tokenEstimate;
    private bool _started;
    private readonly AsyncRelayCommand _send;
    private string? _selectedFolder;
    private string _agentText = CliAgent.Default;
    private string _promptText;
    private string? _statusText;
    private bool _isSending;

    public SendToClaudeCodeViewModel(
        CardPrompt prompt,
        IReadOnlyList<string> folders,
        ClaudeCodeReviewLauncher launcher,
        TerminalSessionService terminals,
        IClipboardPort clipboard,
        INotificationCenter notifications,
        ISettingsService settings,
        Action<TerminalSession> revealTerminal,
        ProjectFileFinder? fileFinder = null,
        ITokenCounterPort? tokens = null,
        RelatedCardFinder? cardFinder = null,
        IReadOnlySet<Guid>? sentCards = null)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        _launcher = launcher;
        _terminals = terminals;
        _clipboard = clipboard;
        _notifications = notifications;
        _settings = settings;
        _revealTerminal = revealTerminal;
        _fileFinder = fileFinder;
        _tokens = tokens;
        _cardFinder = cardFinder;
        _sentCards = sentCards ?? new HashSet<Guid>();
        _promptText = prompt.Text;
        _task = CardPrompt.WithoutIntro(prompt.Text);
        LeftOutText = prompt.LeftOutText;
        Agents = [CliAgent.Default, .. CliAgent.Remembered(settings.Current.SendAgentNames)];
        Folders = new ObservableCollection<string>(folders);
        _selectedFolder = Folders.FirstOrDefault();
        _send = new AsyncRelayCommand(SendAsync, () => CanSend, ex => _notifications.ReportCrash("Send to Agent", ex));
        CopyCommand = new RelayCommand(Copy, () => !string.IsNullOrWhiteSpace(PromptText), ex => _notifications.ReportCrash("Copy prompt", ex));
        CancelCommand = new RelayCommand(() => CloseRequested?.Invoke(this, EventArgs.Empty));
    }

    /// <summary>The dialog should close: the prompt is typed, or the user cancelled.</summary>
    public event EventHandler? CloseRequested;

    /// <summary>The agents to pick from: Claude Code, those sent to before, and the known ones installed here. Any other name can be typed.</summary>
    public ObservableCollection<string> Agents { get; }

    /// <summary>The command name as picked or typed.</summary>
    public string AgentText
    {
        get => _agentText;
        set
        {
            if (SetProperty(ref _agentText, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(FolderWarning));
                Refresh();
            }
        }
    }

    public string FolderWarning => $"{AgentLabel} will work on the real files in this folder, not on a copy.";

    // For messages; "The agent" while the name cannot be used.
    private string AgentLabel => CliAgent.Parse(AgentText) is { } agent ? CliAgent.Label(agent) : "The agent";

    public ObservableCollection<string> Folders { get; }

    /// <summary>Files of the chosen folder that fit the task, best first.</summary>
    public ObservableCollection<PromptAddition> Files { get; } = [];

    /// <summary>Cards close to the task, best first.</summary>
    public ObservableCollection<PromptAddition> Cards { get; } = [];

    /// <summary>What the card search is doing or why it found nothing; null when the list speaks for itself.</summary>
    public string? CardsStatus { get => _cardsStatus; private set => SetProperty(ref _cardsStatus, value); }

    /// <summary>What the file search is doing or why it found nothing; null when the list speaks for itself.</summary>
    public string? FilesStatus { get => _filesStatus; private set => SetProperty(ref _filesStatus, value); }

    /// <summary>What the ticked files and cards add under <see cref="PromptText"/>; empty when nothing is ticked.</summary>
    public string AdditionsText
    {
        get => _additionsText;
        private set
        {
            if (SetProperty(ref _additionsText, value))
            {
                OnPropertyChanged(nameof(HasAdditions));
                OnPropertyChanged(nameof(AdditionsDirection));
            }
        }
    }

    public bool HasAdditions => AdditionsText.Length > 0;

    public FlowDirection AdditionsDirection => PromptAddition.DirectionOf(AdditionsText);

    /// <summary>The ticked files and cards the prompt has no room for; null when all fit.</summary>
    public string? NoRoomText
    {
        get
        {
            string[] names = [.. Files.Concat(Cards).Where(a => a.IsLeftOut).Select(a => a.Title)];
            return names.Length == 0 ? null : $"Not added, the prompt would be over 2 KB: {string.Join(", ", names)}.";
        }
    }

    /// <summary>How long the whole prompt is, against what can be typed.</summary>
    public string LengthText
    {
        get
        {
            string size = $"Length: {Kilobytes(Encoding.UTF8.GetByteCount(FullPrompt))} of 2 KB";
            return _tokenEstimate is { } tokens
                ? string.Create(CultureInfo.InvariantCulture, $"{size}, about {tokens:N0} tokens (an estimate: {(CliAgent.Parse(AgentText) == CliAgent.Default ? "Claude" : AgentLabel)} counts in its own way)")
                : size;
        }
    }

    // What is typed, copied and measured: always the two texts the dialog shows.
    private string FullPrompt => ClaudeReviewPrompt.ToPasteText(PromptAdditions.Join(PromptText, AdditionsText));

    public ICommand SendCommand => _send;

    public ICommand CopyCommand { get; }

    public ICommand CancelCommand { get; }

    /// <summary>Which cards are not in the prompt; null when all are.</summary>
    public string? LeftOutText { get; }

    public string? SelectedFolder
    {
        get => _selectedFolder;
        set
        {
            if (SetProperty(ref _selectedFolder, value))
            {
                Refresh();
                FindFiles();
            }
        }
    }

    /// <summary>The user's own text: ticking files and cards never changes it.</summary>
    public string PromptText
    {
        get => _promptText;
        set
        {
            if (SetProperty(ref _promptText, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(PromptDirection));
                UpdateAdditions();
            }
        }
    }

    public FlowDirection PromptDirection =>
        ScriptDriftGuard.IsPrimarilyArabic(CardPrompt.WithoutIntro(PromptText)) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

    /// <summary>Why the prompt cannot be sent now; null when it can.</summary>
    public string? ProblemText
    {
        get
        {
            if (string.IsNullOrWhiteSpace(AgentText))
            {
                return "Choose an agent, or type the name of its command.";
            }

            if (CliAgent.Parse(AgentText) is null)
            {
                return "Type only the name of the agent's command, such as claude, agy or codex: no folder, spaces or options.";
            }

            string text = ClaudeReviewPrompt.ToPasteText(PromptText);
            if (text.Length == 0)
            {
                return "The prompt is empty.";
            }

            int bytes = Encoding.UTF8.GetByteCount(text);
            if (bytes > MaxPromptBytes)
            {
                return $"This prompt is {Kilobytes(bytes)} KB. An agent in a Windows terminal can lose part of typed text above 2 KB. Shorten it, or use \"Copy prompt\" and paste it in parts.";
            }

            if (text[0] is '!' or '/' or '#' or '&' or '@' or '?')
            {
                return $"Start the prompt with a word. {AgentLabel} can read \"{text[0]}\" at the start as a command.";
            }

            return string.IsNullOrWhiteSpace(SelectedFolder) ? "Choose a project folder." : null;
        }
    }

    public string? StatusText { get => _statusText; private set => SetProperty(ref _statusText, value); }

    /// <summary>The agent is starting: only the status and the buttons are shown.</summary>
    public bool IsSending
    {
        get => _isSending;
        private set
        {
            if (SetProperty(ref _isSending, value))
            {
                Refresh();
            }
        }
    }

    public bool CanSend => !IsSending && ProblemText is null;

    /// <summary>Adds a folder from the folder picker and selects it.</summary>
    public void AddFolder(string path)
    {
        string? known = Folders.FirstOrDefault(f => string.Equals(f, path, StringComparison.OrdinalIgnoreCase));
        if (known is null)
        {
            Folders.Insert(0, path);
        }

        SelectedFolder = known ?? path;
    }

    /// <summary>The dialog is shown: look for files and cards to offer, and count the prompt.</summary>
    public void Start()
    {
        _started = true;
        if (_tokens is not null)
        {
            _tokens.EstimatesChanged += OnEstimatesChanged;
        }

        CountTokens();
        _ = OfferInstalledAgentsAsync(_cancel.Token);
        FindFiles();
        if (_cardFinder is not null)
        {
            _ = FindCardsAsync(_cardFinder, _cancel.Token);
        }
    }

    /// <summary>The dialog closed: stop waiting for the agent and stop searching. An opened tab stays; nothing is typed into it.</summary>
    public void Stop()
    {
        if (_tokens is not null)
        {
            _tokens.EstimatesChanged -= OnEstimatesChanged;
        }

        _cancel.Cancel();
    }

    private async Task OfferInstalledAgentsAsync(CancellationToken ct)
    {
        try
        {
            string[] installed = await Task.Run(() => CliAgent.Known.Where(a => _launcher.Locate(a) is not null).ToArray(), ct);
            ct.ThrowIfCancellationRequested();
            foreach (string agent in installed.Except(Agents))
            {
                Agents.Add(agent);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // The dialog closed.
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _notifications.ReportCrash("Find installed agents", ex); // a name can still be typed
        }
    }

    /// <summary>Searches the chosen folder again. Its files go off the list at once, ticked or not: they belong to the folder before.</summary>
    private void FindFiles()
    {
        if (_started && _fileFinder is not null)
        {
            _ = FindFilesAsync(_fileFinder, Renew(ref _fileSearch));
        }
    }

    private async Task FindFilesAsync(ProjectFileFinder finder, CancellationToken ct)
    {
        Files.Clear();
        UpdateAdditions();
        if (SelectedFolder is not { Length: > 0 } folder || !Directory.Exists(folder))
        {
            FilesStatus = "Choose a project folder to see its files here.";
            return;
        }

        FilesStatus = "Looking for files that fit…";
        try
        {
            ProjectFileMatches found = await finder.FindAsync(folder, _task, ct);
            ct.ThrowIfCancellationRequested();
            foreach (ProjectFileMatch file in found.Files)
            {
                Offer(Files, FileAddition(file));
            }

            FilesStatus = !found.HasSearchWords ? "No files to offer: they are found by English words and code names, and this text has none."
                : found.Files.Count == 0 ? "No file in this folder shares a word with this text."
                : found.IsPartial ? "This folder is large: only a part of its files was searched."
                : null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Another folder was chosen, or the dialog closed.
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            FilesStatus = "The files of this folder could not be read.";
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            FilesStatus = "The files of this folder could not be searched.";
            _notifications.ReportCrash("Find files for the prompt", ex);
        }
    }

    private async Task FindCardsAsync(RelatedCardFinder finder, CancellationToken ct)
    {
        CardsStatus = "Looking for related cards…";
        try
        {
            RelatedCardOffers found = await finder.FindAsync(_task, _sentCards, ct);
            ct.ThrowIfCancellationRequested();
            foreach (PromptAddition card in found.Cards)
            {
                Offer(Cards, card);
            }

            CardsStatus = found.Message;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // The dialog closed.
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            CardsStatus = "Related cards could not be looked up.";
            _notifications.ReportCrash("Find related cards for the prompt", ex);
        }
    }

    private static PromptAddition FileAddition(ProjectFileMatch file)
    {
        string? folder = Path.GetDirectoryName(file.RelativePath)?.Replace('\\', '/');
        return new PromptAddition(Path.GetFileName(file.RelativePath), string.IsNullOrEmpty(folder) ? null : folder, file.RelativePath)
        {
            ToolTip = file.Symbols.Count == 0 ? file.RelativePath : $"{file.RelativePath}\nHas {string.Join(", ", file.Symbols.Take(4))}"
        };
    }

    private void Offer(ObservableCollection<PromptAddition> list, PromptAddition addition)
    {
        addition.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PromptAddition.IsTicked))
            {
                UpdateAdditions();
            }
        };
        list.Add(addition);
    }

    private void UpdateAdditions()
    {
        AdditionsText = PromptAdditions.Compose(PromptText, Files, Cards, MaxPromptBytes);
        Refresh();
        CountTokens();
    }

    private void OnEstimatesChanged()
    {
        if (_ui is null)
        {
            CountTokens();
        }
        else
        {
            _ui.Post(_ => CountTokens(), null);
        }
    }

    private void CountTokens()
    {
        if (_started && _tokens is not null)
        {
            _ = CountTokensAsync(_tokens, FullPrompt, Renew(ref _tokenCount));
        }
    }

    private async Task CountTokensAsync(ITokenCounterPort tokens, string text, CancellationToken ct)
    {
        try
        {
            await Task.Delay(200, ct); // one count per pause in typing
            int? count = await Task.Run(() => tokens.EstimateTokens([text])?.TokenCount, ct);
            ct.ThrowIfCancellationRequested();
            _tokenEstimate = count;
            OnPropertyChanged(nameof(LengthText));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // The text changed again, or the dialog closed.
        }
    }

    private CancellationToken Renew(ref CancellationTokenSource? source)
    {
        source?.Cancel();
        source = CancellationTokenSource.CreateLinkedTokenSource(_cancel.Token);
        return source.Token;
    }

    // Rounded up, so a prompt just over the limit never reads as exactly the limit.
    private static string Kilobytes(int bytes) => (Math.Ceiling(bytes * 10 / 1024.0) / 10).ToString("0.0", CultureInfo.InvariantCulture);

    private async Task SendAsync()
    {
        string folder = SelectedFolder!;
        string agent = CliAgent.Parse(AgentText)!;
        if (!Directory.Exists(folder))
        {
            StatusText = "This folder no longer exists. Choose another one.";
            return;
        }

        IsSending = true;
        try
        {
            await SaveAsync(_settings.Current with { ClaudeCodeFolder = folder });
            _cancel.Token.ThrowIfCancellationRequested();
            IReadOnlyList<TerminalSession> before = _terminals.Sessions;
            Task<ClaudeLaunchResult> launch = _launcher.LaunchAsync(folder, FullPrompt, new Progress<string>(OnProgress), _cancel.Token, ClaudeLaunchUse.Cards(agent));
            if (_terminals.ActiveSession is { } opened && !before.Contains(opened))
            {
                _revealTerminal(opened);
            }

            ClaudeLaunchResult result = await launch;
            IsSending = false; // before the final message, so a late progress report cannot replace it
            StatusText = result.Message;
            if (result.Outcome == ClaudeLaunchOutcome.PromptTyped)
            {
                await SaveAsync(_settings.Current with { SendAgentNames = CliAgent.Remember(_settings.Current.SendAgentNames, agent) });
                _notifications.Publish("Send to Agent", result.Message, ToastSeverity.Success);
                CloseRequested?.Invoke(this, EventArgs.Empty);
            }
        }
        catch (OperationCanceledException) when (_cancel.IsCancellationRequested)
        {
            // The dialog is closed.
        }
        finally
        {
            IsSending = false;
        }
    }

    private void OnProgress(string text)
    {
        if (IsSending)
        {
            StatusText = text;
        }
    }

    private async Task SaveAsync(AppSettings changed)
    {
        if (changed == _settings.Current)
        {
            return;
        }

        try
        {
            await _settings.SaveAsync(changed);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _notifications.ReportCrash("Remember the folder and the agent", ex); // sending still works
        }
    }

    private void Copy()
    {
        _clipboard.SetText(FullPrompt);
        StatusText = "Prompt copied.";
    }

    private void Refresh()
    {
        OnPropertyChanged(nameof(ProblemText));
        OnPropertyChanged(nameof(NoRoomText));
        OnPropertyChanged(nameof(LengthText));
        OnPropertyChanged(nameof(CanSend));
        _send.NotifyCanExecuteChanged();
    }
}
