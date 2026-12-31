using System.Windows.Input;
using Maswadda.App.ViewModels;
using Maswadda.Application.Deploy;

namespace Maswadda.App.Elements;

/// <summary>A pool that nothing uses. One that no Deploy card made is not ticked.</summary>
public sealed class DeployUnusedPool(DeployIisRow row, Action changed) : ObservableObject
{
    private bool _isChecked = row.IsOurs;

    internal DeployIisRow Row { get; } = row;

    public string Name => Row.Name;

    public string Detail => Row.IsOurs ? Row.Detail : $"{Row.Detail}  other".Trim();

    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            if (SetProperty(ref _isChecked, value))
            {
                changed();
            }
        }
    }
}

/// <summary>The pools that nothing uses, to delete those that are ticked.</summary>
public sealed class DeployUnusedPools : ObservableObject
{
    internal DeployUnusedPools(DeployIisView view, IReadOnlyList<DeployIisRow> pools)
    {
        Items = [.. pools.Select(p => new DeployUnusedPool(p, Changed))];
        CloseCommand = new RelayCommand(() => view.Panel = null);
        DeleteCommand = view.Command(async () =>
        {
            DeployIisRow[] chosen = [.. Items.Where(i => i.IsChecked).Select(i => i.Row)];
            view.Panel = null;
            await view.ActAsync(chosen, DeployIisAct.Delete);
        }, "Delete Unused Pools");
    }

    public string Title => Items.Count == 1 ? "1 pool is not used" : $"{Items.Count} pools are not used";

    public IReadOnlyList<DeployUnusedPool> Items { get; }

    public int Count => Items.Count(i => i.IsChecked);

    public bool HasAny => Count > 0;

    public string DeleteText => $"Delete {Count}…";

    public ICommand DeleteCommand { get; }

    public ICommand CloseCommand { get; }

    private void Changed()
    {
        OnPropertyChanged(nameof(HasAny));
        OnPropertyChanged(nameof(DeleteText));
    }
}

/// <summary>One service account, the pools that use it, and what its login said.</summary>
public sealed class DeployAccountCheck(PoolLogin login) : ObservableObject
{
    private AccountLogin? _result;
    private string _text = "Waits";

    internal PoolLogin Login { get; } = login;

    public string UserName => Login.UserName;

    public string PoolsText => string.Join(", ", Login.Pools);

    public string Text
    {
        get => _text;
        internal set => SetProperty(ref _text, value);
    }

    public DeployTone Tone => DeployAccountViewModel.ToneOf(_result);

    internal void Take(AccountLogin result)
    {
        (_result, Text) = (result, result.Text);
        OnPropertyChanged(nameof(Tone));
    }
}

/// <summary>The logins of all service accounts, one after the other.</summary>
public sealed class DeployAccountChecks : ObservableObject
{
    private bool _isOver;

    internal DeployAccountChecks(DeployIisView view, IReadOnlyList<PoolLogin> logins)
    {
        Items = [.. logins.Select(l => new DeployAccountCheck(l))];
        CloseCommand = new RelayCommand(() =>
        {
            view.StopChecking();
            view.Panel = null;
        });
    }

    public string Title => Items.Count == 1 ? "1 service account" : $"{Items.Count} service accounts";

    public IReadOnlyList<DeployAccountCheck> Items { get; }

    public bool IsOver
    {
        get => _isOver;
        internal set
        {
            if (SetProperty(ref _isOver, value))
            {
                OnPropertyChanged(nameof(CloseText));
            }
        }
    }

    public string CloseText => IsOver ? "Close" : "Cancel";

    public ICommand CloseCommand { get; }
}
