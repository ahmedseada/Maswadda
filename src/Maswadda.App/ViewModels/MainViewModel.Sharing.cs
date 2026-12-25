namespace Maswadda.App.ViewModels;

public sealed partial class MainViewModel
{
    /// <summary>Opens the share panel of a pad; set by the sharing host. The menus offer it only then.</summary>
    public Action<Guid>? SharePad { get; set; }

    private IReadOnlyList<SidebarAction> ShareMenu(Guid padId) =>
        SharePad is { } share ? [new SidebarAction("Share pad…", new RelayCommand(() => share(padId)))] : [];
}
