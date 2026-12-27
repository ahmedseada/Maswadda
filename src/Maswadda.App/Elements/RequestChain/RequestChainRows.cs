using System.Globalization;
using System.Windows;
using Maswadda.App.Actions;
using Maswadda.App.ViewModels;
using Maswadda.Application.ApiRequests;
using Maswadda.Application.Elements;
using Maswadda.Application.RequestChains;

namespace Maswadda.App.Elements;

/// <summary>The line of one step: its number, method, name and what became of it.</summary>
/// <param name="id">The ID of the step.</param>
/// <param name="actions">Its menu, made again each time it opens.</param>
public sealed class ChainStepRow(string id, IEnumerable<ActionDescriptor> actions) : ObservableObject
{
    private int _number;
    private string _method = string.Empty;
    private string _name = string.Empty;
    private bool _isOn = true;
    private bool _isSelected;
    private ChainMark _mark;
    private string _markText = string.Empty;

    public string Id { get; } = id;

    public int Number { get => _number; set => SetProperty(ref _number, value); }

    public string Method { get => _method; set => SetProperty(ref _method, value); }

    public string Name { get => _name; set => SetProperty(ref _name, value); }

    public bool IsOn { get => _isOn; set => SetProperty(ref _isOn, value); }

    public bool IsSelected { get => _isSelected; set => SetProperty(ref _isSelected, value); }

    public ChainMark Mark { get => _mark; private set => SetProperty(ref _mark, value); }

    public string MarkText { get => _markText; private set => SetProperty(ref _markText, value); }

    public IEnumerable<ActionDescriptor> Actions { get; } = actions;

    /// <summary>Only what changed is told to the window.</summary>
    public void Show(ChainStepResult? result)
    {
        Mark = result?.Mark ?? ChainMark.None;
        MarkText = result is null ? string.Empty : result.Mark switch
        {
            ChainMark.Waiting => "waiting",
            ChainMark.Running => result.Tries > 0 ? $"asked {result.Tries} times" : "running",
            ChainMark.Done => "✓ " + Time(result.Milliseconds),
            ChainMark.Failed => "✗ failed",
            ChainMark.Stopped => "stopped",
            _ => string.Empty
        };
    }

    internal static string Time(long milliseconds) => milliseconds < 10_000 ? $"{milliseconds:N0} ms" : $"{(milliseconds / 1000.0).ToString("0.#", CultureInfo.CurrentCulture)} s";
}

/// <summary>One line of an answer. A click on a value keeps it for the next steps.</summary>
public sealed class ChainAnswerRow(ChainAnswerLine line)
{
    public ChainAnswerLine Line { get; } = line;

    public string Label => Line.Label;

    public string Value => Line.Value;

    public DataNodeKind? Kind => Line.Kind;

    public bool IsContainer => Line.Kind is DataNodeKind.Object or DataNodeKind.Array;

    public Thickness Indent => new(Line.Depth * 12, 0, 0, 0);

    public bool HasLabel => Label.Length > 0;

    public bool CanKeep => Line.CanKeep;

    public bool IsKept => Line.KeptAs is not null;

    public string KeptText => Line.KeptAs is { } name ? "{{" + name + "}}" : string.Empty;

    public string? ToolTip => !CanKeep ? null : IsKept ? "Kept for the next steps. Click to keep it no more." : "Click to keep this value for the next steps";
}

/// <summary>A kept value in the rules of a step: its name can be changed.</summary>
public sealed class ChainKeepRow(ChainKeep keep) : ObservableObject
{
    private string _name = keep.Name;

    public ChainKeep Keep { get; } = keep;

    public string Name { get => _name; set => SetProperty(ref _name, value ?? string.Empty); }

    public string Place => Keep.From switch { ChainSource.Status => "the status", ChainSource.Header => "header " + Keep.Path, _ => ChainRules.ShortPath(Keep.Path) };
}

/// <summary>The name, checks and tries of a step while they are typed. They are saved when a box loses the focus.</summary>
public sealed class ChainRulesForm : ObservableObject
{
    private string _name;
    private string _status;
    private string _path;
    private string _value;
    private int _milliseconds;
    private bool _goesOn;
    private bool _asksAgain;
    private int _tries;
    private int _everySeconds;

    public ChainRulesForm(ChainStep step, string shownName, bool canAskAgain)
    {
        ArgumentNullException.ThrowIfNull(step);
        (_name, _status, _path, _value, _milliseconds) = (step.Name, step.Status, ChainRules.ShortPath(step.Path), step.Value, step.Milliseconds);
        (_goesOn, _asksAgain, _tries, _everySeconds) = (step.GoesOn, step.AsksAgain, step.Tries, step.EverySeconds);
        Keep = [.. step.Keep.Select(k => new ChainKeepRow(k))];
        NameHint = shownName;
        CanAskAgain = canAskAgain;
    }

    public string NameHint { get; }

    /// <summary>A request that changes something is never sent again by itself.</summary>
    public bool CanAskAgain { get; }

    public string AskAgainTip => CanAskAgain ? "Sends the request again until its checks pass and every kept value is there" : "Only for GET, HEAD and OPTIONS: another request could do its work twice";

    public IReadOnlyList<ChainKeepRow> Keep { get; }

    public bool HasKeep => Keep.Count > 0;

    public string Name { get => _name; set => SetProperty(ref _name, value ?? string.Empty); }

    public string Status { get => _status; set => SetProperty(ref _status, value ?? string.Empty); }

    public string Path { get => _path; set => SetProperty(ref _path, value ?? string.Empty); }

    public string Value { get => _value; set => SetProperty(ref _value, value ?? string.Empty); }

    public int Milliseconds { get => _milliseconds; set => SetProperty(ref _milliseconds, Math.Clamp(value, 0, ChainRules.MaxMilliseconds)); }

    public bool GoesOn { get => _goesOn; set => SetProperty(ref _goesOn, value); }

    public bool AsksAgain { get => _asksAgain; set => SetProperty(ref _asksAgain, value); }

    public int Tries { get => _tries; set => SetProperty(ref _tries, Math.Clamp(value, 1, ChainRules.MaxTries)); }

    public int EverySeconds { get => _everySeconds; set => SetProperty(ref _everySeconds, Math.Clamp(value, 1, ChainRules.MaxEverySeconds)); }

    /// <summary>The step with what is typed here. A name that can't be one keeps the old.</summary>
    public ChainStep Write(ChainStep step)
    {
        ArgumentNullException.ThrowIfNull(step);
        return step with
        {
            Name = Name.Trim(),
            Status = ChainAnswers.IsStatus(Status) ? Status.Trim() : step.Status,
            Path = Path,
            Value = Value,
            Milliseconds = Milliseconds,
            GoesOn = GoesOn,
            AsksAgain = AsksAgain,
            Tries = Tries,
            EverySeconds = EverySeconds,
            Keep = [.. Keep.Select(k => k.Keep with { Name = Application.Variables.VariableSyntax.IsName(k.Name.Trim()) ? k.Name.Trim() : k.Keep.Name })]
        };
    }
}

/// <summary>The services of an API Request form inside a chain: all of them, but its secrets are those of the step.</summary>
internal sealed class ChainFormServices(IServiceProvider? all, IApiSecretStore secrets) : IServiceProvider
{
    public object? GetService(Type serviceType) => serviceType == typeof(IApiSecretStore) ? secrets : all?.GetService(serviceType);
}
