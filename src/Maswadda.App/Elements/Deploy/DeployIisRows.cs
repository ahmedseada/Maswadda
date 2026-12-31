using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.ViewModels;
using Maswadda.Application.Deploy;

namespace Maswadda.App.Elements;

/// <summary>One line of the IIS view: a heading, a website, an application in it, or a pool. It stays the same while what it says changes, so it stays chosen and open.</summary>
public sealed class DeployIisRow : ObservableObject, IDeployMenu
{
    private readonly DeployIisView _view;
    private object? _details;

    internal DeployIisRow(DeployIisView view, DeployIisLine line)
    {
        (_view, Line) = (view, line);
        ToggleCommand = view.Command(() => view.ToggleAsync(this), "Start or Stop", this);
        RecycleCommand = view.Command(() => view.RecycleAsync(this), "Recycle", this);
        OpenCommand = new RelayCommand(() => view.Open(this));
        FoldCommand = new RelayCommand(() => view.Fold(this));
        ExpandCommand = new RelayCommand(() => view.Expand(this));
    }

    internal DeployIisLine Line { get; private set; }

    public DeployIisKind Kind => Line.Kind;

    /// <summary>Of an application its path; "/" for the website itself.</summary>
    public string Name => Line.Name;

    public string Label => Line.Label;

    public string Detail => Line.Detail;

    public IisRunState State => Line.State;

    /// <summary>A Deploy card made it.</summary>
    public bool IsOurs => Line.IsOurs;

    /// <summary>The website of an application.</summary>
    public string Site => Line.Site;

    public string Pool => Line.Pool;

    public string Folder => Line.Folder;

    public bool IsHeading => Kind == DeployIisKind.Heading;

    public bool IsApplication => Kind == DeployIisKind.Application;

    public bool IsPool => Kind == DeployIisKind.Pool;

    public bool CanToggle => Kind is DeployIisKind.Site or DeployIisKind.Pool;

    public bool CanOpen => Kind is DeployIisKind.Site or DeployIisKind.Application && _view.AddressOf(this).Length > 0;

    public bool IsMarked => !IsHeading && !IsOurs;

    public bool IsIndented => Line.IsIndented;

    public bool HasProblem => Line.Problem.Length > 0;

    public DeployTone Tone => HasProblem ? DeployTone.Bad : State switch
    {
        IisRunState.Started => DeployTone.Good,
        IisRunState.Starting or IisRunState.Stopping => DeployTone.Busy,
        _ => DeployTone.None
    };

    public string StateText => Line.Word;

    public string StateHint => HasProblem ? Line.Problem : StateText;

    public bool IsUp => Line.IsUp;

    public string ToggleText => IsUp ? "Stop" : "Start";

    public string OpenTip => _view.AddressOf(this);

    /// <summary>Beside a heading, and how many applications run in a pool.</summary>
    public string CountText => IsHeading ? $"{Line.Count}" : Line.CanFold ? Line.Count == 1 ? "1 app" : $"{Line.Count} apps" : string.Empty;

    /// <summary>A pool that has its applications under it.</summary>
    public bool CanFoldPool => IsPool && Line.CanFold;

    public bool IsFolded => Line.IsFolded;

    /// <summary>The arrow at the start: a heading folds, a website or pool shows its details.</summary>
    public bool CanExpand => !IsApplication;

    public bool IsExpanded => IsHeading ? !IsFolded : Details is not null;

    public string ExpandText => IsHeading ? $"{(IsFolded ? "Show" : "Hide")} {Name}" : "Details";

    /// <summary>What is managed under the line while it is open; null while it is not.</summary>
    public object? Details
    {
        get => _details;
        internal set
        {
            if (SetProperty(ref _details, value))
            {
                OnPropertyChanged(nameof(IsExpanded));
            }
        }
    }

    public ICommand ToggleCommand { get; }

    public ICommand RecycleCommand { get; }

    public ICommand OpenCommand { get; }

    public ICommand FoldCommand { get; }

    public ICommand ExpandCommand { get; }

    public IReadOnlyList<ActionDescriptor> BuildMenu() => _view.MenuOf(this);

    internal void Take(DeployIisLine line)
    {
        if (Line != line)
        {
            Line = line;
            OnPropertyChanged(string.Empty);
        }
    }

    internal void NotifyActions() => NotifyCommands(ToggleCommand, RecycleCommand);
}

/// <summary>The lines. Many changes at once are told as one, as hundreds of single ones would hold up the window.</summary>
public sealed class DeployIisRows : ObservableCollection<DeployIisRow>
{
    private const int MostSingleChanges = 40;

    internal void Show(IReadOnlyList<DeployIisRow> rows)
    {
        if (Items.SequenceEqual(rows))
        {
            return;
        }

        HashSet<DeployIisRow> wanted = [.. rows], had = [.. Items];
        if (Items.Count(r => !wanted.Contains(r)) + rows.Count(r => !had.Contains(r)) <= MostSingleChanges && Items.Where(wanted.Contains).SequenceEqual(rows.Where(had.Contains)))
        {
            for (int i = Count - 1; i >= 0; i--)
            {
                if (!wanted.Contains(this[i]))
                {
                    RemoveAt(i);
                }
            }

            for (int i = 0; i < rows.Count; i++)
            {
                if (i >= Count || this[i] != rows[i])
                {
                    Insert(i, rows[i]);
                }
            }

            return;
        }

        Items.Clear();
        ((List<DeployIisRow>)Items).AddRange(rows);
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }
}
