using Maswadda.App.Actions;
using Maswadda.App.ViewModels;
using Maswadda.Application.Deploy;

namespace Maswadda.App.Elements;

/// <summary>A row of the window: the name, a box with the value, and Set.</summary>
public sealed class VariableRowViewModel : ObservableObject
{
    private readonly DeployVariablesViewModel _window;
    private string _value;
    private string _original;
    private string _ofApps;
    private VariableTarget _shown;
    private bool _isSecret;
    private bool _isRevealed;
    private bool _isUnread;
    private VariableTarget? _target;
    private string? _said;
    private string? _problem;

    internal VariableRowViewModel(DeployVariablesViewModel window, SheetRow row, string? ofComputer, string? ofUser)
    {
        (_window, Row, OfComputer, OfUser) = (window, row, ofComputer, ofUser);
        (_value, _isSecret, _isUnread) = (row.Value ?? string.Empty, row.IsSecret, row.IsUnread);
        (_ofApps, _shown) = (_value, Target);
        if (Target != VariableTarget.Apps)
        {
            _value = ValueFor(Target);
        }

        _original = _value;
        SetCommand = new AsyncRelayCommand(() => _window.SetAsync([this]), () => CanSet, _window.Fail);
        RevealCommand = new AsyncRelayCommand(RevealAsync, onError: _window.Fail);
        PutBackCommand = new AsyncRelayCommand(() => _window.PutBackAsync(this), () => CanPutBack && !_window.IsBusy, _window.Fail);
    }

    internal SheetRow Row { get; }

    /// <summary>What Windows has now under this name.</summary>
    internal string? OfComputer { get; private set; }

    internal string? OfUser { get; private set; }

    public string Name => Row.Name;

    /// <summary>Where the value is from and who reads it.</summary>
    public string Note => (Target == _window.Target ? null : $"for {Choice(Target)}  ·  ") + (Target == VariableTarget.Apps ? Row.Note : NoteOfWindows);

    /// <summary>What Windows has, and that an app with a value of its own does not see it.</summary>
    private string NoteOfWindows
    {
        get
        {
            string? there = (Target == VariableTarget.Computer ? OfComputer : OfUser) is null ? null : $"{(Target == VariableTarget.Computer ? "system" : "user")} variable of {_window.Computer}";
            string? wins = _window.WhoWins(this);
            return there is null && wins is null ? Row.Note : $"{there ?? (Target == VariableTarget.Computer ? "no system variable yet" : "no user variable yet")}{(wins is null ? null : "  ·  " + wins)}";
        }
    }

    public string? Tip => Row.Tip.Length == 0 ? null : Row.Tip;

    public bool NeedsLook => (Row.Check || Row is { IsMissing: true, Value: null }) && (Target == VariableTarget.Apps || ValueFor(Target).Length == 0 || Row.Check);

    public string Value
    {
        get => _value;
        set
        {
            if (SetProperty(ref _value, value ?? string.Empty))
            {
                (Said, Problem) = (null, VariableRules.ProblemOfValue(_value));
                Refresh();
            }
        }
    }

    public bool IsSecret
    {
        get => _isSecret;
        private set
        {
            if (SetProperty(ref _isSecret, value))
            {
                Refresh();
            }
        }
    }

    public bool IsRevealed
    {
        get => _isRevealed;
        private set
        {
            if (SetProperty(ref _isRevealed, value))
            {
                Refresh();
            }
        }
    }

    public bool IsHidden => IsSecret && !IsRevealed;

    public bool IsShown => !IsHidden;

    /// <summary>A secret is set and nobody has looked at it: the box says so and stays empty.</summary>
    public bool SaysSet => Target == VariableTarget.Apps && _isUnread && _value.Length == 0;

    /// <summary>Where this one is set; the choice above the list unless the user chose another for it.</summary>
    public VariableTarget Target => _target ?? _window.Target;

    /// <summary>"Set", or that it waits for the deploy.</summary>
    public string? Said
    {
        get => _said;
        internal set => SetProperty(ref _said, value);
    }

    public string? Problem
    {
        get => _problem;
        internal set => SetProperty(ref _problem, value);
    }

    public AsyncRelayCommand SetCommand { get; }

    public AsyncRelayCommand RevealCommand { get; }

