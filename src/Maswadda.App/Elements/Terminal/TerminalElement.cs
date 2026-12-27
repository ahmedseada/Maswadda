using System.IO;
using System.Windows;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.Terminal;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>The built-in terminal in a card, with a switch between the shells of this computer.</summary>
public sealed class TerminalElementDefinition : ElementDefinition
{
    public override CanvasItemType Type => CanvasItemType.Terminal;
    public override string DisplayName => "Terminal";
    public override IReadOnlyList<string> OtherNames => ["powershell", "command prompt", "cmd", "git bash", "bash", "wsl", "shell", "console", "طرفية", "موجه الأوامر"];
    public override string Description => "A terminal on the pad: PowerShell, Command Prompt, Git Bash or WSL. It starts only by your click";
    public override string BadgeColor => "#334155";
    public override string IconKey => "IconElementTerminal";
    public override ElementCategory Category => ElementCategory.Tools;
    public override int SliderOrder => 17;
    public override Size DefaultSize => new(620, 360);
    public override ElementCapabilities Capabilities => ElementCapabilities.None;
    public override string? ResourceDictionaryPath => "Elements/Terminal/TerminalElement.xaml";

    public override IPersistedElementCore? LoadCore(string? storedText) => TerminalElementCore.Load(storedText);

    protected override string? CreateInitialContent() => new TerminalElementCore().Save();

    protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) => new TerminalElementViewModel(this, model, services);
}

/// <summary>
/// Which shell and folder the card has, and the session that runs for it. The session is in <see cref="TerminalCardSessions"/>. Only
/// <see cref="StartCommand"/>, the switch and the menu start a shell, and those are clicks of the user of this computer: loading,
/// pasting, undo and copying change only the text.
/// </summary>
public sealed class TerminalElementViewModel : CoreElementViewModel<TerminalElementCore>, ITerminalCard
{
    private IReadOnlyList<ShellProfile> _shells = [];
    private TerminalSession? _session;
    private bool _isStarting;
    private bool _isWaiting;
    private bool _wantsKeyboard;
    private string? _notice;

