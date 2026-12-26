using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.Terminal;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Application.Launcher;
using Maswadda.Application.Ports;
using Maswadda.Application.Variables;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Infrastructure.Launcher;

namespace Maswadda.App.Elements;

/// <summary>One saved command with a Run button and its last output.</summary>
public sealed class CommandElementDefinition : ElementDefinition
{
    public override CanvasItemType Type => CanvasItemType.Command;
    public override string DisplayName => "Command";
    public override IReadOnlyList<string> OtherNames => ["run", "script", "shell", "cmd", "console", "build", "أمر", "تشغيل"];
    public override string Description => "One saved command: run it with a click, stop it, and see its last lines. It runs only by your click, or by a Hook you allowed";
    public override string BadgeColor => "#475569";
    public override string IconKey => "IconElementCommand";
    public override ElementCategory Category => ElementCategory.Tools;
    public override int SliderOrder => 16;
    public override Size DefaultSize => new(320, 180);
    public override string? ResourceDictionaryPath => "Elements/Command/CommandElement.xaml";

    public override IPersistedElementCore? LoadCore(string? storedText) => CommandElementCore.Load(storedText);

    protected override string? CreateInitialContent() => new CommandElementCore().Save();

    protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) => new CommandElementViewModel(this, model, services);
}

/// <summary>
/// The command of the card and its run. <see cref="RunCommand"/> starts it, or a hook the user allowed (<see cref="CommandRunner"/>): loading, pasting, undo and copying
/// change only the text. The run itself is in <see cref="CommandRuns"/>, so it goes on while another pad is open.
/// </summary>
public sealed class CommandElementViewModel : CoreElementViewModel<CommandElementCore>
{
    private static readonly TimeSpan LookEvery = TimeSpan.FromMilliseconds(150);
    private static readonly TimeSpan LookAfterEvery = TimeSpan.FromSeconds(1);

    private CommandRun? _run;
    private CommandView? _view;
    private string? _notice;
    private bool _isStarting;

    // What the card held before the user began to type: a command of somebody else does not become the user's by a small change.
    private (bool WasEmpty, string Mark)? _typedFrom;

    public CommandElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
        RunCommand = new AsyncRelayCommand(RunAsync, () => CanRun, ex => Notifications.ReportCrash("Run Command", ex));
        StopCommand = new AsyncRelayCommand(StopAsync, () => IsRunning || HasLeftovers, ex => Notifications.ReportCrash("Stop Command", ex), allowReentrancy: true);
        ChooseFolderCommand = new AsyncRelayCommand(ChooseFolderAsync, () => !IsHeld, ex => Notifications.ReportCrash("Choose Folder", ex));
        UsePadFolderCommand = new AsyncRelayCommand(() => SetFolderAsync(null), () => !IsHeld && ElementCore.Data.Folder is not null, ex => Notifications.ReportCrash("Use the Pad's Folder", ex));
        OpenInTerminalCommand = new AsyncRelayCommand(OpenInTerminalAsync, onError: ex => Notifications.ReportCrash("Open in Terminal", ex));
        CopyOutputCommand = new RelayCommand<System.Collections.IList>(CopyOutput, onError: ex => Notifications.ReportCrash("Copy Output", ex));
        if (Runs is { } runs)
        {
            runs.Started += OnStarted;
            runs.Forgotten += OnForgotten;
        }

