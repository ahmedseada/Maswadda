using System.Windows;

namespace Maswadda.App.Sharing;

/// <summary>The share panel of one pad. Closing it does not stop the sharing.</summary>
public partial class ShareWindow : Window
{
    public ShareWindow(SharePanelViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        InitializeComponent();
        DataContext = viewModel;
        Closed += (_, _) => viewModel.Dispose();
    }
}
