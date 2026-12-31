using System.Globalization;
using System.Windows.Input;
using Maswadda.App.ViewModels;
using Maswadda.Application.Deploy;

namespace Maswadda.App.Elements;

/// <summary>What is managed under a line while it is open.</summary>
public abstract class DeployIisDetails : ObservableObject
{
    /// <summary>More of them would hide the list below.</summary>
    protected const int MostApplications = 50;

    /// <summary>What IIS says has changed.</summary>
    internal abstract void Update();

    internal virtual void Leave()
    {
    }
}

/// <summary>An application in the details of a pool or website.</summary>
/// <param name="GoCommand">Shows it in the list.</param>
/// <param name="PoolCommand">Lets it run in another pool.</param>
public sealed record DeployIisLink(string Name, string Pool, string Problem, ICommand GoCommand, ICommand PoolCommand)
{
    public bool HasProblem => Problem.Length > 0;
}

/// <summary>A pool: its account, what people change of it, and what runs in it.</summary>
public sealed class DeployPoolDetails : DeployIisDetails
{
    private readonly DeployIisView _view;
    private readonly DeployIisRow _row;
    private readonly CancellationTokenSource _stop = new();
    private readonly AsyncRelayCommand _set;
    private IisPoolLook? _look;
    private bool _isLoading;
    private int _startIndex;
    private string _idle = string.Empty;
    private string _recycle = string.Empty;
    private bool _is32Bit;
    private string? _problem;
    private string _applicationsKey = string.Empty;

    internal DeployPoolDetails(DeployIisView view, DeployIisRow row)
    {
        (_view, _row) = (view, row);
        AccountCommand = view.AccountCommandOf(row);
        CheckCommand = view.CheckCommandOf(row);
        StopCheckCommand = new RelayCommand(view.StopChecking);
        SetCommand = _set = view.Command(SetAsync, "Settings", row);
        Update();
        _ = LoadAsync();
    }

    public string AccountText => _view.PoolOf(_row) is { } pool ? DeployFormViewModel.AccountText(pool) : string.Empty;

    public bool IsServiceAccount => _view.PoolOf(_row) is { Identity: IisIdentity.ServiceAccount };

    public ICommand AccountCommand { get; }

    public ICommand CheckCommand { get; }

    public ICommand StopCheckCommand { get; }

    public bool IsChecking => _view.IsChecking;

    public string CheckTip => DeployAccountViewModel.CheckTip;

    /// <summary>What the last check of its login said; empty when there was none.</summary>
    public string LoginText => IsServiceAccount && IsChecking ? "Checking…" : Login?.Text ?? string.Empty;

    public DeployTone LoginTone => IsChecking ? DeployTone.Busy : DeployAccountViewModel.ToneOf(Login);

    public static IReadOnlyList<string> StartModes { get; } = ["On demand", "Always running"];

    public int StartIndex
    {
        get => _startIndex;
        set => Set(ref _startIndex, value);
    }

    public string Idle
    {
        get => _idle;
        set => Set(ref _idle, value ?? string.Empty);
    }

    public string Recycle
    {
        get => _recycle;
        set => Set(ref _recycle, value ?? string.Empty);
    }

    public bool Is32Bit
    {
        get => _is32Bit;
        set => Set(ref _is32Bit, value);
    }

    public string RuntimeText => _look is null ? string.Empty : _look.Runtime.Length == 0 ? "No managed code" : _look.Runtime;

    public bool IsLoading
    {
        get => _isLoading;
        private set => SetProperty(ref _isLoading, value);
    }

    public bool HasSettings => _look is not null;

    /// <summary>Something is typed that the pool does not have.</summary>
    public bool IsChanged => _look is not null && Typed != _look.Settings;

    /// <summary>Why the settings can't be read or set; null when they can.</summary>
    public string? Problem
    {
        get => _problem;
        private set => SetProperty(ref _problem, value);
    }

    public ICommand SetCommand { get; }

    public IReadOnlyList<DeployIisLink> Applications { get; private set; } = [];

    /// <summary>"not used", or how many are not in the list.</summary>
    public string ApplicationsNote { get; private set; } = string.Empty;

    private AccountLogin? Login => _view.PoolOf(_row) is { } pool ? _view.Card.Runs?.Logins.Find(pool) : null;

    private IisPoolSettings Typed => new(StartIndex == 1, Minutes(Idle), Minutes(Recycle), Is32Bit);

    internal override void Update()
    {
        (IisSite Site, IisApplication Application)[] uses = _view.UsesOf(_row.Name);
        string key = string.Join('\n', uses.Select(u => DeployIisLines.NameOf(u.Site.Name, u.Application.Path)));
        if (key != _applicationsKey || Applications.Count == 0)
        {
            _applicationsKey = key;
            Applications =
            [
                .. uses.Take(MostApplications).Select(u => new DeployIisLink(DeployIisLines.NameOf(u.Site.Name, u.Application.Path), string.Empty, string.Empty,
                    new RelayCommand(() => _view.Reveal(u.Site.Name, u.Application.Path)), _view.PoolCommandOf(_view.RowOf(u.Site, u.Application))))
            ];
            ApplicationsNote = uses.Length == 0 ? "not used" : uses.Length > MostApplications ? $"and {uses.Length - MostApplications} more" : string.Empty;
        }

        _set.NotifyCanExecuteChanged();
        NotifyCommands(CheckCommand, AccountCommand);
        foreach (string name in new[] { nameof(AccountText), nameof(IsServiceAccount), nameof(IsChecking), nameof(LoginText), nameof(LoginTone), nameof(Applications), nameof(ApplicationsNote) })
        {
            OnPropertyChanged(name);
        }
    }