        CopyAllOutputCommand = new RelayCommand(() => CopyOutput(null), () => Lines.Count > 0, ex => Notifications.ReportCrash("Copy Output", ex));
    }

    public ICommand RunCommand { get; }

    /// <summary>Ends the command with everything it started.</summary>
    public ICommand StopCommand { get; }

    public ICommand ChooseFolderCommand { get; }

    public ICommand UsePadFolderCommand { get; }

    public ICommand OpenInTerminalCommand { get; }

    /// <summary>Copies the selected lines, or all.</summary>
    public ICommand CopyOutputCommand { get; }

    private ICommand CopyAllOutputCommand { get; }

    /// <summary>The command as written; only the box of the card sets it.</summary>
    public string CommandText
    {
        get => ElementCore.Data.Command;
        set
        {
            string text = value.ReplaceLineEndings(" ");
            if (text == ElementCore.Data.Command || IsHeld)
            {
                return;
            }

            NoteChange();
            ElementCore.Data.Command = text;
            Notice = null;
            Notify(nameof(CommandText), nameof(CanRun), nameof(CanShowRun));
            RaiseCanExecute(RunCommand);
        }
    }

    /// <summary>Where it runs; null when the pad has no project folder and none was chosen.</summary>
    public string? Folder => ElementCore.Data.Folder ?? (Host as BoardViewModel)?.ProjectFolder;

    public string FolderText => Folder is { } folder ? $"Runs in {folder}" : "No folder yet: choose one in the right-click menu";

    /// <summary>The newest lines, at most <see cref="CommandRun.MaxLines"/>. They are never stored.</summary>
    public EnvironmentOutputLines Lines { get; } = [];

    public bool IsRunning => _view is { IsRunning: true };

    public bool HasLeftovers => _view is { HasLeftovers: true };

    public bool HasRun => _view is not null;

    public bool HasFailed => _view is { IsRunning: false, WasStopped: false, ExitCode: not 0 };

    /// <summary>The state, the exit code and the duration.</summary>
    public string Status => _view is not { } view ? string.Empty
        : (view.IsRunning ? "Running" : view.WasStopped ? "Stopped" : $"Exit code {view.ExitCode}")
          + $" · {Took(view.Duration)}" + (view.HasLeftovers ? " · something it started still runs" : string.Empty);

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

    public bool CanRun => CanShowRun && !_isStarting;

    /// <summary>There is a command, and this is the user's own pad.</summary>
    public bool CanShowRun => !ElementCore.IsEmpty && !IsRunning && !IsHeld && Host is BoardViewModel { IsGuestPad: false } && Runs is not null;

    /// <summary>Following the output of the last run, for tests.</summary>
    public Task Following { get; private set; } = Task.CompletedTask;

    protected override string ContentName => "its command";

    protected override bool SwitchesToLeftToRightWhenCodeTyped => false;

    /// <summary>A command can name servers and hold keys: no model and no agent reads it.</summary>
    public override string? AiContextText => null;

    private CommandRuns? Runs => GetAppService<CommandRuns>();

    private CommandApprovals? Approvals => GetAppService<CommandApprovals>();

    protected override void OnCoreReloaded()
    {
        _typedFrom = null;
        Notice = null;
        Notify(nameof(CommandText), nameof(Folder), nameof(FolderText));

        // It only looks at a run that the user started before, for example on another pad or in another window.
        if (_run is null && Runs?.Find(Id) is { } run)
        {
            Follow(run);
        }

        NotifyRun();
    }

    private void DropRun()
    {
        _run = null;
        _view = null;
        Lines.Replace([]);
        NotifyRun();
    }

    /// <summary>Clear ends what runs and drops the output.</summary>
    protected override void StopWork()
    {
        base.StopWork();
        Notice = null;
        _ = Runs?.ForgetAsync(Id);
        DropRun();
    }

    public override async Task CommitEditsAsync()
    {
        await RememberTypedAsync();
        await base.CommitEditsAsync();
    }

    // ---------------------------------------------------------------- what the user wrote or allowed

    private void NoteChange() => _typedFrom ??= (ElementCore.IsEmpty && ElementCore.Data.Folder is null, ElementCore.Mark);

    private async Task RememberTypedAsync()
    {
        if (_typedFrom is not { } from || Approvals is not { } approvals)
        {
            return;
        }

        _typedFrom = null;
        string mark = ElementCore.Mark;
        if (!ElementCore.IsEmpty && (from.WasEmpty || await approvals.HasAsync(from.Mark)))
        {
            await approvals.AddAsync(mark);
        }
    }

    /// <summary>True when the user wrote this command here or allows it now. Without anybody to ask it is a no.</summary>
    private async Task<bool> MayRunAsync(string mark, string command, string folder)
    {
        if (Approvals is not { } approvals)
        {
            return false;
        }

        if (await approvals.HasAsync(mark))
        {
            return true;
        }

        string message = $"You did not write this command on this computer. It can do everything that you can do here, so run it only if you know what it does.\n\n{CommandElementCore.Visible(Filled(command))}\n\nin {CommandElementCore.Visible(folder)}";
        if (Tools?.Dialogs is not { } dialogs || !await dialogs.ConfirmAsync("Run this command?", message, "Run", "Cancel", DialogTone.Warning))
        {
            return false;
        }

        await approvals.AddAsync(mark);
        return true;
    }

    // ---------------------------------------------------------------- run and stop

    private async Task RunAsync()
    {
        if (!CanRun || Runs is not { } runs)
        {
            return;
        }

        SetStarting(true);
        try
        {
            await CommitEditsAsync();
            Notice = null;
            (string command, string mark) = (ElementCore.Command, ElementCore.Mark);
            if (Folder is not { } folder)
            {
                Notice = "Choose a folder in the right-click menu, or link a project folder to this pad.";
                return;
            }

            if (!await MayRunAsync(mark, command, folder) || !CanRunNow())
            {
                return;
            }

            (string text, IReadOnlyList<string> secrets, IReadOnlyList<string> missing) = await Task.Run(() => CommandRunner.FillForRun(AllVariables, command, BoardId));
            if (missing.Count > 0)
            {
                Notice = $"No value for {string.Join(", ", missing.Select(m => "{{" + m + "}}"))}.";
                return;
            }

            Follow(await runs.StartAsync(Id, text, folder, secrets));
        }
        catch (LauncherException ex)
        {
            Notice = ex.Message;
        }
        finally
        {
            SetStarting(false);
        }

        // The question can stay open for long; the card may be gone or held by somebody by now.
        bool CanRunNow() => !IsDisposed && !IsHeld && Host is BoardViewModel { IsGuestPad: false };
    }

    private async Task StopAsync()
    {
        if (Runs is { } runs)
        {
            await runs.StopAsync(Id);
        }
    }

    private void SetStarting(bool isStarting)
    {
        _isStarting = isStarting;
        NotifyRun();
    }

    // ---------------------------------------------------------------- its output

    /// <summary>A hook started it: the card shows that run as its own.</summary>
    private void OnStarted(Guid card)
    {
        if (card == Id && !_isStarting) // its own click follows the run itself
        {
            _ = DeliveryBus.RunOnUiAsync(() =>
            {
                if (!IsDisposed && Runs?.Find(Id) is { } run && run != _run)
                {
                    Follow(run);
                }
            });
        }
    }

    protected override void OnDisposing()
    {
        if (Runs is { } runs)
        {
            runs.Started -= OnStarted;
            runs.Forgotten -= OnForgotten;
        }

        base.OnDisposing();
    }

    /// <summary>Another window with this card cleared it.</summary>
    private void OnForgotten(Guid card)
    {
        if (card == Id)
        {
            _ = DeliveryBus.RunOnUiAsync(() =>
            {
                if (!IsDisposed && _run is not null && Runs?.Find(Id) is null)
                {
                    DropRun();
                }
            });
        }
    }

    private void Follow(CommandRun run)
    {
        _run = run;
        _view = null;
        Following = FollowAsync(run);
    }

    private async Task FollowAsync(CommandRun run)
    {
        while (true)
        {
            CommandView view = await Task.Run(run.Look);
            if (IsDisposed || _run != run)
            {
                return;
            }

            Show(view);
            if (view is { IsRunning: false, HasLeftovers: false })
            {
                return;
            }

            await Task.WhenAny(Task.Delay(view.IsRunning ? LookEvery : LookAfterEvery), view.IsRunning ? run.Ended : Task.Delay(-1));
        }
    }

    private void Show(CommandView view)
    {
        CommandView? before = _view;
        _view = view;
        long added = view.Total - (before?.Total ?? 0);
        if (before is null || added < 0 || added > 0 || view.Rest != before.Rest)
        {
            if (before is { Rest: null } && view.Rest is null && added > 0 && view.Total <= CommandRun.MaxLines)
            {
                Lines.Append([.. view.Lines.Skip((int)before.Total).Select(l => new EnvironmentOutputLine(l))]);
            }
            else
            {
                Lines.Replace((view.Rest is { } rest ? view.Lines.Append(rest) : view.Lines).Select(l => new EnvironmentOutputLine(l)));
            }
        }

        NotifyRun();
    }

    private void NotifyRun()
    {
        Notify(nameof(IsRunning), nameof(HasLeftovers), nameof(HasRun), nameof(HasFailed), nameof(Status), nameof(CanRun), nameof(CanShowRun));
        RaiseCanExecute(RunCommand, StopCommand, UsePadFolderCommand, CopyAllOutputCommand);
    }

    private static string Took(TimeSpan time) => time.TotalSeconds < 60
        ? string.Create(CultureInfo.InvariantCulture, $"{time.TotalSeconds:0.0} s")
        : time.TotalHours < 1 ? $"{time.Minutes} min {time.Seconds} s" : $"{(int)time.TotalHours} h {time.Minutes} min";

    private void CopyOutput(System.Collections.IList? selected)
    {
        IEnumerable<EnvironmentOutputLine> lines = selected is { Count: > 0 } ? Lines.Where(l => selected.Contains(l)) : Lines;
        if (string.Join(Environment.NewLine, lines) is { Length: > 0 } text)
        {
            GetAppService<IClipboardPort>()?.SetText(text);
        }
    }

    // ---------------------------------------------------------------- its folder

    private async Task ChooseFolderAsync()
    {
        if (Host?.CreateActionContext().Board.CreationServices?.PickFolder("Choose the folder the command runs in") is { Length: > 0 } folder)
        {
            await SetFolderAsync(folder);
        }
    }

    public async Task SetFolderAsync(string? folder)
    {
        if (IsHeld)
        {
            return;
        }

        NoteChange();
        ElementCore.Data.Folder = folder;
        await RememberTypedAsync();
        await ApplyAsync(_ => { });
    }

    private async Task OpenInTerminalAsync()
    {
        if (Folder is not { } folder || !await Task.Run(() => Directory.Exists(folder)))
        {
            Notice = Folder is null ? "Choose a folder first." : $"The folder is not there: {Folder}";
        }
        else if (AppWindows.AppWindowsHost.Front() is { } window)
        {
            TerminalCommands.OpenFolder.Execute(folder, window);
        }
    }

    protected override void ContributeActions(ActionList actions, ElementActionContext context)
    {
        base.ContributeActions(actions, context);
        if (Host is not BoardViewModel { IsGuestPad: false })
        {
            return;
        }

        const ActionPlacement Menu = ActionPlacement.ContextMenu;
        if (IsRunning || HasLeftovers)
        {
            actions.Add("command.stop", IsRunning ? "Stop" : "Stop What It Left Running", StopCommand, ActionGroups.Element, 0, Menu, toolTip: "End it with everything it started");
        }

        if (!IsRunning)
        {
            actions.Add("command.run", "Run", RunCommand, ActionGroups.Element, 1, Menu, iconKey: "IconPlay", toolTip: FolderText);
        }

        actions.Add("command.copy", "Copy Output", CopyAllOutputCommand, ActionGroups.Element, 2, Menu, toolTip: "Copy the lines that are shown");
        actions.Add("command.folder", "Choose Folder…", ChooseFolderCommand, ActionGroups.Element, 3, Menu, iconKey: "IconFolder", toolTip: FolderText);
        if (ElementCore.Data.Folder is not null)
        {
            actions.Add("command.padFolder", "Use the Pad's Project Folder", UsePadFolderCommand, ActionGroups.Element, 4, Menu);
        }

        actions.Add("command.terminal", "Open in Terminal", OpenInTerminalCommand, ActionGroups.Element, 5, Menu, toolTip: "Open a terminal tab in this folder");
    }
}
