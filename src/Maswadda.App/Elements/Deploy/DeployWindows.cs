using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Input;
using Maswadda.App.AppWindows;
using Maswadda.App.ViewModels;
using Maswadda.Application.Deploy;
using Maswadda.Application.Elements;

namespace Maswadda.App.Elements;

/// <summary>Where a project goes.</summary>
/// <param name="Account">Whom its pool runs as, with the password of the moment; null leaves the pool as it is or as IIS makes one.</param>
/// <param name="Replaces">What is there now and no Deploy card made: the user says yes to it by name first.</param>
/// <param name="Folder">Another folder in IIS; null when the user changed nothing about it.</param>
public sealed record DeployPlace(DeployTarget Target, IisAccount? Account, string? Replaces = null, DeployFolderWish? Folder = null);

/// <summary>What the small IIS window was filled in with.</summary>
public sealed record DeployForm(string Name, string Pool, IReadOnlyList<IisBinding> Bindings, IisAccount? Account);

/// <summary>The windows of the Deploy card. Tests put their own answers in place of them.</summary>
public interface IDeployWindows
{
    /// <summary>Null when the user cancels.</summary>
    Task<DeployPlace?> AskPlaceAsync(DeployPlaceViewModel question);

    /// <summary>Null when the user cancels.</summary>
    Task<DeployForm?> AskFormAsync(DeployFormViewModel question);
}

public sealed class DeployWindows : IDeployWindows
{
    public Task<DeployPlace?> AskPlaceAsync(DeployPlaceViewModel question) => AskAsync(new DeployPlaceWindow(question), () => question.Answer);

    public Task<DeployForm?> AskFormAsync(DeployFormViewModel question) => AskAsync(new DeployFormWindow(question), () => question.Answer);

    private static Task<T?> AskAsync<T>(Window window, Func<T?> result)
        where T : class
    {
        var closed = new TaskCompletionSource<T?>();
        if (AppWindowsHost.Front() is { IsVisible: true } owner)
        {
            window.Owner = owner;
        }

        window.Closed += (_, _) => closed.TrySetResult(result());
        window.Show();
        window.Activate();
        return closed.Task;
    }
}

/// <summary>One kind of account a pool can run as.</summary>
public sealed record DeployIdentityChoice(IisIdentity Identity, string Label)
{
    public static IReadOnlyList<DeployIdentityChoice> All { get; } =
    [
        new(IisIdentity.ApplicationPool, "The pool's own account"),
        new(IisIdentity.ServiceAccount, "A service account"),
        new(IisIdentity.NetworkService, "Network Service"),
        new(IisIdentity.LocalService, "Local Service"),
        new(IisIdentity.LocalSystem, "Local System (may do everything)")
    ];

    public static string LabelOf(IisIdentity identity) => All.First(c => c.Identity == identity).Label;

    public override string ToString() => Label;
}

/// <summary>The account in both windows. A password is never in it: the window reads its box once, and empties it.</summary>
public sealed partial class DeployAccountViewModel : ObservableObject
{
    private DeployIdentityChoice _choice;
    private string _userName;

    /// <param name="asksPassword">False when the account is only remembered.</param>
    public DeployAccountViewModel(IisIdentity identity = IisIdentity.ApplicationPool, string userName = "", bool asksPassword = true)
    {
        AsksPassword = asksPassword;
        _choice = Choices.First(c => c.Identity == identity);
        _userName = userName;
    }

    public IReadOnlyList<DeployIdentityChoice> Choices => DeployIdentityChoice.All;

    public DeployIdentityChoice Choice
    {
        get => _choice;
        set
        {
            if (value is not null && SetProperty(ref _choice, value))
            {
                OnPropertyChanged(nameof(NeedsName));
                OnPropertyChanged(nameof(CanCheck));
                InputChanged();
            }
        }
    }

    public bool AsksPassword { get; }

    public bool NeedsName => Choice.Identity == IisIdentity.ServiceAccount;

    public string UserName
    {
        get => _userName;
        set => SetProperty(ref _userName, value ?? string.Empty, InputChanged);
    }