    /// <summary>Gives the system variable the value that it had before a Deploy card changed it.</summary>
    public AsyncRelayCommand PutBackCommand { get; }

    public bool CanPutBack => _window.CanPutBack(Name);

    /// <summary>For screen readers.</summary>
    public string ValueLabel => $"Value of {Name}";

    public string SetLabel => $"Set {Name}";

    public string PutBackLabel => $"{PutBackText}, {Name}";

    public static string PutBackText => "Put Back the Old System Variable";

    public string RevealLabel => IsRevealed ? $"Hide the value of {Name}" : $"Show the value of {Name}";

    /// <summary>What Set does, or why it can't.</summary>
    public string SetTip => CanSet ? Target == VariableTarget.Apps ? "Sets only this variable" : $"Sets only this variable, for {Choice(Target)}"
        : _window.IsBusy ? "Another change is running"
        : VariableRules.ProblemOfValue(_value) is { } problem ? problem
        : SaysSet ? "It is set already. Type a new value to change it"
        : _value.Length == 0 && !(Row.IsSet && Target == VariableTarget.Apps) ? "Type a value first"
        : IsTaken && !Row.IsSet ? "It is set with the deploy"
        : "It has this value already";

    internal bool IsChanged => _value != _original || IsSecret != Row.IsSecret;

    internal bool IsTaken { get; set; }

    /// <summary>In the window before a deploy: what a menu chose, until the deploy begins.</summary>
    internal VariableState? Waiting { get; set; }

    internal bool CanSet => !_window.IsBusy && VariableRules.ProblemOfValue(_value) is null && Target switch
    {
        VariableTarget.Computer => _value.Length > 0 && _value != OfComputer,
        VariableTarget.User => _value.Length > 0 && _value != OfUser,
        _ => Row.IsSet ? (IsChanged && !SaysSet) || Row.IsBehind : _value.Length > 0 && !(IsTaken && !IsChanged)
    };

    /// <summary>Set All takes it, too.</summary>
    internal bool IsForAll => CanSet && (IsChanged || (Row.IsOffer && (Target == VariableTarget.Apps || Row.Origin != VariableOrigin.Published)) || (Row.IsBehind && Target == VariableTarget.Apps));

    internal VariableWish Wish(VariableState state = VariableState.Set) => new(Name, Row.Project, state, state == VariableState.Set ? _value : null, IsSecret);

    /// <summary>It is set on the card and only the installed app is behind, and nobody read the secret.</summary>
    internal bool IsOnlyBehind => Row.IsBehind && SaysSet;

    internal void TakeOver(VariableRowViewModel old)
    {
        if (old.IsChanged)
        {
            _isSecret = old.IsSecret;
            Value = old._value;
        }
    }

    /// <summary>What the user chose for this row stays, also after Set.</summary>
    internal void TakeTarget(VariableRowViewModel old)
    {
        _target = old._target;
        ShowTarget();
    }

    /// <summary>The box has the value of the chosen target. What was typed stays.</summary>
    internal void ShowTarget()
    {
        if (_shown != Target)
        {
            if (_shown == VariableTarget.Apps && !_isUnread)
            {
                _ofApps = _original;
            }

            bool isTyped = _value != _original;
            _shown = Target;
            _original = ValueFor(Target);
            if (!isTyped)
            {
                Value = _original;
            }
        }

        Refresh();
    }

    internal void TakeWindows(string? ofComputer, string? ofUser)
    {
        bool isTyped = _value != _original;
        (OfComputer, OfUser) = (ofComputer, ofUser);
        _original = ValueFor(Target);
        if (!isTyped)
        {
            Value = _original;
        }

        Refresh();
    }

    /// <summary>What an app has says nothing about Windows; a suggestion is one for every target.</summary>
    private string ValueFor(VariableTarget target) => target switch
    {
        VariableTarget.Apps => _ofApps,
        VariableTarget.Computer => OfComputer ?? (Row.IsSet || Row.Origin == VariableOrigin.WebConfig ? string.Empty : _ofApps),
        _ => OfUser ?? (Row.IsSet || Row.Origin == VariableOrigin.WebConfig ? string.Empty : _ofApps)
    };

