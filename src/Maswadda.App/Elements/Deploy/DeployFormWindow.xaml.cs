using System.Windows;
using System.Windows.Input;

namespace Maswadda.App.Elements;

/// <summary>The small window of the IIS view: a new website or pool, an account, or addresses.</summary>
public partial class DeployFormWindow : Window
{
    private readonly DeployFormViewModel _viewModel;

    public DeployFormWindow(DeployFormViewModel viewModel)
    {
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        InitializeComponent();
        DataContext = viewModel;
        Loaded += (_, _) => MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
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
