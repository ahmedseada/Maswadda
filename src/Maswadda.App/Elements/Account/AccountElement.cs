using System.Windows;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.Services;
using Maswadda.App.Settings;
using Maswadda.App.ViewModels;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Repositories;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>Account: the user's sign-ins at GitHub, GitLab and Azure DevOps, which Repository cards use.</summary>
public sealed class AccountElementDefinition : ElementDefinition
{
    public override CanvasItemType Type => CanvasItemType.Account;
    public override string DisplayName => "Account";
    public override string? SettingsKey => SettingsCatalog.SetGitHubTokenAction;
    public override IReadOnlyList<string> OtherNames => ["sign in", "login", "github", "gitlab", "azure devops", "microsoft", "cloud", "حساب", "تسجيل الدخول"];
    public override string Description => "Signs in to GitHub, GitLab and Azure DevOps in your browser, for the Repository cards, and shows which accounts are connected";
    public override string BadgeColor => "#475569";
    public override string IconKey => "IconElementAccount";
    public override ElementCategory Category => ElementCategory.Tools;
    public override int SliderOrder => 31;
    public override Size DefaultSize => new(340, 280);
    public override ElementCapabilities Capabilities => ElementCapabilities.Direction;
    public override string? ResourceDictionaryPath => "Elements/Account/AccountElement.xaml";

    protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) => new AccountElementViewModel(this, model, services);
}

/// <summary>The color of a service's dot. Its words always stand beside it.</summary>
public enum AccountDot
{
    Off = 0,
    Waiting = 1,
    On = 2,
    Problem = 3
}

/// <summary>One site on the card.</summary>
/// <param name="canUseBrowser">Maswadda knows how to sign in there. If not, a token is the only way.</param>
public sealed class AccountRow(RepositorySite site, bool canUseBrowser) : ObservableObject
{
    /// <summary>Who signs the user in: Azure DevOps leaves that to Microsoft.</summary>
    private string Signer => Service == RepositoryService.AzureDevOps ? "Microsoft" : RepositoryAddress.NameOf(Service);

    public RepositorySite Site { get; } = site;

    public RepositoryService Service => Site.Service;

    /// <summary>The service, or the user's own server.</summary>
    public string Name { get; } = site.Name;

    public bool CanUseBrowser { get; } = canUseBrowser;

    /// <summary>On its page the user chooses the repositories that Maswadda may use. Only GitHub has this.</summary>
    public bool CanChooseRepositories => IsSignedIn && Service == RepositoryService.GitHub;

    public string SwitchToolTip => $"Another account. {(Service == RepositoryService.AzureDevOps ? Signer : Name)} takes the one your browser is signed in to: change it there first";

    public string SignInToolTip => Service == RepositoryService.AzureDevOps
        ? "Shows a code that you type on Microsoft's page in your browser. For work and school accounts; a personal account needs a token"
        : $"Shows a code that you type on {Name}'s page in your browser";

    public string OpenLabel => $"Open {Signer}";

    /// <summary>The page the code is typed on.</summary>
    public string CodePage { get; internal set; } = string.Empty;

    public string CodeName => $"Code for {Name}";

    public RepositorySignInState State { get; private set; } = new(RepositorySignInStatus.SignedOut);

    public bool HasToken { get; private set; }

    public bool IsLoading { get; private set; } = true;

    public AccountDot Dot => State.Status switch
    {
        RepositorySignInStatus.SignedIn => AccountDot.On,
        RepositorySignInStatus.SignInAgain => AccountDot.Problem,
        RepositorySignInStatus.Starting or RepositorySignInStatus.Waiting => AccountDot.Waiting,
        _ => HasToken ? AccountDot.On : AccountDot.Off
    };

