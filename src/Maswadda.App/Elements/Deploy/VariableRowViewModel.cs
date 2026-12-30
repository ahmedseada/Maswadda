using Maswadda.App.Actions;
using Maswadda.App.ViewModels;
using Maswadda.Application.Deploy;

namespace Maswadda.App.Elements;

/// <summary>What Set takes from a row.</summary>
/// <param name="IsUnread">The value is a secret on the card that nobody looked at. It is read when it is written and never put into the row.</param>
internal sealed record VariableWrite(VariableRowViewModel Row, VariableTarget Target, VariableWish Wish, bool IsUnread);

/// <summary>A row of the window: the name, a box with the value, and Set.</summary>
public sealed class VariableRowViewModel : ObservableObject
{
    private readonly DeployVariablesViewModel _window;
    private string _value;
    private string _original;
    private readonly string _ofApps;
    private readonly bool _isOneOfMany;

    /// <summary>What was typed for each place that was shown; null when nothing was.</summary>
    private readonly Dictionary<VariableTarget, string?> _typed = [];
    private VariableTarget _shown;
    private bool _isSecret;
    private bool _isRevealed;
    private bool _isUnread;
    private bool _isRead;
    private VariableTarget? _target;
    private string? _said;
    private string? _problem;

    internal VariableRowViewModel(DeployVariablesViewModel window, SheetRow row, string? ofComputer, string? ofUser, bool isOneOfMany = false)
    {
        (_window, Row, OfComputer, OfUser) = (window, row, ofComputer, ofUser);
        _isOneOfMany = isOneOfMany;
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
            return there is null && wins is null && !_isOneOfMany ? Row.Note : $"{there ?? (Target == VariableTarget.Computer ? "no system variable yet" : "no user variable yet")}{(wins is null ? null : "  ·  " + wins)}";
        }
    }

    public string? Tip => Row.Tip.Length == 0 ? null : Row.Tip;

    public bool NeedsLook => (Row.Check || Row is { IsMissing: true, Value: null }) && (Target == VariableTarget.Apps || ValueFor(Target).Length == 0 || Row.Check);

    /// <summary>What the box has. No control binds to it: they have <see cref="ShownText"/> and <see cref="HiddenText"/>.</summary>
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

    /// <summary>
    /// The text of the open box. It is empty while the value is hidden: a box that is not shown still tells its text to programs that read
    /// the window.
    /// </summary>
    public string ShownText
    {
        get => IsShown ? _value : string.Empty;
        set
        {
            if (IsShown)
            {
                Value = value;
            }
        }
    }

    /// <summary>The text behind the dots. A secret that is only stored is not in it.</summary>
    public string HiddenText
    {
        get => IsHidden ? _value : string.Empty;
        set
        {
            if (IsHidden)
            {
                Value = value;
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

    /// <summary>The user clicked the eye. Nothing else sets it.</summary>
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

    /// <summary>Also a variable of Windows that looks like a secret, when the one of the apps does not.</summary>
    public bool HasEye => IsSecret || (Target != VariableTarget.Apps && VariableRules.LooksSecret(Name, ValueFor(Target)));

    public bool IsHidden => HasEye && !IsRevealed;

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
        : IsTaken ? "It is set with the deploy"
        : SaysSet ? "It is set already. Type a new value to change it"
        : _value.Length == 0 && !(Row.IsSet && Target == VariableTarget.Apps) ? "Type a value first"
        : "It has this value already";

    internal bool IsChanged => IsTyped || IsSecret != Row.IsSecret;

    private bool IsTyped => _value != _original;

    internal const string TakenText = "Taken, set with the deploy";

    /// <summary>In the window before a deploy: what stands here was taken for it.</summary>
    internal bool IsTaken => _window.TakenOf(this) is { } taken && (taken.IsUnread ? SaysSet : taken.Wish.Value == _value && taken.Wish.IsSecret == IsSecret);

    /// <summary>In the window before a deploy: what a menu chose, until the deploy begins.</summary>
    internal VariableState? Waiting { get; set; }

    internal bool CanSet => !_window.IsBusy && !IsTaken && VariableRules.ProblemOfValue(_value) is null && Target switch
    {
        VariableTarget.Computer => _value.Length > 0 && _value != OfComputer,
        VariableTarget.User => _value.Length > 0 && _value != OfUser,
        _ => Row.IsSet ? (IsChanged && !SaysSet) || Row.IsBehind : _value.Length > 0
    };

    /// <summary>Set All takes it, too.</summary>
    internal bool IsForAll => CanSet && (IsChanged || (Row.IsOffer && (Target == VariableTarget.Apps || Row.Origin != VariableOrigin.Published)) || (Row.IsBehind && Target == VariableTarget.Apps));

    internal VariableWish Wish(VariableState state = VariableState.Set) => new(Name, Row.Project, state, state == VariableState.Set ? _value : null, IsSecret);

    /// <summary>For Set. A secret is behind its dots again from then on.</summary>
    internal VariableWrite ToWrite()
    {
        var write = new VariableWrite(this, Target, Wish(), IsUnread: SaysSet);
        if (HasEye)
        {
            Hide();
        }

        return write;
    }

    /// <summary>After everything was read again: what the user chose and typed in the row before stays.</summary>
    /// <param name="isSet">The text in the box was set just now.</param>
    internal void TakeOver(VariableRowViewModel old, bool isSet)
    {
        _target = old._target;
        foreach ((VariableTarget target, string? typed) in old._typed)
        {
            _typed[target] = typed;
        }

        _shown = Target;
        _value = _original = ValueFor(_shown);
        if (old.IsSecret != old.Row.IsSecret && (!isSet || _shown != VariableTarget.Apps))
        {
            _isSecret = old.IsSecret; // Windows keeps no word about it
        }

        if (!isSet && old.IsTyped)
        {
            _value = old._value;
        }

        Refresh();
    }

    /// <summary>
    /// The box has the value of the chosen target. What was typed is there again when the user comes back, and goes along to a target that
    /// was not shown before. A secret does not go along: every user can read the computer's variables.
    /// </summary>
    internal void ShowTarget()
    {
        if (_shown != Target)
        {
            Hide();
            string? typed = IsTyped ? _value : null;
            _typed[_shown] = typed;
            _shown = Target;
            _original = ValueFor(_shown);
            Value = (_typed.TryGetValue(_shown, out string? before) ? before : IsSecret ? null : typed) ?? _original;
            Said = IsTaken ? TakenText : null;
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
        VariableTarget.Computer => OfComputer ?? OfferForWindows,
        _ => OfUser ?? OfferForWindows
    };

    /// <summary>One of several projects with a value of its own does not speak for the computer.</summary>
    private string OfferForWindows => Row.IsSet || _isOneOfMany || Row.Origin == VariableOrigin.WebConfig ? string.Empty : _ofApps;

    /// <summary>Dots again. A stored secret that the eye had read is forgotten, unless something else was typed.</summary>
    private void Hide()
    {
        if (_isRead)
        {
            (_isRead, _isUnread) = (false, true);
            string typed = IsTyped ? _value : string.Empty;
            _original = string.Empty;
            _value = typed;
        }

        _isRevealed = false;
        Refresh();
    }

    internal void Refresh()
    {
        OnPropertyChanged(nameof(HasEye));
        OnPropertyChanged(nameof(ShownText));
        OnPropertyChanged(nameof(HiddenText));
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

    /// <summary>Without the mark the value would stand there in clear, and only the eye shows a hidden one.</summary>
    private string? WhyNotUnmarked => IsSecret && IsHidden && (SaysSet || _value.Length > 0) ? "Show the value with the eye first" : null;

    private void MarkSecret()
    {
        _isRevealed = false;
        IsSecret = !IsSecret;
    }

    /// <summary>The right-click menu.</summary>
    public IReadOnlyList<ActionDescriptor> Actions()
    {
        var actions = new ActionList();
        const string mark = "1", level = "2", place = "3";
        actions.Add(new ActionDescriptor("variable.secret", "Secret", new RelayCommand(MarkSecret, () => WhyNotUnmarked is null)) { Group = mark, IsChecked = IsSecret, IsEnabled = WhyNotUnmarked is null, ToolTip = WhyNotUnmarked });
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
                _window.ShowRows();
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
        if (IsRevealed)
        {
            Hide();
            return;
        }

        if (SaysSet)
        {
            try
            {
                string value = await _window.ReadSecretAsync(Row) ?? string.Empty;
                if (!SaysSet)
                {
                    return; // meanwhile something was typed, or another place is shown
                }

                (_isUnread, _isRead) = (false, true);
                _value = _original = value;
            }
            catch (DeployException ex)
            {
                Problem = ex.Message;
                return;
            }
        }

        IsRevealed = true;
    }
}
