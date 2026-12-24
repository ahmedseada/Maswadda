using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Input;
using Maswadda.App.StagedWriting;
using Maswadda.App.Terminal;
using Maswadda.App.ViewModels;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Maswadda.Application.StagedWriting;

namespace Maswadda.App.ClaudeCode;

/// <summary>The "Send to Claude Code" dialog: the project folder, the prompt to check and edit, and how the launch goes.</summary>
public sealed class SendToClaudeCodeViewModel : ObservableObject
{
    /// <summary>
    /// The longest prompt typed, in UTF-8 bytes. The terminal carries far more (200,000 characters arrived unchanged through
    /// ConPTY), but Claude Code's input box on Windows is reported to drop part of a paste from about 2 KB on
    /// (anthropics/claude-code issues 61836, 49337, 50250).
    /// </summary>
    public const int MaxPromptBytes = 2048;

    private readonly ClaudeCodeReviewLauncher _launcher;
    private readonly TerminalSessionService _terminals;
    private readonly IClipboardPort _clipboard;
    private readonly INotificationCenter _notifications;
    private readonly ISettingsService _settings;
    private readonly Action<TerminalSession> _revealTerminal;
    private readonly CancellationTokenSource _cancel = new();
    private readonly AsyncRelayCommand _send;
    private string? _selectedFolder;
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
        Action<TerminalSession> revealTerminal)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        _launcher = launcher;
        _terminals = terminals;
        _clipboard = clipboard;
        _notifications = notifications;
        _settings = settings;
        _revealTerminal = revealTerminal;
        _promptText = prompt.Text;
        LeftOutText = prompt.LeftOutText;
        Folders = new ObservableCollection<string>(folders);
        _selectedFolder = Folders.FirstOrDefault();
        _send = new AsyncRelayCommand(SendAsync, () => CanSend, ex => _notifications.ReportCrash("Send to Claude Code", ex));
        CopyCommand = new RelayCommand(Copy, () => !string.IsNullOrWhiteSpace(PromptText), ex => _notifications.ReportCrash("Copy prompt", ex));
        CancelCommand = new RelayCommand(() => CloseRequested?.Invoke(this, EventArgs.Empty));
    }

    /// <summary>The dialog should close: the prompt is typed, or the user cancelled.</summary>
    public event EventHandler? CloseRequested;

    public ObservableCollection<string> Folders { get; }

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
            }
        }
    }

    public string PromptText
    {
        get => _promptText;
        set
        {
            if (SetProperty(ref _promptText, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(PromptDirection));
                Refresh();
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
            string text = ClaudeReviewPrompt.ToPasteText(PromptText);
            if (text.Length == 0)
            {
                return "The prompt is empty.";
            }

            int bytes = Encoding.UTF8.GetByteCount(text);
            if (bytes > MaxPromptBytes)
            {
                string size = (Math.Ceiling(bytes * 10 / 1024.0) / 10).ToString("0.0", CultureInfo.InvariantCulture);
                return $"This prompt is {size} KB. Claude Code on Windows can lose part of typed text above 2 KB. Shorten it, or use \"Copy prompt\" and paste it in parts.";
            }

            if (text[0] is '!' or '/' or '#' or '&' or '@' or '?')
            {
                return $"Start the prompt with a word. Claude Code reads \"{text[0]}\" at the start as a command.";
            }

            return string.IsNullOrWhiteSpace(SelectedFolder) ? "Choose a project folder." : null;
        }
    }

    public string? StatusText { get => _statusText; private set => SetProperty(ref _statusText, value); }

    /// <summary>Claude Code is starting: only the status and the buttons are shown.</summary>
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

    /// <summary>The dialog closed: stop waiting for Claude Code. An opened tab stays; nothing is typed into it.</summary>
    public void Stop() => _cancel.Cancel();

    private async Task SendAsync()
    {
        string folder = SelectedFolder!;
        if (!Directory.Exists(folder))
        {
            StatusText = "This folder no longer exists. Choose another one.";
            return;
        }

        IsSending = true;
        try
        {
            await RememberFolderAsync(folder);
            _cancel.Token.ThrowIfCancellationRequested();
            IReadOnlyList<TerminalSession> before = _terminals.Sessions;
            Task<ClaudeLaunchResult> launch = _launcher.LaunchAsync(folder, PromptText, new Progress<string>(OnProgress), _cancel.Token, ClaudeLaunchUse.Cards);
            if (_terminals.ActiveSession is { } opened && !before.Contains(opened))
            {
                _revealTerminal(opened);
            }

            ClaudeLaunchResult result = await launch;
            IsSending = false; // before the final message, so a late progress report cannot replace it
            StatusText = result.Message;
            if (result.Outcome == ClaudeLaunchOutcome.PromptTyped)
            {
                _notifications.Publish("Send to Claude Code", result.Message, ToastSeverity.Success);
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

    private async Task RememberFolderAsync(string folder)
    {
        if (string.Equals(_settings.Current.ClaudeCodeFolder, folder, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        try
        {
            await _settings.SaveAsync(_settings.Current with { ClaudeCodeFolder = folder });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _notifications.ReportCrash("Remember the project folder", ex); // sending still works
        }
    }

    private void Copy()
    {
        _clipboard.SetText(ClaudeReviewPrompt.ToPasteText(PromptText));
        StatusText = "Prompt copied.";
    }

    private void Refresh()
    {
        OnPropertyChanged(nameof(ProblemText));
        OnPropertyChanged(nameof(CanSend));
        _send.NotifyCanExecuteChanged();
    }
}
