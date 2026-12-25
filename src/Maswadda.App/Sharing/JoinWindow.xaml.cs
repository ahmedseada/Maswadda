using System.Windows;

namespace Maswadda.App.Sharing;

public partial class JoinWindow : Window
{
    public JoinWindow(JoinViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        InitializeComponent();
        DataContext = viewModel;
        Loaded += (_, _) => (viewModel.Link.Length == 0 ? LinkBox : NameBox).Focus();
    }

    private void OnCancel(object sender, RoutedEventArgs e) => Close();
}