    /// <summary>Why the account can't be used so; null when it can.</summary>
    internal string? Problem(bool hasPassword) =>
        !NeedsName ? null
        : UserName.Trim().Length == 0 ? "Type the name of the service account, for example CORP\\svc-shop."
        : !hasPassword && !UserName.Trim().EndsWith('$') ? "Type the password of the service account. The card never keeps it."
        : null;

    internal IisAccount With(string password) =>
        NeedsName ? new IisAccount(IisIdentity.ServiceAccount, UserName.Trim(), UserName.Trim().EndsWith('$') ? string.Empty : password) : new IisAccount(Choice.Identity);
}

public enum DeployPlaceKind
{
    OwnSite,
    DefaultSite,
    OtherSite
}

/// <summary>A website that an app can go into, or a new one of its own.</summary>
public sealed record DeployWhere(string Name, string Address, bool IsOwn = false);

/// <summary>Before the first deploy on a computer: where an app goes, in which pool, and as whom.</summary>
public sealed class DeployPlaceViewModel : ObservableObject
{
    private IisPicture _picture;
    private readonly DeployTarget? _now;
    private readonly bool _isThere;
    private readonly IReadOnlyList<InstalledProject> _others;
    private DeployPlaceKind _kind;
    private string _siteName;
    private string _port;
    private string _hostName;
    private string _path;
    private string? _otherSite;
    private string _pool;
    private string? _problem;

    /// <param name="now">Where it is, or where the card remembers it was on another computer.</param>
    /// <param name="account">What the card remembers of that pool.</param>
    /// <param name="isThere">It is deployed at <paramref name="now"/> on this computer.</param>
    /// <param name="others">The other projects that Deploy cards put on this computer.</param>
    /// <param name="isChoice">The card only remembers the answer; nothing is deployed, so nothing needs a password yet.</param>
    public DeployPlaceViewModel(string project, IisPicture picture, DeployTarget? now, DeployPoolAccount? account, bool isThere, IReadOnlyList<InstalledProject>? others = null, bool isChoice = false)
    {
        ArgumentNullException.ThrowIfNull(picture);
        (Project, _picture, _now, _isThere, _others, IsChoice) = (project, picture, now, isThere, others ?? [], isChoice);
        OtherSites = [.. picture.Sites.Where(s => !IisPlaces.Same(s.Name, IisPlaces.DefaultSite)).Select(s => s.Name)];
        HasDefaultSite = picture.Sites.Any(s => IisPlaces.Same(s.Name, IisPlaces.DefaultSite));
        string own = IisPlaces.NameFrom(project);
        Places = PlacesOf(picture);
        Pools = [now?.Pool ?? own, .. picture.Pools.Select(p => p.Name).Where(n => !IisPlaces.Same(n, now?.Pool ?? own))];
        _pool = Pools[0];
        _siteName = own;
        _port = $"{IisPlaces.FreePort(picture)}";
        _hostName = string.Empty;
        _path = IisPlaces.PathFrom(project);
        _otherSite = OtherSites.FirstOrDefault();
        if (now is not null)
        {
            if (now.Path == "/" && (!isThere || _picture.Sites.FirstOrDefault(s => IisPlaces.Same(s.Name, now.Site)) is null or { Ours: true }))
            {
                (_siteName, _port, _hostName) = (now.Site, now.Port > 0 ? $"{now.Port}" : _port, now.HostName);
            }
            else if (IisPlaces.Same(now.Site, IisPlaces.DefaultSite))
            {
                (_kind, _path) = (DeployPlaceKind.DefaultSite, now.Path);
            }
            else if (OtherSites.FirstOrDefault(s => IisPlaces.Same(s, now.Site)) is { } site)
            {
                (_kind, _path, _otherSite) = (DeployPlaceKind.OtherSite, now.Path, site);
            }
            else
            {
                (_kind, _path) = (HasDefaultSite ? DeployPlaceKind.DefaultSite : DeployPlaceKind.OwnSite, now.Path); // its website is not on this computer
            }
        }

        if (!isThere && FindOther() is not null)
        {
            _problem = FindProblem(); // the user sees at once what is at the place
        }

        Account = new DeployAccountViewModel(account?.Identity ?? IisIdentity.ApplicationPool, account?.UserName ?? string.Empty, !isChoice);
        Account.PropertyChanged += (_, _) => Problem = null;
    }