    internal void Refresh()
    {
        OnPropertyChanged(nameof(IsHidden));
        OnPropertyChanged(nameof(IsShown));
        OnPropertyChanged(nameof(SaysSet));
        OnPropertyChanged(nameof(Note));
        OnPropertyChanged(nameof(NeedsLook));
        OnPropertyChanged(nameof(RevealLabel));
        OnPropertyChanged(nameof(SetTip));
        SetCommand.NotifyCanExecuteChanged();
        _window.OnRowChanged();
    }

    internal void NotifySet()
    {
        SetCommand.NotifyCanExecuteChanged();
        PutBackCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(SetTip));
    }

    internal async Task MarkSecretAsync()
    {
        if (IsSecret && await ReadAsync())
        {
            IsSecret = false;
        }
        else if (!IsSecret)
        {
            IsSecret = true;
        }
    }

    /// <summary>The right-click menu.</summary>
    public IReadOnlyList<ActionDescriptor> Actions()
    {
        var actions = new ActionList();
        const string mark = "1", level = "2", place = "3";
        actions.Add(new ActionDescriptor("variable.secret", "Secret", Do(MarkSecretAsync)) { Group = mark, IsChecked = IsSecret });
        if (Target == VariableTarget.Apps)
        {
            if (Row.Project is null && _window.Projects.Count > 1)
            {
                actions.Add(new ActionDescriptor("variable.own", "Own Value for") { Group = level, Children = [.. _window.Projects.Select(p => new ActionDescriptor($"variable.own.{p.Id:N}", p.Name, new RelayCommand(() => _window.AddOwn(this, p))) { Group = level })] });
                actions.Add(new ActionDescriptor("variable.leave", "Leave Out Of")
                {
                    Group = level,
                    Children = [.. _window.Projects.Select(p => new ActionDescriptor($"variable.leave.{p.Id:N}", p.Name, Do(() => _window.LeaveOutAsync(this, p.Id))) { Group = level, IsChecked = _window.IsLeftOut(Name, p.Id) })]
                });
            }
            else if (Row.Project is not null)
            {
                actions.Add(new ActionDescriptor("variable.from-card", "Back to the Card's Value", Do(() => _window.ApplyAsync(this, VariableState.FromCard))) { Group = level, IsEnabled = Row.IsLeftOut || (Row.IsSet && Row.Origin != VariableOrigin.Card) });
                actions.Add(new ActionDescriptor("variable.leave", "Leave Out", Do(() => _window.ApplyAsync(this, VariableState.LeftOut))) { Group = level, IsEnabled = !Row.IsLeftOut });
            }

            if (Row.Project is null)
            {
                actions.Add(new ActionDescriptor("variable.default", "Back to Default", Do(() => _window.ApplyAsync(this, VariableState.LeftOut))) { Group = level, IsEnabled = Row.IsSet });
            }
        }

        if (CanPutBack)
        {
            actions.Add(new ActionDescriptor("variable.put-back", PutBackText, PutBackCommand) { Group = place });
        }

        actions.Add(new ActionDescriptor("variable.set-for", "Set For")
        {
            Group = place,
            Children = [.. Enum.GetValues<VariableTarget>().Select(t => new ActionDescriptor($"variable.set-for.{t}", Choice(t, isTitle: true), new RelayCommand(() =>
            {
                _target = t == _window.Target ? null : t;
                ShowTarget();
            })) { Group = place, IsChecked = Target == t })]
        });
        return [.. actions.Build().OrderBy(a => a.Group, StringComparer.Ordinal)];
    }

    internal static string Choice(VariableTarget target, bool isTitle = false) => target switch
    {
        VariableTarget.Computer => isTitle ? "This Computer" : "this computer",
        VariableTarget.User => isTitle ? "My User" : "my user",
        _ => isTitle ? "These Apps" : "these apps"
    };

    private AsyncRelayCommand Do(Func<Task> work) => new(work, onError: _window.Fail);

    private async Task RevealAsync()
    {
        if (IsRevealed || await ReadAsync())
        {
            IsRevealed = !IsRevealed;
        }
    }

    /// <summary>Reads a secret that is set, unless something else was typed.</summary>
    private async Task<bool> ReadAsync()
    {
        if (!SaysSet)
        {
            return true;
        }

        try
        {
            string value = await _window.ReadSecretAsync(Row) ?? string.Empty;
            _isUnread = false;
            _original = value;
            Value = value;
            return true;
        }
        catch (DeployException ex)
        {
            Problem = ex.Message;
            return false;
        }
    }
}
