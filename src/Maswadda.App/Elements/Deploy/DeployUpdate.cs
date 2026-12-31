using System.Windows.Input;
using Maswadda.App.ViewModels;
using Maswadda.Application.Deploy;

namespace Maswadda.App.Elements;

/// <summary>An app of the update: what would be done with it, and why.</summary>
public sealed class DeployUpdateItem : ObservableObject
{
    private readonly bool _publishWaits;
    private readonly bool _deployWaits;
    private bool _publishes;
    private bool _deploys;
    private bool _isShown;
    private ChangedFiles? _changed;

    internal DeployUpdateItem(DeployRow row)
    {
        (Row, Name) = (row, row.Name);
        (_publishWaits, _deployWaits) = (row.PublishWaits, row.DeployWaits);
        (HasSource, CanPublish, HasFiles, IsLive) = (row.HasSource, row.WhyNotPublish is null, row.Newest is not null, row.IsNewestLive);
    }

    internal DeployRow Row { get; }

    public string Name { get; }

    /// <summary>What was added published has nothing to build.</summary>
    public bool HasSource { get; }

    public bool CanPublish { get; }

    /// <summary>The card has a version of it on this PC.</summary>
    internal bool HasFiles { get; }

    /// <summary>IIS has the newest version of the card already.</summary>
    internal bool IsLive { get; }

    internal bool Waits => _publishWaits || _deployWaits;

    /// <summary>Without a version there is something to put on IIS only after a publish.</summary>
    public bool CanDeploy => HasFiles || Publishes;

    /// <summary>The version that IIS has already would go there once more.</summary>
    internal bool IsAgain => Deploys && !Publishes && IsLive;

    public bool Publishes
    {
        get => _publishes;
        set
        {
            if (SetProperty(ref _publishes, value && CanPublish))
            {
                if (!CanDeploy)
                {
                    Deploys = false;
                }

                Say();
            }
        }
    }

    public bool Deploys
    {
        get => _deploys;
        set
        {
            if (SetProperty(ref _deploys, value && CanDeploy))
            {
                Say();
            }
        }
    }

    /// <summary>What waits is listed; the rest when it is asked for.</summary>
    public bool IsShown
    {
        get => _isShown;
        internal set => SetProperty(ref _isShown, value);
    }

    /// <summary>Why it is here, or what would be lost.</summary>
    public string Why => Warning ?? string.Join(", ", new[]
    {
        !HasFiles ? "Not published yet" : _publishWaits ? Row.SourceStop.Text : null,
        !Publishes && _deployWaits ? $"{Row.PublishedStop.Text} is ready" : null,
        Row.Installed is null && Deploys ? Row.Project.Target is { } target ? $"goes to {DeployTexts.ShortAddress(Row.AddressOf(target), 28)}" : "asks where it goes" : null,
        IsAgain ? "IIS has this version already" : null
    }.OfType<string>().DefaultIfEmpty(Row.IsUpToDate ? "Up to date" : Row.LineText ?? "Nothing waits"));

    public bool IsWarning => Warning is not null;

    /// <summary>Of the live version, once it is known; null before, and when nothing is live.</summary>
    internal ChangedFiles? Changed
    {
        get => _changed;
        set
        {
            _changed = value;
            Say();
        }
    }

    /// <summary>The same version again clears the folder, and no backup is made of it. Empty when nothing is lost.</summary>
    internal string Lost => IsAgain ? DeployTexts.Lost(Changed ?? ChangedFiles.NotKnown) : string.Empty;

    private string? Warning => !Deploys || Changed is not { } changed ? null
        : Lost is { Length: > 0 } lost ? lost
        : !IsAgain && changed is { IsKnown: true, Count: > 0 } ? $"{(changed.Count == 1 ? "1 file was" : $"{changed.Count} files were")} changed on the server and will be only in the backup: {string.Join(", ", changed.Some)}{(changed.Count > changed.Some.Count ? "…" : string.Empty)}"
        : null;

    internal Action? Ticked { get; set; }

    private void Say()
    {
        OnPropertyChanged(string.Empty);
        Ticked?.Invoke();
    }
}

/// <summary>What an update starts with.</summary>
public enum DeployUpdateStart
{
    /// <summary>Everything that waits.</summary>
    Waiting,

    /// <summary>Only putting versions on IIS that are there; when IIS has them all, once more.</summary>
    Deploys,

    /// <summary>Everything that waits, and the rest is listed too.</summary>
    All
}

/// <summary>
/// What the card is about to do, before it does it: each app with a tick for its publish and one for its deploy. It is the question, and
/// its button the yes, so nothing else is asked but where a new app goes and whether files may be lost.
/// </summary>
public sealed class DeployUpdate : ObservableObject
{
    private readonly DeployUpdateStart _start;