    internal override void Leave() => _stop.Cancel();

    private async Task LoadAsync()
    {
        if (_view.Card.Runs?.Iis is not IIisTools tools)
        {
            Problem = "Its settings need a newer Maswadda.";
            return;
        }

        IsLoading = true;
        try
        {
            IisPoolLook look = await Task.Run(() => tools.GetPoolSettingsAsync(_row.Name, _stop.Token), _stop.Token);
            _look = look;
            (_startIndex, _idle, _recycle, _is32Bit) = (look.Settings.AlwaysRunning ? 1 : 0, Text(look.Settings.IdleMinutes), Text(look.Settings.RecycleMinutes), look.Settings.Is32Bit);
            foreach (string name in new[] { nameof(StartIndex), nameof(Idle), nameof(Recycle), nameof(Is32Bit), nameof(RuntimeText), nameof(HasSettings), nameof(IsChanged) })
            {
                OnPropertyChanged(name);
            }
        }
        catch (OperationCanceledException)
        {
            // The line was closed.
        }
        catch (DeployException ex)
        {
            Problem = ex.Message;
        }
        finally
        {
            IsLoading = false;
        }
    }

    private async Task SetAsync()
    {
        IisPoolSettings typed = Typed;
        Problem = Minutes(Idle) < 0 || Minutes(Recycle) < 0 ? "Type the minutes as a number; 0 is never." : typed.Problem();
        if (Problem is null && IsChanged && await _view.SetSettingsAsync(_row, typed))
        {
            await LoadAsync(); // as IIS has them now
        }
    }

    private void Set<T>(ref T field, T value, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        if (SetProperty(ref field, value, name))
        {
            Problem = null;
            OnPropertyChanged(nameof(IsChanged));
        }
    }

    private static string Text(int minutes) => minutes.ToString(CultureInfo.InvariantCulture);

    /// <summary>-1 for what is no number.</summary>
    private static int Minutes(string text) => int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int minutes) ? minutes : -1;
}

/// <summary>A website: its addresses, its folder, and what is in it.</summary>
public sealed class DeploySiteDetails : DeployIisDetails
{
    private readonly DeployIisView _view;
    private readonly DeployIisRow _row;
    private string _applicationsKey = string.Empty;

    internal DeploySiteDetails(DeployIisView view, DeployIisRow row)
    {
        (_view, _row) = (view, row);
        AddressesCommand = view.BindingsCommandOf(row);
        FilesCommand = view.FilesCommandOf(row);
        FolderCommand = view.FolderCommandOf(row);
        Update();
    }

    public string AddressesText => _view.SiteOf(_row) is { } site
        ? string.Join('\n', site.Bindings.Select(b => IisPlaces.AddressOf([b], string.Empty) is { Length: > 0 } address ? address : $"{b.Protocol} {b.HostName}")) : string.Empty;

    public string FolderText => _row.Folder;

    public ICommand AddressesCommand { get; }

    public ICommand FilesCommand { get; }

    public ICommand FolderCommand { get; }

    /// <summary>The folder of what a Deploy card made is that of its version.</summary>
    public bool CanChangeFolder => !_row.IsOurs;

    /// <summary>The website itself first, then the applications in it.</summary>
    public IReadOnlyList<DeployIisLink> Applications { get; private set; } = [];

    public string ApplicationsNote { get; private set; } = string.Empty;

    internal override void Update()
    {
        IisApplication[] all = [.. _view.SiteOf(_row)?.Applications.OrderBy(a => a.Path, StringComparer.OrdinalIgnoreCase) ?? Enumerable.Empty<IisApplication>()];
        DeployIisRow[] rows = [.. _view.SiteOf(_row) is { } site ? all.Take(MostApplications).Select(a => _view.RowOf(site, a)) : []];
        string key = string.Join('\n', rows.Select(r => $"{r.Name}|{r.Pool}|{r.StateHint}"));
        if (key != _applicationsKey)
        {
            _applicationsKey = key;
            Applications = [.. rows.Select(r => new DeployIisLink(r.Name, r.Pool, r.HasProblem ? r.StateHint : string.Empty, new RelayCommand(() => _view.Reveal(r.Site, r.Name)), _view.PoolCommandOf(r)))];
            ApplicationsNote = all.Length > MostApplications ? $"and {all.Length - MostApplications} more" : string.Empty;
        }

        NotifyCommands(AddressesCommand, FolderCommand);
        NotifyCommands([.. Applications.Select(a => a.PoolCommand)]);
        foreach (string name in new[] { nameof(AddressesText), nameof(FolderText), nameof(CanChangeFolder), nameof(Applications), nameof(ApplicationsNote) })
        {
            OnPropertyChanged(name);
        }
    }
}
