namespace Maswadda.App.ViewModels;

public sealed partial class MainViewModel
{
    /// <summary>Opens a pad in a window of its own; set by the host of the app windows. The menus offer it only then.</summary>
    public Action<Guid>? OpenPadAsApp { get; set; }

    private IReadOnlyList<SidebarAction> DeployMenu(Guid padId) =>
        OpenPadAsApp is { } open ? [new SidebarAction("Deploy", Children: [new SidebarAction("Open as App", new RelayCommand(() => open(padId)))])] : [];
}