    internal DeployUpdate(DeployElementViewModel card, IReadOnlyList<DeployRow> rows, DeployUpdateStart start)
    {
        (_start, Items) = (start, [.. rows.Select(r => new DeployUpdateItem(r))]);
        AcceptCommand = new AsyncRelayCommand(() => card.UpdateAsync(this), () => card.CanUse && Items.Any(i => i.Publishes || i.Deploys), ex => card.Report("Update", ex));
        CancelCommand = new RelayCommand(() => card.CloseUpdate(this));
        ShowRestCommand = new RelayCommand(ShowRest);
        bool waits = Items.Any(i => i.Waits), isAgain = start == DeployUpdateStart.Deploys && !Items.Any(i => i.HasFiles && !i.IsLive);
        foreach (DeployUpdateItem item in Items)
        {
            item.Publishes = start != DeployUpdateStart.Deploys && item.Row.PublishWaits;
            item.Deploys = start == DeployUpdateStart.Deploys ? isAgain || (item.HasFiles && !item.IsLive) : item.Waits && card.HasIis;
            item.IsShown = start != DeployUpdateStart.Waiting || item.Waits || !waits;
            item.Ticked = Say;
        }
    }

    public IReadOnlyList<DeployUpdateItem> Items { get; }

    public string Title => Items.Count(i => i.IsShown) is 1 ? $"Update {Items.First(i => i.IsShown).Name}" : $"{(_start == DeployUpdateStart.Deploys || !HasSources ? "Deploy" : "Update")} {Items.Count(i => i.IsShown)} apps";

    public bool HasSources => Items.Any(i => i.HasSource);

    /// <summary>The tick above the publishes: all that are listed, none, or some.</summary>
    public bool? PublishesAll
    {
        get => Of(Items.Where(i => i is { IsShown: true, CanPublish: true }).Select(i => i.Publishes));
        set
        {
            foreach (DeployUpdateItem item in Items.Where(i => i.IsShown))
            {
                item.Publishes = value == true;
            }
        }
    }

    public bool? DeploysAll
    {
        get => Of(Items.Where(i => i is { IsShown: true, CanDeploy: true }).Select(i => i.Deploys));
        set
        {
            foreach (DeployUpdateItem item in Items.Where(i => i.IsShown))
            {
                item.Deploys = value == true;
            }
        }
    }

    /// <summary>"Publish 2, then deploy 4": what the button does.</summary>
    public string DoText
    {
        get
        {
            int publishes = Items.Count(i => i.Publishes), deploys = Items.Count(i => i.Deploys), several = Items.Count(i => i.IsShown);
            return publishes == 0 && deploys == 0 ? "Nothing is ticked"
                : publishes == 0 ? Items.All(i => !i.Deploys || i.IsAgain) ? $"Deploy {Number(deploys)}again" : $"Deploy {Number(deploys)}".Trim()
                : deploys == 0 ? $"Publish {Number(publishes)}".Trim()
                : several == 1 ? "Publish and deploy" : $"Publish {publishes}, then deploy {deploys}";

            string Number(int count) => several == 1 ? string.Empty : $"{count} ";
        }
    }

    public string DoTip => Items.Any(i => i.Deploys) ? "What IIS has now is kept as the backup. One that fails stops only itself." : "Builds new versions, which replace those on the card. IIS is not touched.";

    /// <summary>"Also show 5 up to date"; null when all are listed.</summary>
    public string? RestText => Items.Count(i => !i.IsShown) is > 0 and var count ? Items.All(i => i.IsShown || i.Row.IsUpToDate) ? $"Also show {count} up to date" : $"Also show {count} {(count == 1 ? "other" : "others")}" : null;

    public ICommand AcceptCommand { get; }

    public ICommand CancelCommand { get; }

    public ICommand ShowRestCommand { get; }

    /// <summary>Beside the apps whose files somebody changed on the server, once that is known.</summary>
    internal async Task LookAsync(Func<Guid, Task<ChangedFiles>> look)
    {
        await Task.WhenAll(Items.Where(i => i.Row.Installed is not null).Select(async i => i.Changed = await look(i.Row.Project.Id)));
    }

    private void ShowRest()
    {
        foreach (DeployUpdateItem item in Items)
        {
            item.IsShown = true;
        }

        Say();
    }

    private void Say()
    {
        OnPropertyChanged(string.Empty);
        (AcceptCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
    }

    private static bool? Of(IEnumerable<bool> ticks) => ticks.Distinct().ToArray() is [var one] ? one : null;
}