    /// <summary>Begins with the place that the user pointed at. It keeps its path.</summary>
    internal void Suggest(DeployWish wish)
    {
        if (wish.Site is null || IisPlaces.Same(wish.Site, IisPlaces.DefaultSite))
        {
            _kind = wish.Site is null ? DeployPlaceKind.OwnSite : DeployPlaceKind.DefaultSite;
        }
        else if (OtherSites.FirstOrDefault(s => IisPlaces.Same(s, wish.Site)) is { } site)
        {
            (_kind, _otherSite) = (DeployPlaceKind.OtherSite, site);
        }

        _pool = Pools.FirstOrDefault(p => IisPlaces.Same(p, wish.Pool)) ?? _pool;
        _problem = FindOther() is null ? null : FindProblem();
    }

    public string Project { get; }

    /// <summary>See the constructor.</summary>
    public bool IsChoice { get; }

    /// <summary>IIS has this version already, and gets it once more.</summary>
    public bool IsAgain { get; private set; }

    /// <summary>The card has no files of the live version, so its newest one goes to the new place.</summary>
    public bool IsNewer { get; init; }

    public string Title => $"{(IsChoice ? "Place of" : IsAgain || !_isThere ? "Deploy" : "Move")} {Project}{(IsAgain ? " again" : string.Empty)}";

    public string OkText => IsChoice ? "Save" : IsAgain ? "Deploy again" : _isThere ? "Move" : "Deploy";

    /// <summary>What it does to what is there now.</summary>
    public string MoveText => IsChoice ? "Nothing is deployed now. The password of a service account is asked at the deploy."
        : IsAgain ? "IIS has this version already. Its files go into a clean folder, and what runs now is deleted once they work. The backup stays, unless you choose another place."
        : _isThere ? $"It leaves its old place in IIS once it is at the new one, and the backup there goes.{(IsNewer ? " The card has no files of the live version, so its newest publish goes there." : string.Empty)} Only another pool copies no files."
        : string.Empty;

    /// <summary>What deploying it again cleans away; empty when nothing is lost.</summary>
    public string LostText { get; private set; } = string.Empty;

    /// <summary>Null when it reads none.</summary>
    public ICommand? VariablesCommand { get; private set; }

    /// <summary>Changes whom the pool runs as.</summary>
    public ICommand? AccountCommand { get; private set; }

    public bool CanChangeAccount => AccountCommand is not null && !IsNewPool;

    /// <summary>Asks about a version that IIS has already.</summary>
    /// <param name="lost">What it cleans away; empty for nothing.</param>
    public void ShowAgain(string lost, ICommand? variables, ICommand account) => (IsAgain, LostText, VariablesCommand, AccountCommand) = (true, lost, variables, account);

    /// <summary>IIS was changed from the window.</summary>
    internal void Take(IisPicture picture)
    {
        _picture = picture;
        Places = PlacesOf(picture);
        OnPropertyChanged(string.Empty);
    }

    /// <summary>One of its own first, then every website of the computer.</summary>
    public IReadOnlyList<DeployWhere> Places { get; private set; }

    public DeployWhere? Where
    {
        get => Places.FirstOrDefault(p => p.IsOwn ? IsOwnSite : !IsOwnSite && IisPlaces.Same(p.Name, SiteText));
        set
        {
            if (value is null || value == Where)
            {
                return;
            }

            if (value.IsOwn || IisPlaces.Same(value.Name, IisPlaces.DefaultSite))
            {
                _kind = value.IsOwn ? DeployPlaceKind.OwnSite : DeployPlaceKind.DefaultSite;
            }
            else
            {
                (_kind, _otherSite) = (DeployPlaceKind.OtherSite, value.Name);
            }

            Changed();
        }
    }

    /// <summary>What stands before the path in the address.</summary>
    public string Before => SiteNow is { } site ? IisPlaces.AddressOf(site.Bindings, string.Empty) : string.Empty;

    private static DeployWhere[] PlacesOf(IisPicture picture) =>
        [new("A website of its own", "new", IsOwn: true), .. picture.Sites.Select(s => new DeployWhere(s.Name, IisPlaces.AddressOf(s.Bindings, string.Empty) is var address && address.StartsWith("http://", StringComparison.Ordinal) ? address[7..] : address))];