    /// <summary>The account, or how it is connected.</summary>
    public string Text => State.Status switch
    {
        RepositorySignInStatus.SignedIn => State.Account.Length > 0 ? State.Account : "Signed in",
        RepositorySignInStatus.SignInAgain => State.Account.Length > 0 ? $"{State.Account}: sign in again" : "Sign in again",
        RepositorySignInStatus.Starting => $"Asking {Signer} for a code…",
        RepositorySignInStatus.Waiting => $"Waiting for {Signer}…",
        _ => HasToken ? "Connected with a token" : "Not connected"
    };

    public string Code => State.Code;

    public bool IsWaiting => State.Status == RepositorySignInStatus.Waiting;

    public bool IsBusy => State.Status is RepositorySignInStatus.Starting or RepositorySignInStatus.Waiting;

    public bool IsSignedIn => State.Status == RepositorySignInStatus.SignedIn;

    public bool CanSignIn => !IsLoading && State.Status is RepositorySignInStatus.SignedOut or RepositorySignInStatus.SignInAgain && CanUseBrowser;

    public bool CanSignOut => State.Status is RepositorySignInStatus.SignedIn or RepositorySignInStatus.SignInAgain;

    /// <summary>A pasted token is the way in while the browser is not.</summary>
    public bool CanUseToken => !IsLoading && (!CanUseBrowser || State.Status is RepositorySignInStatus.NotSetUp or RepositorySignInStatus.SignedOut);

    public string TokenLabel => HasToken ? "Change token" : "Use a token";

    /// <summary>One quiet line under the row.</summary>
    public string Note => State.Message.Length > 0 ? State.Message
        : CanUseBrowser && !IsLoading && State.Status == RepositorySignInStatus.NotSetUp
            ? $"Browser sign-in is not set up yet: Maswadda has no {(Service == RepositoryService.GitHub ? "GitHub App client ID" : "application ID for it")}. A pasted token works."
        : string.Empty;

    public bool HasNote => Note.Length > 0;

    public bool IsProblem => State.Message.Length > 0;

    internal void Show(RepositorySignInState state, bool hasToken)
    {
        State = state;
        HasToken = hasToken;
        IsLoading = false;
        OnPropertyChanged(string.Empty);
    }
}

/// <summary>
/// The Account card. The sign-ins belong to this PC, so the card stores nothing, every Account card shows the same, and a
/// copied, shared or exported card has nothing to give away.
/// </summary>
public sealed class AccountElementViewModel : CanvasItemViewModel
{
    private readonly IRepositorySignIn[] _signIns;
    private readonly IRepositoryTokenStore? _tokens;
    private readonly ISettingsService? _settings;
    private int _refresh;

    public AccountElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
        _signIns = [.. GetAppService<IEnumerable<IRepositorySignIn>>() ?? []];
        _tokens = GetAppService<IRepositoryTokenStore>();
        _settings = GetAppService<ISettingsService>();
        SignInCommand = new AsyncRelayCommand<AccountRow>(row => SignInOf(row) is { } signIn ? Task.Run(signIn.SignInAsync) : Task.CompletedTask, onError: OnError, allowReentrancy: true);
        CancelCommand = new RelayCommand<AccountRow>(row => SignInOf(row)?.Cancel(), onError: OnError);
        CopyCodeCommand = new RelayCommand<AccountRow>(CopyCode, onError: OnError);
        OpenCodePageCommand = new RelayCommand<AccountRow>(row => Open(SignInOf(row)?.CodeAddress), onError: OnError);
        ChooseRepositoriesCommand = new RelayCommand<AccountRow>(row => Open(SignInOf(row)?.ChooseRepositoriesAddress), onError: OnError);
        SignOutCommand = new AsyncRelayCommand<AccountRow>(SignOutAsync, onError: OnError);
        UseTokenCommand = new RelayCommand<AccountRow>(
            row => GetAppService<SettingsViewModel>()?.OpenAt(SettingsCatalog.SetTokenActionOf(row?.Site ?? RepositoryService.GitHub)), onError: OnError);
        SetGitLabServerCommand = new RelayCommand(() => GetAppService<SettingsViewModel>()?.OpenAt(nameof(AppSettings.GitLabServer)), onError: OnError);
        Rows = NewRows();
        foreach (IRepositorySignIn signIn in _signIns)
        {
            signIn.Changed += OnChanged;
        }

