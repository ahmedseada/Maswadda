using Maswadda.App.ViewModels;

namespace Maswadda.App.Terminal;

/// <summary>Bindable state of one terminal tab header.</summary>
public sealed class TerminalTabViewModel : ObservableObject
{
    private bool _isActive;
    private bool _isRunning;
    private string _caption = string.Empty;
    private string _toolTip = string.Empty;

    public TerminalTabViewModel(TerminalSession session)
    {
        Session = session;
        Refresh();
    }

    public TerminalSession Session { get; }

    public TerminalShellKind Kind => Session.Profile.Kind;

    public bool IsActive
    {
        get => _isActive;
        set => SetProperty(ref _isActive, value);
    }

    public bool IsRunning
    {
        get => _isRunning;
        private set => SetProperty(ref _isRunning, value);
    }

    public string Caption
    {
        get => _caption;
        private set => SetProperty(ref _caption, value);
    }

    public string ToolTip
    {
        get => _toolTip;
        private set => SetProperty(ref _toolTip, value);
    }

    public void Refresh()
    {
        IsRunning = Session.IsRunning;
        Caption = Session.Caption;
        string branch = Session.GitBranch is { } b ? $"  ⎇ {b}" : string.Empty;
        string state = Session.IsRunning ? string.Empty : Session.ExitCode is { } code ? $"  (exited {code})" : "  (not running)";
        ToolTip = $"{Session.Profile.DisplayName}\n{Session.WorkingDirectory}{branch}{state}";
    }
}