    public IReadOnlyList<string> OtherSites { get; }

    public bool HasDefaultSite { get; }

    public bool HasOtherSites => OtherSites.Count > 0;

    public bool IsOwnSite
    {
        get => _kind == DeployPlaceKind.OwnSite;
        set => Take(value, DeployPlaceKind.OwnSite);
    }

    public bool IsDefaultSite
    {
        get => _kind == DeployPlaceKind.DefaultSite;
        set => Take(value, DeployPlaceKind.DefaultSite);
    }

    public bool IsOtherSite
    {
        get => _kind == DeployPlaceKind.OtherSite;
        set => Take(value, DeployPlaceKind.OtherSite);
    }

    public bool HasPath => !IsOwnSite;

    public string SiteName
    {
        get => _siteName;
        set => Set(ref _siteName, value);
    }

    public string Port
    {
        get => _port;
        set => Set(ref _port, value);
    }

    public string HostName
    {
        get => _hostName;
        set => Set(ref _hostName, value);
    }

    /// <summary>"/shop", or "/shop/api" for a project in the group shop.</summary>
    public string Path
    {
        get => _path;
        set => Set(ref _path, value);
    }

    public string? OtherSite
    {
        get => _otherSite;
        set => Set(ref _otherSite!, value!);
    }

    /// <summary>The project's own one first; a pool that is there already can be shared.</summary>
    public IReadOnlyList<string> Pools { get; }

    /// <summary>One of <see cref="Pools"/>, or a new name.</summary>
    public string Pool
    {
        get => _pool;
        set
        {
            Set(ref _pool, value);
            OnPropertyChanged(nameof(IsNewPool));
            OnPropertyChanged(nameof(CanChangeAccount));
            OnPropertyChanged(nameof(PoolText));
        }
    }

    public bool IsNewPool => PoolNow is null;

    /// <summary>What is known of a pool that is there: its account is changed in the IIS view, because others can use it too.</summary>
    public string PoolText => PoolNow is not { } pool ? string.Empty
        : $"Runs as {DeployFormViewModel.AccountText(pool).ToLowerInvariantFirst()}{(pool.Uses.Count > 0 ? $", shared with {string.Join(", ", pool.Uses.Take(3))}{(pool.Uses.Count > 3 ? "…" : string.Empty)}" : string.Empty)}.{(AccountCommand is null ? " Change its account in the IIS view." : string.Empty)}";

    public DeployAccountViewModel Account { get; }

    /// <summary>What a browser on this computer opens then.</summary>
    public string Address => IsOwnSite
        ? IisPlaces.PortFrom(Port) is { } port && IisPlaces.IsHostName(HostName) ? IisPlaces.AddressOf([new IisBinding("http", "*", port, HostName.Trim())], string.Empty) : string.Empty
        : SiteNow is { } site ? IisPlaces.AddressOf(site.Bindings, IisPlaces.CleanPath(Path)) : string.Empty;

    public string? Problem
    {
        get => _problem;
        private set => SetProperty(ref _problem, value);
    }

    public DeployPlace? Answer { get; private set; }

    /// <summary>What no Deploy card made and stands at the chosen place now.</summary>
    public string? Replaces => !IsOwnSite && !IsWhereItIs && SiteNow is { } site && site.Applications.FirstOrDefault(a => IisPlaces.Same(a.Path, IisPlaces.CleanPath(Path))) is { Ours: false } other
        ? site.Name + (other.Path == "/" ? string.Empty : other.Path) : null;

    public string ReplacesText => Replaces is { } other ? $"“{other}” is there now, and no Deploy card made it. It would stop answering. Removing {Project} from IIS puts it back." : string.Empty;

    private bool IsWhereItIs => _isThere && IisPlaces.Same(_now?.Site, SiteText) && IisPlaces.Same(_now?.Path, IisPlaces.CleanPath(Path));

    private string SiteText => IsOwnSite ? SiteName.Trim() : IsDefaultSite ? IisPlaces.DefaultSite : OtherSite ?? string.Empty;

    private IisSite? SiteNow => _picture.Sites.FirstOrDefault(s => IisPlaces.Same(s.Name, SiteText));

