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

/// <summary>Account: the user's sign-ins at GitHub and Azure DevOps, which Repository cards use.</summary>
public sealed class AccountElementDefinition : ElementDefinition
{
    public override CanvasItemType Type => CanvasItemType.Account;
    public override string DisplayName => "Account";
    public override string? SettingsKey => SettingsCatalog.SetGitHubTokenAction;
    public override IReadOnlyList<string> OtherNames => ["sign in", "login", "github", "azure devops", "cloud", "حساب", "تسجيل الدخول"];
    public override string Description => "Signs in to GitHub in your browser, for the Repository cards, and shows which accounts are connected";
    public override string BadgeColor => "#475569";
    public override string IconKey => "IconElementAccount";
    public override ElementCategory Category => ElementCategory.Tools;
    public override int SliderOrder => 31;
    public override Size DefaultSize => new(340, 200);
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

/// <summary>One service on the card.</summary>
public sealed class AccountRow(RepositoryService service) : ObservableObject
{
    public RepositoryService Service { get; } = service;

    public string Name { get; } = RepositoryAddress.NameOf(service);

    public bool IsGitHub => Service == RepositoryService.GitHub;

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
        RepositorySignInStatus.Starting => "Asking GitHub for a code…",
        RepositorySignInStatus.Waiting => "Waiting for GitHub…",
        _ => HasToken ? "Connected with a token" : "Not connected"
    };

    public string Code => State.Code;

    public bool IsWaiting => State.Status == RepositorySignInStatus.Waiting;

    public bool IsBusy => State.Status is RepositorySignInStatus.Starting or RepositorySignInStatus.Waiting;

    public bool IsSignedIn => State.Status == RepositorySignInStatus.SignedIn;

    public bool CanSignIn => !IsLoading && State.Status is RepositorySignInStatus.SignedOut or RepositorySignInStatus.SignInAgain && IsGitHub;

    public bool CanSignOut => State.Status is RepositorySignInStatus.SignedIn or RepositorySignInStatus.SignInAgain;

    /// <summary>A pasted token is the way in while the browser is not, and always for Azure DevOps.</summary>
    public bool CanUseToken => !IsLoading && (!IsGitHub || State.Status is RepositorySignInStatus.NotSetUp or RepositorySignInStatus.SignedOut);

    public string TokenLabel => HasToken ? "Change token" : "Use a token";

    /// <summary>One quiet line under the row.</summary>
    public string Note => State.Message.Length > 0 ? State.Message
        : IsGitHub && !IsLoading && State.Status == RepositorySignInStatus.NotSetUp ? "Browser sign-in is not set up yet: Maswadda has no GitHub App client ID. A pasted token works."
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
            row => GetAppService<SettingsViewModel>()?.OpenAt(row?.Service == RepositoryService.AzureDevOps ? SettingsCatalog.SetAzureDevOpsTokenAction : SettingsCatalog.SetGitHubTokenAction), onError: OnError);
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

    /// <summary>GitHub and Azure DevOps. GitLab comes when Maswadda can sign in there.</summary>
    public IReadOnlyList<AccountRow> Rows { get; } = [new(RepositoryService.GitHub), new(RepositoryService.AzureDevOps)];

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

    /// <summary>Opens an address in the browser; tests replace it. No address comes from an answer.</summary>
    public Action<string> OpenAddress { get; set; } = Browser.Open;

    public override string? AiContextText => null;

    /// <summary>The sign-ins are not the card's content: "Sign out" removes them.</summary>
    public override bool CanClear => false;

    public override string ToPlainText() => string.Empty;

    protected override void ContributeActions(ActionList actions, ElementActionContext context)
    {
        base.ContributeActions(actions, context);
        AccountRow gitHub = Rows[0];
        if (gitHub.CanSignIn)
        {
            actions.Add(new ActionDescriptor("account.signIn", "Sign In to GitHub…", SignInCommand, gitHub) { Group = ActionGroups.Element, Order = 0, Placement = ActionPlacement.ContextMenu });
        }

        if (gitHub.IsSignedIn)
        {
            actions.Add(new ActionDescriptor("account.choose", "Choose Repositories…", ChooseRepositoriesCommand, gitHub) { Group = ActionGroups.Element, Order = 1, Placement = ActionPlacement.ContextMenu });
            actions.Add(new ActionDescriptor("account.switch", "Switch Account…", SignInCommand, gitHub)
            {
                Group = ActionGroups.Element, Order = 2, Placement = ActionPlacement.ContextMenu, ToolTip = "GitHub takes the account that your browser is signed in to: change it there first"
            });
        }

        if (gitHub.CanSignOut)
        {
            actions.Add(new ActionDescriptor("account.signOut", "Sign Out of GitHub…", SignOutCommand, gitHub) { Group = ActionGroups.Element, Order = 3, Placement = ActionPlacement.ContextMenu });
        }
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

    private IRepositorySignIn? SignInOf(AccountRow? row) => row is null ? null : _signIns.FirstOrDefault(s => s.Service == row.Service);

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
            Notifications.Publish("Copied", "Paste the code on GitHub's page.", ToastSeverity.Success, NotificationCategory.Feature);
        }
    }

    private async Task SignOutAsync(AccountRow? row)
    {
        if (row is null || SignInOf(row) is not { } signIn || Tools?.Dialogs is not { } dialogs
            || !await dialogs.ConfirmAsync(
                $"Sign out of {row.Name}?",
                $"The saved sign-in{(row.State.Account.Length > 0 ? $" of {row.State.Account}" : string.Empty)} is removed from this PC. Repository cards then read only what is public, or use the token in Settings.\n\n{row.Name} still lists Maswadda as allowed until you revoke it there. Its page opens next.",
                "Sign out"))
        {
            return;
        }

        await Task.Run(signIn.SignOutAsync);
        Open(signIn.RevokeAddress);
    }

    private void OnChanged() => _ = DeliveryBus.RunOnUiAsync(() => { Loading = RefreshAsync(); });

    private void OnSettingsChanged(AppSettings settings) => OnChanged();

    /// <summary>Reads what is saved in the background: decrypting asks Windows.</summary>
    private async Task RefreshAsync()
    {
        try
        {
            bool[] tokens = await Task.Run(async () =>
            {
                await Task.WhenAll(_signIns.Select(s => s.LoadAsync()));
                return Rows.Select(r => _tokens?.GetToken(r.Service) is not null).ToArray();
            });
            if (IsDisposed)
            {
                return;
            }

            for (int i = 0; i < Rows.Count; i++)
            {
                Rows[i].Show(SignInOf(Rows[i])?.State ?? new RepositorySignInState(Rows[i].IsGitHub ? RepositorySignInStatus.NotSetUp : RepositorySignInStatus.SignedOut), tokens[i]);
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
