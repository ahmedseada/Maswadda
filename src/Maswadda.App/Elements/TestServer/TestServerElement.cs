using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.Services;
using Maswadda.App.ViewModels;
using Maswadda.Application.ApiRequests;
using Maswadda.Application.Elements;
using Maswadda.Application.TestServers;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>A published website that runs in a closed box on this PC.</summary>
public sealed class TestServerElementDefinition : ElementDefinition
{
    public override CanvasItemType Type => CanvasItemType.TestServer;
    public override string DisplayName => "Test Server";
    public override IReadOnlyList<string> OtherNames => ["nginx", "web server", "localhost", "deploy", "published website", "https", "خادم تجربة", "خادم ويب", "تجربة موقع"];
    public override string Description => "Runs a published website with nginx in a closed box on this PC, and throws it away on Stop";
    public override string BadgeColor => "#15803D";
    public override string IconKey => "IconElementTestServer";
    public override ElementCategory Category => ElementCategory.Tools;
    public override int SliderOrder => 19;
    public override Size DefaultSize => new(440, 200);
    public override ElementCapabilities Capabilities => ElementCapabilities.Direction;
    public override string? ResourceDictionaryPath => "Elements/TestServer/TestServerElement.xaml";

    public override IPersistedElementCore? LoadCore(string? storedText) => TestServerElementCore.Load(storedText);

    protected override string? CreateInitialContent() => new TestServerElementCore().Save();

    protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) => new TestServerElementViewModel(this, model, services);
}

/// <summary>A line of the log. A class, so that two equal lines can be selected apart.</summary>
public sealed class TestServerLogLine(string text)
{
    public string Text { get; } = text;

    public override string ToString() => Text;
}

/// <summary>
/// The folder of the card and its server, which is in <see cref="TestServerRuns"/>. Only <see cref="StartCommand"/> and "Test again"
/// start one, and that is a click of the user of this computer: loading, pasting, undo, copying, agents and guests never do.
/// </summary>
public sealed class TestServerElementViewModel : CoreElementViewModel<TestServerElementCore>
{
    public const string NginxPage = "https://nginx.org/en/download.html";

    private const int AnswerLines = 12;

    private static readonly TimeSpan LogEvery = TimeSpan.FromMilliseconds(300);

    private TestServerSession? _session;
    private IReadOnlyList<TestServerLogLine> _lines = [];
    private string? _ownCertificate;
    private string? _notice;
    private string _request = string.Empty;
    private bool _showsLog;
    private bool _needsNginx;
    private bool _asksPassword;
    private bool _isBusy;
    private bool _isFollowingLog;