    private IisPool? PoolNow => _picture.Pools.FirstOrDefault(p => IisPlaces.Same(p.Name, Pool.Trim()));

    /// <summary>Takes the choices when they can be used. False says why in <see cref="Problem"/>.</summary>
    public bool Accept(string password)
    {
        ArgumentNullException.ThrowIfNull(password);
        Problem = FindProblem() ?? (Folder?.Problem is null ? null : "Choose another folder, or the usual one.") ?? IisPlaces.ProblemOfName(Pool, "The application pool") ?? (IsNewPool ? Account.Problem(password.Length > 0 || IsChoice) : null);
        if (Problem is not null)
        {
            return false;
        }

        Answer = new DeployPlace(Chosen, IsNewPool ? Account.With(password) : null, Replaces, Folder?.Wish);
        return true;
    }

    /// <summary>The folder that IIS runs it from.</summary>
    public DeployIisFolderBox? Folder { get; set; }

    /// <summary>The place that is chosen now; null while it is none.</summary>
    internal DeployTarget? Target => FindProblem() is null ? Chosen : null;

    private DeployTarget Chosen
    {
        get
        {
            IisBinding? first = SiteNow?.Bindings.Count > 0 ? SiteNow.Bindings[0] : null;
            return IsOwnSite
                ? new DeployTarget(SiteText, "/", IisPlaces.PortFrom(Port) ?? 0, HostName.Trim(), Pool.Trim())
                : new DeployTarget(SiteText, IisPlaces.CleanPath(Path), first?.Port ?? 0, first?.HostName ?? string.Empty, Pool.Trim());
        }
    }

    private string? FindProblem()
    {
        if (IsOwnSite)
        {
            // Its own website from before can be there already: then it goes on in it.
            string? except = _isThere && _now is { Path: "/" } ? _now.Site : null;
            return IisPlaces.ProblemOfName(SiteName, "The website")
                ?? (IisPlaces.PortFrom(Port) is not { } port ? "A port is a number from 1 to 65535."
                : !IisPlaces.IsHostName(HostName) ? "A host name looks like shop.example.com."
                : FindOther() is { } taken ? $"“{taken.Name}” of another app is already at this place. Choose another name for the website."
                : SiteNow is { } same && !IisPlaces.Same(same.Name, except) ? $"There is a website “{same.Name}” already. Choose another name, or a path under it."
                : IisPlaces.SiteAt(_picture, port, HostName, except) is { } there ? $"“{there.Name}” already answers there. Choose another port or host name."
                : null);
        }

        if (SiteNow is not { } site)
        {
            return "Choose a website.";
        }

        string path = IisPlaces.CleanPath(Path);
        return (path == "/" && Path.Trim().Length > 0 ? null : IisPlaces.ProblemOfPath(path))
            ?? (FindOther() is { } other ? $"“{other.Name}” is already at this place. Choose another path." : null);
    }

    /// <summary>The project of a Deploy card that is at the chosen place.</summary>
    private InstalledProject? FindOther() =>
        _others.FirstOrDefault(o => IisPlaces.Same(o.Target.Site, SiteText) && IisPlaces.Same(o.Target.Path, IsOwnSite ? "/" : IisPlaces.CleanPath(Path)));

    private void Take(bool isChosen, DeployPlaceKind kind)
    {
        if (isChosen && _kind != kind)
        {
            _kind = kind;
            Changed();
        }
    }

    private void Set(ref string field, string? value)
    {
        if (field != value)
        {
            field = value ?? string.Empty;
            Changed();
        }
    }

    private void Changed()
    {
        Problem = null;
        OnPropertyChanged(string.Empty);
        _ = Folder?.LookAsync(MomentAfter);
    }

    /// <summary>In milliseconds: another place has another usual folder.</summary>
    private const int MomentAfter = 350;
}

public enum DeployFormKind
{
    Site,
    Pool,
    Account,
    Bindings
}

/// <summary>The one small window of the IIS view; which of its fields show depends on <see cref="Kind"/>.</summary>
public sealed class DeployFormViewModel : ObservableObject
{
    private readonly IisPicture _picture;
    private readonly IisSite? _site;
    private string _name;
    private string _port;
    private string _hostName = string.Empty;
    private string _pool;
    private string _bindings;
    private string? _problem;