    public TerminalElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
        StartCommand = new AsyncRelayCommand(StartAsync, () => CanUse && !_isStarting, ex => Notifications.ReportCrash("Start Terminal", ex));
        ClearScreenCommand = new RelayCommand(() => Session?.Clear(), () => Session is not null, ex => Notifications.ReportCrash("Clear Screen", ex));
        CopyAllCommand = new AsyncRelayCommand(CopyAllAsync, () => Session is not null, ex => Notifications.ReportCrash("Copy All", ex));
        ChooseFolderCommand = new AsyncRelayCommand(ChooseFolderAsync, () => CanUse, ex => Notifications.ReportCrash("Choose Folder", ex));
        UsePadFolderCommand = new AsyncRelayCommand(() => SetFolderAsync(null), () => CanUse, ex => Notifications.ReportCrash("Use the Pad's Folder", ex));
        OpenInPanelCommand = new RelayCommand(OpenInPanel, () => CanUse, ex => Notifications.ReportCrash("Open in the Terminal Panel", ex));
        if (Sessions is { } sessions)
        {
            sessions.Changed += OnSessionsChanged;
            _ = LoadShellsAsync(sessions);
        }
    }

    /// <summary>Starts the shell of the card, again when it runs already.</summary>
    public ICommand StartCommand { get; }

    public ICommand ClearScreenCommand { get; }

    public ICommand CopyAllCommand { get; }

    public ICommand ChooseFolderCommand { get; }

    public ICommand UsePadFolderCommand { get; }

    public ICommand OpenInPanelCommand { get; }

    /// <summary>What the card shows; null until the user starts it, and always for a guest.</summary>
    public TerminalSession? Session => IsOwn ? _session : null;

    public bool HasStartPlace => true;

    public bool IsStarted => Session is not null;

    /// <summary>The shell has not said anything yet.</summary>
    public bool IsWaiting
    {
        get => _isWaiting;
        private set => SetProperty(ref _isWaiting, value);
    }

    /// <summary>The columns and rows that the view has room for.</summary>
    public (int Columns, int Rows) GridSize { get; set; } = (80, 20);

    public double TextSize
    {
        get => Sessions?.FontSizeOf(Id) ?? TerminalCardSessions.DefaultFontSize;
        set => Sessions?.SetFontSize(Id, value);
    }

    /// <summary>The name on the switch: of the shell that is there, else of the one that a click starts.</summary>
    public string ShellName => (_session?.Profile ?? Chosen)?.ShortName ?? "Shell";

    public string StartText => _isStarting ? string.Empty : $"Click to start {Chosen?.DisplayName ?? "the terminal"}";

    /// <summary>Where it starts; null for the home folder.</summary>
    public string? Folder => ElementCore.Data.Folder ?? (Host as BoardViewModel)?.ProjectFolder;

    public string FolderText => Folder is { } folder ? $"In {folder}" : "In your home folder. The pad's project folder or the right-click menu give it another";

    public string? Notice
    {
        get => _notice;
        private set
        {
            if (SetProperty(ref _notice, value))
            {
                OnPropertyChanged(nameof(HasNotice));
            }
        }
    }

    public bool HasNotice => _notice is not null;

    public IReadOnlyList<ActionDescriptor> ShellChoices => _shells.Count == 0
        ? [new ActionDescriptor("terminal.none", "No shell was found on this computer", new RelayCommand(static () => { }, static () => false))]
        : [.. _shells.Select(shell => new ActionDescriptor($"terminal.shell.{shell.Id}", shell.DisplayName,
            new AsyncRelayCommand(() => ChooseShellAsync(shell), () => CanUse && !_isStarting, ex => Notifications.ReportCrash("Switch the Shell", ex)))
        {
            IsChecked = shell == (_session?.Profile ?? Chosen)
        })];

    public override bool CanClear => false; // a shell and a folder are choices, no content

    /// <summary>What a terminal shows can hold keys and names: no model and no agent reads it.</summary>
    public override string? AiContextText => null;

    protected override bool SwitchesToLeftToRightWhenCodeTyped => false;

    private bool IsOwn => Host is BoardViewModel { IsGuestPad: false };

    private bool CanUse => IsOwn && !IsHeld && Sessions is not null;

    private TerminalCardSessions? Sessions => GetAppService<TerminalCardSessions>();

    private ShellProfile? Chosen => _shells.FirstOrDefault(s => s.Id == ElementCore.Data.Shell) ?? _shells.FirstOrDefault();

    /// <summary>True once after the user started it: the view then gives it the keyboard.</summary>
    public bool TakeKeyboardWish()
    {
        bool wants = _wantsKeyboard;
        _wantsKeyboard = false;
        return wants;
    }

    protected override void OnCoreReloaded()
    {
        Notice = null;
        Follow(Sessions?.Find(Id)); // one that the user started before, for example before another pad was opened
        NotifyState();
    }

    protected override void OnDisposing()
    {
        if (Sessions is { } sessions)
        {
            sessions.Changed -= OnSessionsChanged;
        }

        Follow(null);
        base.OnDisposing();
    }

    private async Task LoadShellsAsync(TerminalCardSessions sessions)
    {
        _shells = await sessions.ShellsAsync();
        NotifyState();
    }

    // ---------------------------------------------------------------- its session

    private void OnSessionsChanged(Guid card)
    {
        if (card == Id)
        {
            _ = DeliveryBus.RunOnUiAsync(() =>
            {
                if (!IsDisposed)
                {
                    Follow(Sessions?.Find(Id));
                    NotifyState();
                }
            });
        }
    }

    private void Follow(TerminalSession? session)
    {
        if (session == _session)
        {
            return;
        }

        if (_session is not null)
        {
            _session.OutputReceived -= OnFirstOutput;
        }

        _session = session;
        IsWaiting = false;
        if (session is not null)
        {
            session.OutputReceived += OnFirstOutput;
            IsWaiting = !HasSpoken(session);
        }
    }

    /// <summary>The pseudo console sends codes at once; the shell's first words come later.</summary>
    private static bool HasSpoken(TerminalSession session) => session.Buffer.ScrollbackCount > 0 || session.Buffer.GetScreenText().Length > 0;

    private void OnFirstOutput(object? sender, EventArgs e)
    {
        if (sender is TerminalSession session && HasSpoken(session))
        {
            session.OutputReceived -= OnFirstOutput;
            _ = DeliveryBus.RunOnUiAsync(() =>
            {
                if (session == _session)
                {
                    IsWaiting = false;
                }
            });
        }
    }

    private async Task StartAsync()
    {
        if (!CanUse || _isStarting || Sessions is not { } sessions)
        {
            return;
        }

        SetStarting(true);
        try
        {
            Notice = null;
            if (ElementCore.Data.Folder is { } own && !await Task.Run(() => Directory.Exists(own)))
            {
                Notice = $"The folder is not there: {own}";
                return;
            }

            if (IsDisposed || !CanUse)
            {
                return;
            }

            _wantsKeyboard = true;
            if (await sessions.StartAsync(Id, ElementCore.Data.Shell, Folder, GridSize) is null)
            {
                Notice = "No shell was found on this computer.";
            }
        }
        finally
        {
            SetStarting(false);
        }
    }

    private void SetStarting(bool isStarting)
    {
        _isStarting = isStarting;
        NotifyState();
    }

    private void NotifyState()
    {
        Notify(nameof(Session), nameof(IsStarted), nameof(ShellName), nameof(StartText), nameof(ShellChoices), nameof(Folder), nameof(FolderText));
        RaiseCanExecute(StartCommand, ClearScreenCommand, CopyAllCommand, ChooseFolderCommand, UsePadFolderCommand, OpenInPanelCommand);
    }

    // ---------------------------------------------------------------- its shell and folder

    private async Task ChooseShellAsync(ShellProfile shell)
    {
        if (_session is { IsRunning: true } && _session.Profile == shell)
        {
            return;
        }

        if (await MayEndAsync($"Switch to {shell.DisplayName}?"))
        {
            await ApplyAsync(core => core.Data.Shell = shell.Id);
            await StartAsync();
        }
    }

    private async Task ChooseFolderAsync()
    {
        if (Host?.CreateActionContext().Board.CreationServices?.PickFolder("Choose the folder the terminal starts in") is { Length: > 0 } folder)
        {
            await SetFolderAsync(folder);
        }
    }

    /// <summary>A shell that runs starts again there.</summary>
    public async Task SetFolderAsync(string? folder)
    {
        if (folder is not null && !TerminalElementCore.IsFolder(folder))
        {
            Notice = "The card can keep only a folder on a drive of this computer. A network folder can be the pad's project folder.";
            return;
        }

        if (await MayEndAsync("Start again in the other folder?"))
        {
            bool wasRunning = _session is { IsRunning: true };
            await ApplyAsync(core => core.Data.Folder = folder);
            if (wasRunning)
            {
                await StartAsync();
            }
        }
    }

    /// <summary>An idle shell ends without a question. Without anybody to ask, a busy one stays.</summary>
    private async Task<bool> MayEndAsync(string question)
    {
        if (_session is { IsRunning: true } session && await Task.Run(() => session.IsBusy)
            && (Tools?.Dialogs is not { } dialogs || !await dialogs.ConfirmAsync(question, "A program still runs in this terminal. It ends, with everything that it started.", "End It", "Cancel", DialogTone.Warning)))
        {
            return false;
        }

        return !IsDisposed && CanUse; // the question can stay open for long
    }

    private async Task CopyAllAsync()
    {
        if (Session?.Buffer is { } buffer)
        {
            CopyText(await Task.Run(() => buffer.GetText(0, 0, buffer.TotalLines - 1, int.MaxValue).TrimEnd()), "The terminal's text");
        }
    }

    /// <summary>A new tab with the same shell in the same folder; the card keeps its own.</summary>
    private void OpenInPanel() =>
        GetAppService<TerminalSessionService>()?.OpenAtFolder(Session?.WorkingDirectory ?? Folder, _session?.Profile ?? Chosen);

    protected override void ContributeActions(ActionList actions, ElementActionContext context)
    {
        base.ContributeActions(actions, context);
        if (!IsOwn)
        {
            return;
        }

        const ActionPlacement Menu = ActionPlacement.ContextMenu;
        actions.Add("terminal.start", IsStarted ? "Restart" : "Start", StartCommand, ActionGroups.Element, 0, Menu, iconKey: "IconPlay", toolTip: FolderText);
        actions.Add("terminal.clear", "Clear Screen", ClearScreenCommand, ActionGroups.Element, 1, Menu);
        actions.Add("terminal.copy", "Copy All", CopyAllCommand, ActionGroups.Element, 2, Menu, toolTip: "Copy everything the terminal shows, with what was scrolled away");
        actions.Add("terminal.folder", "Choose Folder…", ChooseFolderCommand, ActionGroups.Element, 3, Menu, iconKey: "IconFolder", toolTip: FolderText);
        if (ElementCore.Data.Folder is not null)
        {
            actions.Add("terminal.padFolder", "Use the Pad's Project Folder", UsePadFolderCommand, ActionGroups.Element, 4, Menu);
        }

        actions.Add("terminal.panel", "Open in the Terminal Panel", OpenInPanelCommand, ActionGroups.Element, 5, Menu, toolTip: "Open a tab of the terminal panel with this shell in this folder");
    }
}