    public TestServerElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
        StartCommand = new AsyncRelayCommand(() => StartAsync(null), () => CanStart, ex => Notifications.ReportCrash("Start the Test Server", ex));
        StartWithPasswordCommand = new AsyncRelayCommand<PasswordBox>(StartWithPasswordAsync, onError: ex => Notifications.ReportCrash("Start the Test Server", ex));
        StopCommand = new AsyncRelayCommand(StopAsync, () => IsActive, ex => Notifications.ReportCrash("Stop the Test Server", ex));
        OpenCommand = new RelayCommand(() => Open(Address), () => IsRunning, ex => Notifications.ReportCrash("Open the Test Server", ex));
        CopyAddressCommand = new RelayCommand(() => CopyText(Address, "The address"), () => IsRunning, ex => Notifications.ReportCrash("Copy Address", ex));
        LogCommand = new RelayCommand(() => ShowsLog = !ShowsLog, () => HasLog, ex => Notifications.ReportCrash("Log", ex));
        CopyLogCommand = new RelayCommand<System.Collections.IList>(CopyLog, onError: ex => Notifications.ReportCrash("Copy the Log", ex));
        SendCommand = new AsyncRelayCommand(SendAsync, () => IsRunning && !_isBusy, ex => Notifications.ReportCrash("Test Request", ex));
        RenameCommand = new AsyncRelayCommand(RenameAsync, () => CanChange, ex => Notifications.ReportCrash("Name in the Address", ex));
        HttpsCommand = new AsyncRelayCommand(() => ChangeAsync(d => d with { Https = !d.Https }), () => CanChange, ex => Notifications.ReportCrash("HTTPS", ex));
        RedirectCommand = new AsyncRelayCommand(() => ChangeAsync(d => d with { RedirectToHttps = !d.RedirectToHttps }), () => CanChange, ex => Notifications.ReportCrash("HTTP to HTTPS", ex));
        CertificateCommand = new AsyncRelayCommand(ChooseCertificateAsync, () => CanChange, ex => Notifications.ReportCrash("Certificate", ex));
        GetNginxCommand = new RelayCommand(() => Open(NginxPage), onError: ex => Notifications.ReportCrash("Get nginx", ex));
        NginxCommand = new AsyncRelayCommand(ChooseNginxAsync, () => CanUse, ex => Notifications.ReportCrash("nginx Folder", ex));
        BackCommand = new RelayCommand<PasswordBox>(Back);
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(IsHeld))
            {
                NotifyAll();
            }
        };
        if (Runs is { } runs)
        {
            runs.Changed += OnRunsChanged;
        }
    }

    public ICommand StartCommand { get; }

    /// <summary>Its parameter is the box with the password, which is emptied at once.</summary>
    public ICommand StartWithPasswordCommand { get; }

    /// <summary>Also gives up a start.</summary>
    public ICommand StopCommand { get; }

    public ICommand OpenCommand { get; }

    public ICommand CopyAddressCommand { get; }

    public ICommand LogCommand { get; }

    public ICommand CopyLogCommand { get; }

    public ICommand SendCommand { get; }

    public ICommand RenameCommand { get; }

    public ICommand HttpsCommand { get; }

    public ICommand RedirectCommand { get; }

    public ICommand CertificateCommand { get; }

    public ICommand GetNginxCommand { get; }

    public ICommand NginxCommand { get; }

    /// <summary>From the question for nginx or a password to the card.</summary>
    public ICommand BackCommand { get; }

    /// <summary>Tests put their own in place of the browser.</summary>
    public Action<string> OpenAddress { get; set; } = Browser.Open;

    public TestServerState State => _session?.State ?? TestServerState.Stopped;

    public string StateText => State switch
    {
        TestServerState.Starting => "Starting",
        TestServerState.Running => "Running",
        TestServerState.Failed => "Failed",
        _ => "Stopped"
    };

    public string ServerName => ElementCore.Name;

    public string? FolderText => ElementCore.Data.Folder;

    public bool HasFolder => !ElementCore.IsEmpty;

    public bool IsStarting => State == TestServerState.Starting;

    public bool IsRunning => State == TestServerState.Running;

    public bool ShowsStart => HasFolder && IsOwn && !IsActive && !NeedsNginx && !AsksPassword;

    /// <summary>What the browser opens; the secure one when there is one.</summary>
    public string Address => (_session?.Run?.SecureAddress ?? _session?.Run?.Address)?.AbsoluteUri.TrimEnd('/') ?? string.Empty;

    /// <summary>What happens while it starts, or why it failed.</summary>
    public string Progress => IsStarting ? _session!.Text : string.Empty;

    public string? Fault => State == TestServerState.Failed ? _session!.Text : null;

    /// <summary>What the box can't do. It is said before the first start, and while it runs.</summary>
    public bool ShowsLimits => HasFolder && !ShowsLog && !NeedsNginx && !AsksPassword && State is TestServerState.Stopped or TestServerState.Running;

    /// <summary>The names of settings that look like passwords or keys, never a value.</summary>
    public string? SecretsText => _session?.Run?.Secrets is { Count: > 0 } names && !ShowsLog
        ? $"Its copy holds passwords or keys: {string.Join(", ", names.Take(3))}{(names.Count > 3 ? $" and {names.Count - 3} more" : string.Empty)}."
        : null;

    public string? Notice
    {
        get => _notice;
        private set => SetProperty(ref _notice, value);
    }

    /// <summary>nginx has to be chosen first.</summary>
    public bool NeedsNginx
    {
        get => _needsNginx;
        private set
        {
            if (SetProperty(ref _needsNginx, value))
            {
                NotifyAll();
            }
        }
    }

    /// <summary>The user's own certificate is there, and its password is asked for, each time again.</summary>
    public bool AsksPassword
    {
        get => _asksPassword;
        private set
        {
            if (SetProperty(ref _asksPassword, value))
            {
                NotifyAll();
            }
        }
    }

    public string PasswordText => $"Password of {Path.GetFileName(_ownCertificate)}";

    public bool HasLog => _session is not null;

    public bool ShowsLog
    {
        get => _showsLog && HasLog && !AsksPassword && !NeedsNginx;
        set
        {
            _showsLog = value;
            NotifyAll();
            FollowLog();
        }
    }

    public IReadOnlyList<TestServerLogLine> Lines
    {
        get => _lines;
        private set => SetProperty(ref _lines, value);
    }

    /// <summary>The host name and path of the card's own request, like <c>shop.example.com/login</c>.</summary>
    public string Request
    {
        get => _request;
        set => SetProperty(ref _request, value ?? string.Empty);
    }

    public override string ChooseLabel => "Choose folder…";

    public override string? ChooseHint => "or drop a published website here";

    public override bool CanClear => false; // another folder can be chosen; there is no other content

    /// <summary>A path of this PC is private: no model and no agent reads it.</summary>
    public override string? AiContextText => null;

    internal override string? EndsWhenDeleted => IsActive ? $"The test server {ServerName} stops, and its copy is removed." : null;

    protected override bool NeedsTarget => ElementCore.IsEmpty;

    private bool IsActive => IsStarting || IsRunning;

    private bool IsOwn => Host is BoardViewModel { IsGuestPad: false };

    private bool CanUse => IsOwn && !IsHeld && Runs is not null;

    private bool CanStart => CanUse && HasFolder && !_isBusy && !IsStarting;

    /// <summary>A running server keeps what it was started with; it is stopped first.</summary>
    private bool CanChange => CanUse && !IsActive && !_isBusy;

    private TestServerRuns? Runs => GetAppService<TestServerRuns>();

    protected override void OnCoreReloaded()
    {
        _session = Runs?.Find(Id); // one that the user started before, for example before another pad was opened
        NotifyAll();
        NotifyTarget();
    }

    protected override void OnDisposing()
    {
        if (Runs is { } runs)
        {
            runs.Changed -= OnRunsChanged;
        }

        base.OnDisposing();
    }

    // ---------------------------------------------------------------- what it runs

    protected override async Task ChooseAsync()
    {
        if (CanChange && PickFolder("Choose the published folder") is { } folder)
        {
            await UseFileAsync(folder);
        }
    }

    protected override async Task UseFileAsync(string path)
    {
        if (!CanChange)
        {
            return;
        }

        if (!TerminalElementCore.IsFolder(path) || !await Task.Run(() => Directory.Exists(path)))
        {
            Tell("That is not a folder on this PC. Use the published folder itself.");
            return;
        }

        string? name = TestServerElementCore.NameFrom(await Task.Run(() => PublishedSite.NameOf(path)));
        if (IsDisposed || !CanChange)
        {
            return;
        }

        Tell(null);
        if (_session is not null && Runs is { } runs)
        {
            await runs.EndAsync(Id); // it failed; its log was of the other folder
        }

        await ChangeAsync(d => d with { Folder = path, Name = name });
    }

    private void Tell(string? text)
    {
        EmptyNotice = text;
        Notice = text;
    }

    private string? PickFolder(string title) => Host?.CreateActionContext().Board.CreationServices?.PickFolder(title) is { Length: > 0 } folder ? folder : null;

    private async Task ChangeAsync(Func<TestServerElementData, TestServerElementData> change)
    {
        await ApplyAsync(core => core.Set(change(core.Data)));
        NotifyAll();
        NotifyTarget();
    }

    private async Task RenameAsync()
    {
        if (Host is null || await Host.PromptAsync("Name in the address", "The site opens as name.localhost. Letters a to z, digits and hyphens.", ServerName) is not { } text || IsDisposed || !CanChange)
        {
            return;
        }

        if (TestServerElementCore.NameFrom(text) is not { } name)
        {
            Notice = "A name needs letters a to z or digits.";
            return;
        }

        Notice = null;
        await ChangeAsync(d => d with { Name = name });
    }

    private async Task ChooseCertificateAsync()
    {
        if (Tools?.Dialogs is not { } dialogs)
        {
            return;
        }

        const string Own = "own";
        DialogChoice? choice = await dialogs.PickAsync("Certificate", "A test certificate is made for each start and deleted on Stop. This PC never trusts it, so a browser warns.",
        [
            new DialogChoice(nameof(TestCertificateKind.Valid), "Test certificate"),
            new DialogChoice(nameof(TestCertificateKind.Expired), "Expired test certificate", "To see how a browser or a program takes it"),
            new DialogChoice(nameof(TestCertificateKind.WrongName), "Test certificate for another name", "To see how a browser or a program takes it"),
            new DialogChoice(Own, "My own .pfx file…", "Its password is asked for at each start and never saved")
        ], selectedKey: _ownCertificate is null ? ElementCore.Data.Certificate.ToString() : Own);
        if (choice is null || IsDisposed || !CanChange)
        {
            return;
        }

        if (choice.Key == Own)
        {
            IElementFilePicker picker = GetAppService<IElementFilePicker>() ?? WpfElementFilePicker.Instance;
            if (picker.PickOpenFile("Choose the certificate", "Certificates (*.pfx, *.p12)|*.pfx;*.p12") is not { } file)
            {
                return;
            }

            _ownCertificate = file; // until Maswadda closes, not in the card
            OnPropertyChanged(nameof(PasswordText));
            await ChangeAsync(d => d with { Https = true });
            return;
        }

        _ownCertificate = null;
        await ChangeAsync(d => d with { Https = true, Certificate = Enum.Parse<TestCertificateKind>(choice.Key) });
    }

    private async Task ChooseNginxAsync()
    {
        if (Runs is not { } runs || PickFolder("Choose the folder with nginx.exe") is not { } folder)
        {
            return;
        }

        string? problem = await runs.SetNginxAsync(folder);
        if (!IsDisposed)
        {
            Notice = problem;
            NeedsNginx = NeedsNginx && problem is not null;
        }
    }

    // ---------------------------------------------------------------- running it

    /// <summary>Starts, again with a fresh copy when it runs.</summary>
    private async Task StartAsync(string? password)
    {
        if (!CanStart || Runs is not { } runs)
        {
            return;
        }

        SetBusy(true);
        try
        {
            Notice = null;
            TestServerElementData data = ElementCore.Data;
            if (await runs.NginxAsync() is not { } nginx)
            {
                NeedsNginx = true;
                return;
            }

            if (data.Https && _ownCertificate is not null && password is null)
            {
                AsksPassword = true;
                return;
            }

            if (IsDisposed || !CanUse || data.Folder is not { } folder)
            {
                return;
            }

            Lines = [];
            _ = runs.StartAsync(Id, new TestServerStart
            {
                Folder = folder,
                Name = ServerName,
                Nginx = nginx,
                Https = data.Https,
                RedirectToHttps = data.RedirectToHttps,
                Certificate = data.Certificate,
                Own = data.Https && _ownCertificate is { } file ? new OwnCertificate(file, password ?? string.Empty) : null,
                FirstPort = 20_000 + ((int)((uint)Id.GetHashCode() % 14_000) * 2) // the same for the card each time, so a bookmark stays right
            });
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async Task StartWithPasswordAsync(PasswordBox? box)
    {
        string password = box?.Password ?? string.Empty;
        box?.Clear();
        AsksPassword = false;
        await StartAsync(password);
    }

    private async Task StopAsync()
    {
        if (Runs is { } runs)
        {
            await runs.EndAsync(Id);
            Notice = null;
        }
    }

    private void Back(PasswordBox? box)
    {
        box?.Clear();
        Notice = null;
        (NeedsNginx, AsksPassword) = (false, false);
    }

    private void Open(string address)
    {
        if (address.Length > 0)
        {
            OpenAddress(address);
        }
    }

    private void SetBusy(bool isBusy)
    {
        _isBusy = isBusy;
        NotifyAll();
    }

    private void OnRunsChanged(Guid card)
    {
        if (card == Id)
        {
            _ = DeliveryBus.RunOnUiAsync(() =>
            {
                if (!IsDisposed)
                {
                    _session = Runs?.Find(Id);
                    NotifyAll();
                    FollowLog();
                }
            });
        }
    }

    // ---------------------------------------------------------------- its log and the card's own request

    /// <summary>Reads the log only while it is shown.</summary>
    private void FollowLog()
    {
        if (ShowsLog && !_isFollowingLog)
        {
            _isFollowingLog = true;
            _ = FollowLogAsync();
        }
    }

    private async Task FollowLogAsync()
    {
        TestServerSession? shown = null;
        long version = -1;
        try
        {
            while (!IsDisposed && ShowsLog && _session is { } session)
            {
                long now = session.Log.Version;
                if (session != shown || now != version)
                {
                    IReadOnlyList<TestServerLogLine> before = session == shown ? Lines : [];
                    long added = now - version;
                    (shown, version) = (session, now);
                    Lines = await Task.Run(() => Merge(before, session.Log.Lines(), added));
                }

                await Task.Delay(LogEvery);
            }
        }
        finally
        {
            _isFollowingLog = false;
        }
    }

    /// <summary>Lines that are still there stay the same objects, so a selection stays.</summary>
    private static IReadOnlyList<TestServerLogLine> Merge(IReadOnlyList<TestServerLogLine> before, IReadOnlyList<string> texts, long added)
    {
        int same = (int)Math.Clamp(texts.Count - added, 0, before.Count);
        var kept = before.Skip(before.Count - same).ToList();
        for (int i = 0; i < same; i++)
        {
            if (kept[i].Text != texts[i])
            {
                return [.. texts.Select(t => new TestServerLogLine(t))];
            }
        }

        return [.. kept, .. texts.Skip(same).Select(t => new TestServerLogLine(t))];
    }

    private void CopyLog(System.Collections.IList? selected)
    {
        IEnumerable<TestServerLogLine> lines = selected is { Count: > 0 } ? Lines.Where(l => selected.Contains(l)) : Lines;
        CopyText(string.Join(Environment.NewLine, lines), "The log");
    }

    /// <summary>
    /// Asks the server as if a real name such as shop.example.com led to it. The request goes only to this PC: the name is just sent
    /// along, and a redirect is shown and not followed.
    /// </summary>
    private async Task SendAsync()
    {
        if (_session is not { Run: { } run } session || GetAppService<IApiRequestPort>() is not { } requests)
        {
            return;
        }

        string text = Request.Trim();
        bool isSecure = run.SecureAddress is not null && !text.StartsWith("http://", StringComparison.OrdinalIgnoreCase);
        string scheme = isSecure ? "https" : "http";
        string rest = text.Contains("://", StringComparison.Ordinal) ? text[(text.IndexOf("://", StringComparison.Ordinal) + 3)..] : text;
        if (rest.Length == 0 || rest[0] == '/')
        {
            rest = $"{ServerName}.localhost{rest}";
        }

        if (!Uri.TryCreate($"{scheme}://{rest}", UriKind.Absolute, out Uri? wanted) || wanted.UserInfo.Length > 0)
        {
            session.Log.Add("Write a host name and a path, like shop.example.com/login");
            return;
        }

        SetBusy(true);
        try
        {
            Uri door = isSecure ? run.SecureAddress! : run.Address;
            session.Log.Add($"> GET {wanted.AbsoluteUri}");
            ApiAnswer answer = await Task.Run(() => requests.SendAsync(new ApiCall
            {
                Method = "GET",
                Address = new UriBuilder(wanted) { Host = "127.0.0.1", Port = door.Port, Fragment = string.Empty }.Uri,
                Headers = [new ApiHeader("Host", wanted.Authority)],
                AcceptLocalCertificate = true,
                FollowsRedirects = false,
                Timeout = TimeSpan.FromSeconds(30)
            }));
            session.Log.Add($"< {answer.Status} {answer.Reason} in {answer.Milliseconds} ms");
            foreach (ApiAnswerHeader header in answer.Headers)
            {
                session.Log.Add($"< {header.Name}: {header.Value}");
            }

            string[] body = (answer.Body ?? string.Empty).Split('\n');
            foreach (string line in body.Take(AnswerLines).Where(l => l.Trim().Length > 0))
            {
                session.Log.Add($"  {line.TrimEnd()}");
            }

            if (body.Length > AnswerLines)
            {
                session.Log.Add($"  … {body.Length - AnswerLines} more lines");
            }
        }
        catch (ApiRequestException ex)
        {
            session.Log.Add($"< {ex.Message}");
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void NotifyAll()
    {
        Notify(nameof(State), nameof(StateText), nameof(ServerName), nameof(FolderText), nameof(HasFolder), nameof(IsStarting), nameof(IsRunning), nameof(ShowsStart), nameof(Address), nameof(Progress),
            nameof(Fault), nameof(ShowsLimits), nameof(SecretsText), nameof(HasLog), nameof(ShowsLog), nameof(EndsWhenDeleted));
        RaiseCanExecute(StartCommand, StopCommand, OpenCommand, CopyAddressCommand, LogCommand, SendCommand, RenameCommand, HttpsCommand, RedirectCommand, CertificateCommand, NginxCommand);
    }

    protected override void ContributeActions(ActionList actions, ElementActionContext context)
    {
        base.ContributeActions(actions, context);
        AddChooseAction(actions);
        if (!IsOwn || !HasFolder)
        {
            return;
        }

        const ActionPlacement Menu = ActionPlacement.ContextMenu;
        TestServerElementData data = ElementCore.Data;
        string? later = IsActive ? "Stop it first" : null;
        if (IsRunning)
        {
            actions.Add("testserver.open", "Open in the Browser", OpenCommand, ActionGroups.Open, 5, Menu, toolTip: Address);
            actions.Add("testserver.again", "Test Again", StartCommand, ActionGroups.Element, 0, Menu, toolTip: "Stops it and starts with a fresh copy");
            actions.Add("testserver.copy", "Copy Address", CopyAddressCommand, ActionGroups.Element, 1, Menu);
        }

        if (HasLog)
        {
            actions.Add("testserver.log", ShowsLog ? "Hide Log" : "Log and Test Request", LogCommand, ActionGroups.Element, 2, Menu);
        }

        actions.Add("testserver.folder", "Choose Another Folder…", ChooseCommand, ActionGroups.Element, 3, Menu, toolTip: later ?? data.Folder);
        actions.Add("testserver.name", "Name in the Address…", RenameCommand, ActionGroups.Element, 4, Menu, toolTip: later ?? $"{ServerName}.localhost");
        actions.Add(new ActionDescriptor("testserver.https", "HTTPS", HttpsCommand) { Group = ActionGroups.Element, Order = 5, Placement = Menu, IsChecked = data.Https, ToolTip = later ?? "With a test certificate that this PC does not trust" });
        if (data.Https)
        {
            actions.Add(new ActionDescriptor("testserver.redirect", "Send HTTP on to HTTPS", RedirectCommand) { Group = ActionGroups.Element, Order = 6, Placement = Menu, IsChecked = data.RedirectToHttps, ToolTip = later });
            actions.Add("testserver.certificate", "Certificate…", CertificateCommand, ActionGroups.Element, 7, Menu, toolTip: later ?? "A valid, expired or wrong one, or your own .pfx file");
        }

        actions.Add("testserver.nginx", "nginx Folder…", NginxCommand, ActionGroups.Element, 8, Menu, toolTip: "The nginx of this PC, for all Test Server cards");
    }
}