    public DeployFormViewModel(DeployFormKind kind, IisPicture picture, IisSite? site = null, IisPool? pool = null)
    {
        ArgumentNullException.ThrowIfNull(picture);
        (Kind, _picture, _site) = (kind, picture, site);
        _name = site?.Name ?? pool?.Name ?? string.Empty;
        _port = $"{IisPlaces.FreePort(picture)}";
        Pools = [.. picture.Pools.Select(p => p.Name)];
        _pool = string.Empty;
        _bindings = IisPlaces.BindingsText(site?.Bindings ?? []);
        Account = new DeployAccountViewModel(pool?.Identity ?? IisIdentity.ApplicationPool, pool?.UserName ?? string.Empty);
        Account.PropertyChanged += (_, _) => Problem = null;
    }

    public DeployFormKind Kind { get; }

    public string Title => Kind switch
    {
        DeployFormKind.Site => "New website",
        DeployFormKind.Pool => "New application pool",
        DeployFormKind.Account => $"Account of {Name}",
        _ => $"Addresses of {Name}"
    };

    public string OkText => Kind is DeployFormKind.Site or DeployFormKind.Pool ? "Create" : "Change";

    public bool HasName => Kind is DeployFormKind.Site or DeployFormKind.Pool;

    public bool HasAddress => Kind == DeployFormKind.Site;

    public bool HasAccount => Kind is DeployFormKind.Pool or DeployFormKind.Account;

    public bool HasBindings => Kind == DeployFormKind.Bindings;

    public string Name
    {
        get => _name;
        set => Set(ref _name, value);
    }

    public string Port
    {
        get => _port;
        set => Set(ref _port, value);
    }

    public string HostName
    {
        get => _hostName;
        set => Set(ref _hostName, value);
    }

    public IReadOnlyList<string> Pools { get; }

    /// <summary>Empty for a new one with the website's name.</summary>
    public string Pool
    {
        get => _pool;
        set => Set(ref _pool, value);
    }

    /// <summary>One per line: a port, or a name and a port.</summary>
    public string Bindings
    {
        get => _bindings;
        set => Set(ref _bindings, value);
    }

    public string BindingsHint
    {
        get
        {
            int others = _site?.Bindings.Count(b => b.Protocol != "http") ?? 0;
            return "One per line: a port such as 8080, or a name and a port such as shop.example.com:80." + (others == 0 ? string.Empty : $" {others} with a certificate or another protocol stay as they are.");
        }
    }

    public DeployAccountViewModel Account { get; }

    public string? Problem
    {
        get => _problem;
        private set => SetProperty(ref _problem, value);
    }

    public DeployForm? Answer { get; private set; }

    /// <summary>"The pool's own account", or the name of a service account.</summary>
    public static string AccountText(IisPool pool)
    {
        ArgumentNullException.ThrowIfNull(pool);
        return pool.Identity == IisIdentity.ServiceAccount ? pool.UserName : DeployIdentityChoice.LabelOf(pool.Identity);
    }

    public bool Accept(string password)
    {
        ArgumentNullException.ThrowIfNull(password);
        IReadOnlyList<IisBinding> bindings = [];
        string name = Name.Trim();
        string pool = Pool.Trim().Length == 0 ? IisPlaces.NameFrom(name) : Pool.Trim();
        string? problem = null;
        switch (Kind)
        {
            case DeployFormKind.Site:
                int port = IisPlaces.PortFrom(Port) ?? 0;
                bindings = [new IisBinding("http", "*", port, HostName.Trim())];
                problem = IisPlaces.ProblemOfName(name, "The website")
                    ?? (_picture.Sites.Any(s => IisPlaces.Same(s.Name, name)) ? $"There is a website “{name}” already."
                    : port == 0 ? "A port is a number from 1 to 65535."
                    : !IisPlaces.IsHostName(HostName) ? "A host name looks like shop.example.com."
                    : IisPlaces.SiteAt(_picture, port, HostName) is { } other ? $"“{other.Name}” already answers there. Choose another port or host name."
                    : IisPlaces.ProblemOfName(pool, "The application pool"));
                break;
            case DeployFormKind.Pool:
                problem = IisPlaces.ProblemOfName(name, "The application pool")
                    ?? (_picture.Pools.Any(p => IisPlaces.Same(p.Name, name)) ? $"There is an application pool “{name}” already." : Account.Problem(password.Length > 0));
                break;
            case DeployFormKind.Account:
                problem = Account.Problem(password.Length > 0);
                break;
            default:
                bindings = IisPlaces.BindingsFrom(Bindings, _site?.Bindings ?? [], out problem) ?? [];
                problem ??= bindings.Where(b => b.Protocol == "http").Select(b => (Binding: b, Other: IisPlaces.SiteAt(_picture, b.Port, b.HostName, name))).FirstOrDefault(b => b.Other is not null) is { Other: { } taken } at
                    ? $"“{taken.Name}” already answers at {(at.Binding.HostName.Length > 0 ? at.Binding.HostName : "port")} {at.Binding.Port}." : null;
                break;
        }

        Problem = problem;
        if (problem is not null)
        {
            return false;
        }

        Answer = new DeployForm(name, pool, bindings, HasAccount ? Account.With(password) : null);
        return true;
    }

