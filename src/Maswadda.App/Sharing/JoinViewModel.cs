using System.Windows.Input;
using Maswadda.App.ViewModels;
using Maswadda.Application.Sharing;

namespace Maswadda.App.Sharing;

/// <summary>Joining a shared pad: a link, a name and a click. Nothing is sent before the click.</summary>
public sealed class JoinViewModel : ObservableObject
{
    private readonly IJoinLinkRegistration _registration;
    private string _link;
    private string _name;
    private string? _problem;
    private bool _isRegistered;

    public JoinViewModel(string link, string name, IJoinLinkRegistration registration, Action<ShareLink, string> join)
    {
        ArgumentNullException.ThrowIfNull(join);
        _link = link;
        _name = name;
        _registration = registration ?? throw new ArgumentNullException(nameof(registration));
        _isRegistered = registration.IsRegistered;
        JoinCommand = new RelayCommand(
            () =>
            {
                ShareLink? read = ShareLink.Read(Link, out string? problem);
                Problem = problem;
                if (read is not null)
                {
                    join(read, Name);
                }
            },
            () => !string.IsNullOrWhiteSpace(Link) && !string.IsNullOrWhiteSpace(Name));
        RegisterCommand = new RelayCommand(
            () =>
            {
                _registration.Register();
                IsRegistered = _registration.IsRegistered;
            },
            onError: ex => Problem = $"Windows did not take it: {ex.Message}");
    }

    public ICommand JoinCommand { get; }

    public ICommand RegisterCommand { get; }

    public string Link
    {
        get => _link;
        set => SetProperty(ref _link, value, () => NotifyCommands(JoinCommand));
    }

    public string Name
    {
        get => _name;
        set => SetProperty(ref _name, value, () => NotifyCommands(JoinCommand));
    }

    public string? Problem
    {
        get => _problem;
        private set => SetProperty(ref _problem, value);
    }

    /// <summary>Whether a click on a link anywhere in Windows opens this copy of Maswadda.</summary>
    public bool IsRegistered
    {
        get => _isRegistered;
        private set => SetProperty(ref _isRegistered, value);
    }
}
