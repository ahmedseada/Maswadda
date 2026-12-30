using System.Windows.Input;
using Maswadda.App.ViewModels;
using Maswadda.Application.Deploy;

namespace Maswadda.App.Elements;

/// <summary>A project in the question before publishing.</summary>
public sealed class EnvironmentPublishChoice : ObservableObject
{
    private bool _isChecked;
    private string _environment;

    /// <param name="problem">Why it can't be published; it is shown and can't be ticked.</param>
    public EnvironmentPublishChoice(EnvironmentServiceRow row, string source, IReadOnlyList<string> environments, string? remembered, string problem = "")
    {
        ArgumentNullException.ThrowIfNull(environments);
        Row = row;
        Source = source;
        Environments = environments;
        Problem = problem;
        _isChecked = problem.Length == 0;
        _environment = environments.FirstOrDefault(e => e == remembered) ?? environments.FirstOrDefault() ?? string.Empty;
    }

    public EnvironmentServiceRow Row { get; }

    public string Source { get; }

    public string Name => Row.Name;

    /// <summary>The usual one first.</summary>
    public IReadOnlyList<string> Environments { get; }

    public bool HasEnvironments => Environments.Count > 1;

    public string Problem { get; }

    public bool HasProblem => Problem.Length > 0;

    public bool IsChecked
    {
        get => _isChecked;
        set => SetProperty(ref _isChecked, value && !HasProblem);
    }

    public string Environment
    {
        get => _environment;
        set => SetProperty(ref _environment, value ?? string.Empty);
    }

    public PublishItem ToItem() => new(Row.App.Id, Name, Source, Environment.Length > 0 ? Environment : null);
}

/// <summary>The question on the card: which environment for one project, or which projects and environments for all.</summary>
public sealed class EnvironmentPublish
{
    /// <param name="publish">Gets the chosen projects; none for a cancel.</param>
    public EnvironmentPublish(IReadOnlyList<EnvironmentPublishChoice> choices, bool isForAll, Func<IReadOnlyList<PublishItem>, Task> publish, Action<Exception> onError)
    {
        ArgumentNullException.ThrowIfNull(choices);
        Choices = choices;
        IsForAll = isForAll;
        PublishCommand = new AsyncRelayCommand(() => publish([.. Choices.Where(c => c.IsChecked).Select(c => c.ToItem())]), onError: onError);
        CancelCommand = new AsyncRelayCommand(() => publish([]), onError: onError);
    }

    public string Title => IsForAll ? "Publish" : $"Publish {Choices[0].Name}";

    public IReadOnlyList<EnvironmentPublishChoice> Choices { get; }

    public bool IsForAll { get; }

    public EnvironmentPublishChoice First => Choices[0];

    public ICommand PublishCommand { get; }

    public ICommand CancelCommand { get; }
}
