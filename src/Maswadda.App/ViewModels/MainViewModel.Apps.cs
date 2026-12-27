using System.Windows.Input;

namespace Maswadda.App.ViewModels;

public sealed partial class MainViewModel
{
    /// <summary>Opens a pad in a window of its own; set by the host of the app windows. The menus offer it only then.</summary>
    public Action<Guid>? OpenPadAsApp { get; set; }

    /// <summary>Asks how to make a program of its own out of a pad; set together with <see cref="OpenPadAsApp"/>.</summary>
    public Action<Guid>? ExportPadAsApp { get; set; }

    /// <summary>"Slides…" under Export ▾ and in the command palette; set by the host of the slides window.</summary>
    public ICommand? SlidesCommand { get; set => SetProperty(ref field, value); }

    private IReadOnlyList<SidebarAction> DeployMenu(Guid padId) =>
        OpenPadAsApp is { } open ? [new SidebarAction("Deploy", Children: 
        [
            new SidebarAction("Open as App", new RelayCommand(() => open(padId))),
            .. ExportPadAsApp is { } export ? (SidebarAction[])[new SidebarAction("Export as App…", new RelayCommand(() => export(padId)))] : []
        ])] : [];
}