        if (_settings is not null)
        {
            _settings.SettingsChanged += OnSettingsChanged;
        }

        Loading = RefreshAsync();
    }

    /// <summary>GitHub, gitlab.com, the user's own GitLab server when there is one, and Azure DevOps.</summary>
    public IReadOnlyList<AccountRow> Rows { get; private set; }

    public bool IsLoading => Rows.Any(r => r.IsLoading);

    /// <summary>Nothing is connected: the card says what it is for.</summary>
    public bool ShowsHint => !IsLoading && Rows.All(r => r.Dot == AccountDot.Off);

    /// <summary>The last reading of the sign-ins; a test waits for it.</summary>
    public Task Loading { get; private set; }

    public ICommand SignInCommand { get; }

    public ICommand CancelCommand { get; }

    public ICommand CopyCodeCommand { get; }

    /// <summary>Opens the one fixed page where the code is typed.</summary>
    public ICommand OpenCodePageCommand { get; }

    public ICommand ChooseRepositoriesCommand { get; }

    public ICommand SignOutCommand { get; }

    public ICommand UseTokenCommand { get; }

    /// <summary>Opens the setting that holds the user's own GitLab server.</summary>
    public ICommand SetGitLabServerCommand { get; }

    /// <summary>Opens an address in the browser; tests replace it. No address comes from an answer.</summary>
    public Action<string> OpenAddress { get; set; } = Browser.Open;

    public override string? AiContextText => null;

    /// <summary>The sign-ins are not the card's content: "Sign out" removes them.</summary>
    public override bool CanClear => false;

    public override string ToPlainText() => string.Empty;

    protected override void ContributeActions(ActionList actions, ElementActionContext context)
    {
        base.ContributeActions(actions, context);
        int order = 0;
        foreach (AccountRow row in Rows)
        {
            string of = row.Service == RepositoryService.GitHub ? string.Empty : $".{row.Site.Server}";
            if (row.CanSignIn)
            {
                Add($"account.signIn{of}", $"Sign In to {row.Name}…", SignInCommand, row);
            }

            if (row.CanChooseRepositories)
            {
                Add($"account.choose{of}", "Choose Repositories…", ChooseRepositoriesCommand, row);
            }

            if (row.IsSignedIn)
            {
                Add($"account.switch{of}", $"Switch {row.Name} Account…", SignInCommand, row, row.SwitchToolTip);
            }

            if (row.CanSignOut)
            {
                Add($"account.signOut{of}", $"Sign Out of {row.Name}…", SignOutCommand, row);
            }
        }

        if (Rows.Any(r => r.Service == RepositoryService.GitLab))
        {
            Add("account.gitLabServer", Rows.Any(r => r.Site.IsOwnServer) ? "Change Your GitLab Server…" : "Add Your GitLab Server…", SetGitLabServerCommand, null);
        }

        void Add(string id, string label, ICommand command, AccountRow? row, string? toolTip = null) =>
            actions.Add(new ActionDescriptor(id, label, command, row) { Group = ActionGroups.Element, Order = order++, Placement = ActionPlacement.ContextMenu, ToolTip = toolTip });
    }

    protected override void OnDisposing()
    {
        foreach (IRepositorySignIn signIn in _signIns)
        {
            signIn.Changed -= OnChanged; // a sign-in that waits goes on: it belongs to the app, not to this card
        }

        if (_settings is not null)
        {
            _settings.SettingsChanged -= OnSettingsChanged;
        }

        base.OnDisposing();
    }

    private IRepositorySignIn? SignInOf(AccountRow? row) => row is null ? null : _signIns.FirstOrDefault(s => s.Site == row.Site);

    private IReadOnlyList<AccountRow> NewRows() =>
    [
        new(RepositoryService.GitHub, canUseBrowser: true),
        .. _signIns.Select(s => s.Site).OfType<RepositorySite>().Where(s => s.Service == RepositoryService.GitLab).Select(s => new AccountRow(s, canUseBrowser: true)),
        new(RepositoryService.AzureDevOps, canUseBrowser: _signIns.Any(s => s.Site?.Service == RepositoryService.AzureDevOps))
    ];

    private void Open(string? address)
    {
        if (address is not null)
        {
            OpenAddress(address);
        }
    }

    private void CopyCode(AccountRow? row)
    {
        if (row is { Code.Length: > 0 } && GetAppService<IClipboardPort>() is { } clipboard)
        {
            clipboard.SetText(row.Code);
            Notifications.Publish("Copied", $"Paste the code on {(row.Service == RepositoryService.AzureDevOps ? "Microsoft" : row.Name)}'s page.", ToastSeverity.Success, NotificationCategory.Feature);
        }
    }

    private async Task SignOutAsync(AccountRow? row)
    {
        if (row is null || SignInOf(row) is not { } signIn || Tools?.Dialogs is not { } dialogs
            || !await dialogs.ConfirmAsync(
                $"Sign out of {row.Name}?",
                $"The saved sign-in{(row.State.Account.Length > 0 ? $" of {row.State.Account}" : string.Empty)} is removed from this PC. Repository cards then read only what is public, or use the token in Settings.\n\n" + (row.Service == RepositoryService.GitLab
                    ? $"Maswadda asks {row.Name} to end it too. If that does not work, its page opens, where you can revoke it."
                    : $"{(row.Service == RepositoryService.AzureDevOps ? "Microsoft" : row.Name)} still lists Maswadda as allowed until you revoke it there. Its page opens next."),
                "Sign out"))
        {
            return;
        }

        string page = signIn.RevokeAddress;
        if (!await Task.Run(signIn.SignOutAsync))
        {
            Open(page);
        }
    }

    private void OnChanged() => _ = DeliveryBus.RunOnUiAsync(() => { Loading = RefreshAsync(); });

    private void OnSettingsChanged(AppSettings settings) => OnChanged();

    /// <summary>Reads what is saved in the background: decrypting asks Windows.</summary>
    private async Task RefreshAsync()
    {
        int refresh = ++_refresh;
        try
        {
            IReadOnlyList<AccountRow> rows = NewRows();
            if (rows.Select(r => r.Site).SequenceEqual(Rows.Select(r => r.Site)))
            {
                rows = Rows; // the same objects, so that nothing on the card jumps
            }

            bool[] tokens = await Task.Run(async () =>
            {
                await Task.WhenAll(_signIns.Select(s => s.LoadAsync()));
                return rows.Select(r => _tokens?.GetToken(r.Site) is not null).ToArray();
            });
            if (IsDisposed || refresh != _refresh)
            {
                // A newer one is on its way: an older answer must not bring back rows that are gone.
                return;
            }

            for (int i = 0; i < rows.Count; i++)
            {
                IRepositorySignIn? signIn = SignInOf(rows[i]);
                rows[i].CodePage = signIn?.CodeAddress ?? string.Empty;
                rows[i].Show(signIn?.State ?? new RepositorySignInState(rows[i].CanUseBrowser ? RepositorySignInStatus.NotSetUp : RepositorySignInStatus.SignedOut), tokens[i]);
            }

            if (rows != Rows)
            {
                Rows = rows;
                OnPropertyChanged(nameof(Rows));
            }

            OnPropertyChanged(nameof(IsLoading));
            OnPropertyChanged(nameof(ShowsHint));
        }
        catch (Exception ex)
        {
            OnError(ex);
        }
    }

    private void OnError(Exception ex) => Notifications.ReportCrash("Account", ex);
}