    private void Set(ref string field, string? value)
    {
        if (field != value)
        {
            field = value ?? string.Empty;
            Problem = null;
            OnPropertyChanged(string.Empty);
        }
    }
}

internal static partial class DeployTexts
{
    /// <summary>The first web address in a message, for example Microsoft's page of something that is missing.</summary>
    public static string? AddressIn(string? text) => text is not null && Address().Match(text) is { Success: true } found && Uri.TryCreate(found.Value, UriKind.Absolute, out _) ? found.Value : null;

    /// <summary>An address without what is the same everywhere. A long one loses its middle, because its end tells the projects apart.</summary>
    public static string ShortAddress(string address, int most = 30)
    {
        const string Http = "http://", Here = "localhost";
        string text = address.StartsWith(Http, StringComparison.OrdinalIgnoreCase) ? address[Http.Length..] : address;
        if (text.StartsWith(Here, StringComparison.OrdinalIgnoreCase) && text.Contains('/', StringComparison.Ordinal) && text[Here.Length] is '/' or ':')
        {
            text = text[Here.Length..];
        }

        int start = (most - 1) / 3;
        return text.Length <= most ? text : $"{text[..start]}…{text[^(most - 1 - start)..]}";
    }

    /// <summary>What a deploy of the same version replaces. Files that the app wrote itself stay.</summary>
    /// <param name="project">To name it among several.</param>
    public static string Lost(ChangedFiles changed, string? project = null)
    {
        string where = project is null ? "there" : $"in {project}";
        return !changed.IsKnown ? $"Files that somebody changed or added {where} since the deploy will be deleted."
            : changed.Count == 0 ? string.Empty
            : $"{(changed.Count == 1 ? "1 published file was" : $"{changed.Count} published files were")} changed {where} since the deploy and will be as published again: {string.Join(", ", changed.Some)}{(changed.Count > changed.Some.Count ? "…" : string.Empty)}";
    }

    /// <summary>A day as people say it: "Today, 15:10", "20 Dec", or with its year when that is another one.</summary>
    /// <param name="withTime">Two versions of the same day are told apart.</param>
    public static string Day(DateTimeOffset at, bool withTime = false)
    {
        DateTime there = at.ToLocalTime().DateTime, now = DateTime.Now;
        return there.Date == now.Date ? $"Today, {there.ToString("HH:mm", CultureInfo.CurrentCulture)}"
            : there.ToString($"d MMM{(there.Year == now.Year ? string.Empty : " yyyy")}{(withTime ? ", HH:mm" : string.Empty)}", CultureInfo.CurrentCulture);
    }

    public static string? LinkText(string? address) => address is null ? null : $"Open {new Uri(address).Host}";

    [GeneratedRegex(@"https://[^\s""“”<>]*[^\s""“”<>.,;:!?)]")]
    private static partial Regex Address();

    /// <summary>A label inside a sentence; a name such as CORP\svc keeps its letters.</summary>
    public static string ToLowerInvariantFirst(this string text) => text.StartsWith("The ", StringComparison.Ordinal) ? $"t{text[1..]}" : text;
}
