using System.IO;
using System.Windows;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.Terminal;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Application.Launcher;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>One server in a card, used in the built-in terminal.</summary>
public sealed class SshElementDefinition : ElementDefinition
{
    public override CanvasItemType Type => CanvasItemType.Ssh;
    public override string DisplayName => "SSH";
    public override IReadOnlyList<string> OtherNames => ["server", "remote", "linux", "secure shell", "putty", "خادم", "سيرفر", "اتصال بخادم"];
    public override string Description => "One server: connect with a click and use it in a terminal. It never connects by itself and never keeps a password";
    public override string BadgeColor => "#0F766E";
    public override string IconKey => "IconElementSsh";
    public override ElementCategory Category => ElementCategory.Tools;
    public override int SliderOrder => 18;
    public override Size DefaultSize => new(620, 360);
    public override ElementCapabilities Capabilities => ElementCapabilities.None;
    public override string? ResourceDictionaryPath => "Elements/Ssh/SshElement.xaml";

    public override IPersistedElementCore? LoadCore(string? storedText) => SshElementCore.Load(storedText);

    protected override string? CreateInitialContent() => new SshElementCore().Save();

    protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) => new SshElementViewModel(this, model, services);
}

public enum SshState
{
    NotConnected,
    Connecting,
    Connected,
    Ended
}

/// <summary>
/// The server of the card and its connection, which is in <see cref="TerminalCardSessions"/>. Only <see cref="ConnectCommand"/>
/// starts one, and that is a click of the user of this computer: loading, pasting, undo, copying and an ended connection never do.
/// </summary>
public sealed class SshElementViewModel : CoreElementViewModel<SshElementCore>, ITerminalCard
{
    private static readonly TimeSpan LookAfter = TimeSpan.FromMilliseconds(250);

    private TerminalSession? _session;
    private SshState _state;
    private string? _typed;
    private string? _notice;
    private string? _connectedTo;
    private bool _isStarting;
    private bool _isWaiting;
    private bool _wantsKeyboard;
    private int _isLooking;

