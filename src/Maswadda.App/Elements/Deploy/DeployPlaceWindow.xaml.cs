using System.Windows;
using System.Windows.Input;

namespace Maswadda.App.Elements;

/// <summary>Asks where a project goes, before its first deploy on a computer.</summary>
public partial class DeployPlaceWindow : Window
{
    private readonly DeployPlaceViewModel _viewModel;

    public DeployPlaceWindow(DeployPlaceViewModel viewModel)
    {
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        InitializeComponent();
        DataContext = viewModel;
        Loaded += (_, _) =>
        {
            Where.ScrollIntoView(viewModel.Where);
            MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        };
        Loaded += (_, _) => _ = viewModel.Folder?.LookAsync();
        Closed += (_, _) => Account.Clear();
    }

    private void OnOk(object sender, RoutedEventArgs e)
    {
        // A password that was wrong in any way is typed again.
        if (_viewModel.Accept(Account.Take()))
        {
            Close();
        }
    }

    private void OnCancel(object sender, RoutedEventArgs e) => Close();
}