    public SshElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
        ConnectCommand = new AsyncRelayCommand(ConnectAsync, () => CanConnect, ex => Notifications.ReportCrash("Connect", ex));
        DisconnectCommand = new AsyncRelayCommand(DisconnectAsync, () => IsRunning, ex => Notifications.ReportCrash("Disconnect", ex));
        ChooseSavedCommand = new AsyncRelayCommand(ChooseSavedAsync, () => CanChange, ex => Notifications.ReportCrash("Choose a Saved Server", ex));
        EditCommand = new AsyncRelayCommand(EditAsync, () => CanChange && !IsEmpty, ex => Notifications.ReportCrash("Edit Server", ex));
        CopyCommand = new RelayCommand(Copy, () => !IsEmpty, ex => Notifications.ReportCrash("Copy the ssh Command", ex));
        AfterConnectCommand = new AsyncRelayCommand(AskAfterConnectAsync, () => CanUse && !IsEmpty, ex => Notifications.ReportCrash("Run after Connecting", ex));
        ForwardCommand = new AsyncRelayCommand(AskForwardAsync, () => CanUse && !IsEmpty, ex => Notifications.ReportCrash("Port Forward", ex));
        KeepAliveCommand = new AsyncRelayCommand(() => ChangeAsync(d => d with { KeepAlive = !d.KeepAlive }), () => CanUse, ex => Notifications.ReportCrash("Keep Alive", ex));
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(IsEditing) or nameof(IsHeld))
            {
                NotifyAll();
            }
        };
        if (Sessions is { } sessions)
        {
            sessions.Changed += OnSessionsChanged;
        }
    }

    /// <summary>Connects, again when a connection is there.</summary>
    public ICommand ConnectCommand { get; }

    public ICommand DisconnectCommand { get; }

    public ICommand ChooseSavedCommand { get; }

    public ICommand EditCommand { get; }

    public ICommand CopyCommand { get; }

    public ICommand AfterConnectCommand { get; }

    public ICommand ForwardCommand { get; }

    public ICommand KeepAliveCommand { get; }

    /// <summary>What the box of the card holds until Enter or a click elsewhere.</summary>
    public string Line
    {
        get => _typed ?? SshElementCore.Line(ElementCore.Data);
        set
        {
            if (!IsHeld && value != Line)
            {
                _typed = value;
                Notice = null;
                OnPropertyChanged();
            }
        }
    }

    public bool IsEmpty => ElementCore.IsEmpty;

    /// <summary>The server's name: of the connection that is there, else of the one a click makes.</summary>
    public string ServerName => IsRunning && _connectedTo is { } name ? name : Filled(SshElementCore.Name(ElementCore.Data));

    /// <summary>The whole way to the server, for a tooltip.</summary>
    public string ServerText => Filled(SshElementCore.Line(ElementCore.Data));

    public TerminalSession? Session => IsOwn ? _session : null;

    public bool HasStartPlace => false;

    public (int Columns, int Rows) GridSize { get; set; } = (80, 20);

    public double TextSize
    {
        get => Sessions?.FontSizeOf(Id) ?? TerminalCardSessions.DefaultFontSize;
        set => Sessions?.SetFontSize(Id, value);
    }

    public SshState State
    {
        get => _state;
        private set
        {
            if (SetProperty(ref _state, value))
            {
                Notify(nameof(StateText), nameof(EndsWhenDeleted));
            }
        }
    }

    public string StateText => State switch
    {
        SshState.Connecting => "Connecting…",
        SshState.Connected => "Connected",
        SshState.Ended => "Ended",
        _ => "Not connected"
    };

    /// <summary>The box to write the server in, instead of its name.</summary>
    public bool ShowsBox => Session is null && !IsHeld && (IsEmpty || IsEditing);

    public bool ShowsServer => Session is null && !IsEmpty && !ShowsBox;

    public bool HasSession => Session is not null;

    public bool IsRunning => Session is { IsRunning: true };

    public bool ShowsConnectAgain => HasSession && !IsRunning;

    public bool IsWaiting
    {
        get => _isWaiting;
        private set => SetProperty(ref _isWaiting, value);
    }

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

    public override bool CanClear => false; // Edit writes another server; there is no other content

    /// <summary>A server's name and what its terminal shows are private: no model and no agent reads them.</summary>
    public override string? AiContextText => null;

    internal override string? EndsWhenDeleted => IsRunning ? $"The SSH connection to {ServerName} ends." : null;

    protected override bool SwitchesToLeftToRightWhenCodeTyped => false;

    protected override bool HasUnsavedEdits => _typed is not null || base.HasUnsavedEdits;

    private bool IsOwn => Host is BoardViewModel { IsGuestPad: false };

    private bool CanUse => IsOwn && !IsHeld && Sessions is not null;

    private bool CanConnect => CanUse && !IsEmpty && !_isStarting;

    /// <summary>The server of a connection that is there stays; it is disconnected first.</summary>
    private bool CanChange => CanUse && !IsRunning && !_isStarting;

    private TerminalCardSessions? Sessions => GetAppService<TerminalCardSessions>();

    private SshClient? Client => GetAppService<SshClient>();

    public bool TakeKeyboardWish()
    {
        bool wants = _wantsKeyboard;
        _wantsKeyboard = false;
        return wants;
    }

    protected override void OnCoreReloaded()
    {
        _typed = null;
        Follow(Sessions?.Find(Id)); // one that the user started before, for example before another pad was opened
        NotifyAll();
    }

    protected override void OnVariablesChanged()
    {
        base.OnVariablesChanged();
        Notify(nameof(ServerName), nameof(ServerText));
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

    // ---------------------------------------------------------------- its server

    /// <summary>A line that can't be used stays in the box with the reason, and nothing is stored.</summary>
    public override async Task CommitEditsAsync()
    {
        if (_typed is { } typed && !IsHeld)
        {
            if (typed.Trim().Length > 0)
            {
                if (!SshElementCore.TryParse(typed, ElementCore.Data, out SshElementData? data, out string? problem))
                {
                    Notice = problem;
                    return;
                }

                ElementCore.Set(data);
            }

            _typed = null;
            Notice = null;
        }

        await base.CommitEditsAsync();
        NotifyAll();
    }

    private async Task EditAsync()
    {
        Notice = null;
        if (_session is not null && Sessions is { } sessions)
        {
            await sessions.EndAsync(Id); // it has ended already; its last words go
            Follow(null);
        }

        IsEditing = true;
        NotifyAll();
    }

    private async Task ChooseSavedAsync()
    {
        if (Client is not { } client || Tools?.Dialogs is not { } dialogs)
        {
            return;
        }

        IReadOnlyList<string> names;
        try
        {
            names = await client.SavedServersAsync();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Notice = "Your SSH settings file could not be read.";
            return;
        }

        if (names.Count == 0)
        {
            Notice = "Your SSH settings name no server. They are in the file config of the folder .ssh in your user folder.";
            return;
        }

        DialogChoice? choice = await dialogs.PickAsync("Choose a saved server", "The names in your own SSH settings. ssh uses what they say about it.", [.. names.Select(n => new DialogChoice(n, n))]);
        if (choice is not null && !IsDisposed && CanChange
            && SshElementCore.TryParse(choice.Key, ElementCore.Data, out SshElementData? data, out _))
        {
            Notice = null;
            _typed = null;
            IsEditing = false;
            await ChangeAsync(d => data with { AfterConnect = d.AfterConnect, KeepAlive = d.KeepAlive });
        }
    }

    private Task ChangeAsync(Func<SshElementData, SshElementData> change) => ApplyAsync(core => core.Set(change(core.Data)));

    private void Copy()
    {
        (SshElementData? filled, string? problem) = ElementCore.Fill(AllVariables, BoardId);
        Notice = problem;
        if (filled is not null)
        {
            CopyText(SshElementCore.Command(filled), "The ssh command");
        }
    }

    private async Task AskAfterConnectAsync()
    {
        if (Host is null || await Host.PromptAsync("Run after connecting", "A command that the server runs first, for example cd /var/www. Empty for none. Write no passwords here: it is stored with the card.", ElementCore.Data.AfterConnect ?? string.Empty) is not { } text
            || IsDisposed || !CanUse)
        {
            return;
        }

        string command = text.Trim();
        Notice = SshElementCore.AfterConnectProblem(command);
        if (Notice is null)
        {
            await ChangeAsync(d => d with { AfterConnect = command.Length == 0 ? null : command });
        }
    }

    private async Task AskForwardAsync()
    {
        if (Host is null || await Host.PromptAsync("Port forward", "Opens a port of this PC that leads through the server: local port, host, its port. For example 8080:localhost:80. Empty for none.", ElementCore.Data.Forward ?? string.Empty) is not { } text
            || IsDisposed || !CanUse)
        {
            return;
        }

        string? forward = null;
        string? problem = null;
        if (text.Trim().Length > 0 && !SshElementCore.TryParseForward(text, out forward, out problem))
        {
            Notice = problem;
            return;
        }

        Notice = null;
        await ChangeAsync(d => d with { Forward = forward });
    }

    // ---------------------------------------------------------------- connecting

    private async Task ConnectAsync()
    {
        if (!CanConnect || Sessions is not { } sessions || Client is not { } client)
        {
            return;
        }

        SetStarting(true);
        try
        {
            Notice = null;
            if (HasUnsavedEdits)
            {
                await CommitEditsAsync();
                if (HasNotice)
                {
                    return;
                }
            }

            (SshElementData? filled, string? problem) = ElementCore.Fill(AllVariables, BoardId);
            if (filled is null)
            {
                Notice = problem;
                return;
            }

            if (await Task.Run(client.Find) is not { } program)
            {
                Notice = SshClient.HowToAdd;
                return;
            }

            if (!await MayRunAsync(filled) || IsDisposed || !CanUse) // the question can stay open for long
            {
                return;
            }

            string name = SshElementCore.Name(filled);
            (int columns, int rows) = GridSize;
            _wantsKeyboard = true;
            _connectedTo = name;
            var profile = new ShellProfile(TerminalShellKind.Wsl, name, "SSH", program, string.Empty); // like WSL, a shell that is not Windows'
            TerminalLaunchSpec launch = client.Launch(program, filled);
            await sessions.StartAsync(Id, factory => new TerminalSession(profile, launch.WorkingDirectory, factory, columns: columns, rows: rows, launch: launch));
            Follow(sessions.Find(Id));
        }
        finally
        {
            SetStarting(false);
        }
    }

    /// <summary>A command for the server is shown and must be allowed once on this card. Without anybody to ask it is a no.</summary>
    private async Task<bool> MayRunAsync(SshElementData filled)
    {
        if (filled.AfterConnect is not { } command)
        {
            return true;
        }

        if (GetAppService<CommandApprovals>() is not { } approvals)
        {
            return false;
        }

        string mark = SshElementCore.Mark(Id, filled);
        if (await approvals.HasAsync(mark))
        {
            return true;
        }

        string message = $"After connecting, this server runs the command below with your rights there. Allow it only if you know what it does.\n\n{CommandElementCore.Visible(command)}\n\non {SshElementCore.Line(filled)}";
        if (Tools?.Dialogs is not { } dialogs || !await dialogs.ConfirmAsync("Run this after connecting?", message, "Connect and Run", "Cancel", DialogTone.Warning))
        {
            return false;
        }

        await approvals.AddAsync(mark);
        return true;
    }

    private async Task DisconnectAsync()
    {
        if (Sessions is { } sessions)
        {
            await sessions.EndAsync(Id);
            Follow(null);
            Notice = null;
            NotifyAll();
        }
    }

    private void SetStarting(bool isStarting)
    {
        _isStarting = isStarting;
        NotifyAll();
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
                    NotifyAll();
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

        if (_session is { } before)
        {
            before.OutputReceived -= OnOutput;
            before.StateChanged -= OnOutput;
        }

        _session = session;
        IsWaiting = session is { IsRunning: true };
        State = session is null ? SshState.NotConnected : SshState.Connecting;
        if (session is not null)
        {
            _connectedTo = session.Profile.DisplayName;
            session.OutputReceived += OnOutput;
            session.StateChanged += OnOutput;
            OnOutput(session, EventArgs.Empty);
        }
    }

    /// <summary>Raised on the reader's thread for every piece of output: one look a moment later serves all of them.</summary>
    private void OnOutput(object? sender, EventArgs e)
    {
        if (sender is TerminalSession session && Interlocked.Exchange(ref _isLooking, 1) == 0)
        {
            _ = Task.Run(() => LookAsync(session));
        }
    }

    private async Task LookAsync(TerminalSession session)
    {
        await Task.Delay(LookAfter).ConfigureAwait(false);
        Volatile.Write(ref _isLooking, 0);
        bool isRunning = session.IsRunning;
        TerminalScreenBuffer buffer = session.Buffer;
        string text = Unwrapped(buffer.GetText(Math.Max(0, buffer.TotalLines - 60), 0, buffer.TotalLines - 1, int.MaxValue), buffer.Columns);
        bool isConnected = isRunning && SshTalk.IsConnected(text);
        await DeliveryBus.RunOnUiAsync(() =>
        {
            if (session == _session && !IsDisposed)
            {
                Show(session, text, isRunning, isConnected);
            }
        }).ConfigureAwait(false);
    }

    private void Show(TerminalSession session, string text, bool isRunning, bool isConnected)
    {
        IsWaiting = isRunning && string.IsNullOrWhiteSpace(text);
        if (!isRunning)
        {
            session.OutputReceived -= OnOutput;
            session.StateChanged -= OnOutput;
            State = SshState.Ended;
            Notice = session.ExitCode is { } code ? SshTalk.Reason(text, code) : "ssh could not start; read why above.";
        }
        else if (!isConnected && !session.WasTypedInto)
        {
            State = SshState.Connecting; // a greeting before the sign-in looked like the server's prompt
        }
        else if (isConnected)
        {
            State = SshState.Connected;
            if (session.WasTypedInto)
            {
                session.OutputReceived -= OnOutput; // only its end matters now
            }
        }

        NotifyAll();
    }

    /// <summary>Joins the lines that the terminal broke because it is narrow.</summary>
    private static string Unwrapped(string text, int columns)
    {
        var whole = new System.Text.StringBuilder(text.Length);
        foreach (string line in text.Split("\r\n"))
        {
            whole.Append(line);
            _ = line.Length >= columns ? whole : whole.Append('\n');
        }

        return whole.ToString();
    }

    private void NotifyAll()
    {
        Notify(nameof(Session), nameof(HasSession), nameof(IsRunning), nameof(ShowsConnectAgain), nameof(ShowsBox), nameof(ShowsServer), nameof(IsEmpty), nameof(Line), nameof(ServerName), nameof(ServerText));
        RaiseCanExecute(ConnectCommand, DisconnectCommand, ChooseSavedCommand, EditCommand, CopyCommand, AfterConnectCommand, ForwardCommand, KeepAliveCommand);
    }

    protected override void ContributeActions(ActionList actions, ElementActionContext context)
    {
        base.ContributeActions(actions, context);
        if (!IsOwn)
        {
            return;
        }

        const ActionPlacement Menu = ActionPlacement.ContextMenu;
        SshElementData data = ElementCore.Data;
        actions.Add("card.edit", "Edit", EditCommand, ActionGroups.Open, 10, Menu, iconKey: "IconEdit", toolTip: IsRunning ? "Disconnect first" : "Write another server");
        if (HasSession)
        {
            actions.Add("ssh.reconnect", "Reconnect", ConnectCommand, ActionGroups.Element, 0, Menu, toolTip: ServerText);
        }

        actions.Add("ssh.copy", "Copy the ssh Command", CopyCommand, ActionGroups.Element, 1, Menu);
        actions.Add("ssh.after", data.AfterConnect is null ? "Run after Connecting…" : "Change What Runs after Connecting…", AfterConnectCommand, ActionGroups.Element, 2, Menu, toolTip: data.AfterConnect ?? "A command that the server runs first");
        actions.Add("ssh.forward", data.Forward is null ? "Port Forward…" : $"Port Forward {data.Forward}…", ForwardCommand, ActionGroups.Element, 3, Menu, toolTip: "From the next connection on");
        actions.Add(new ActionDescriptor("ssh.alive", "Keep Alive", KeepAliveCommand)
        {
            Group = ActionGroups.Element, Order = 4, Placement = Menu, IsChecked = data.KeepAlive, ToolTip = "Says hello every 30 seconds, so a quiet connection is not dropped. From the next connection on"
        });
    }
}
