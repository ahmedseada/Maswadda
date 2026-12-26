using System.Windows;
using System.Windows.Input;

namespace Maswadda.App.AppWindows.Export;

/// <summary>The dialog of "Export as App…". Closing it stops an export that runs.</summary>
public partial class ExportAsAppWindow : Window
{
    public ExportAsAppWindow(ExportAsAppViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        InitializeComponent();
        DataContext = viewModel;
        viewModel.CloseRequested += (_, _) => Close();
        Closed += (_, _) => viewModel.Close();
        Loaded += async (_, _) =>
        {
            await viewModel.LoadAsync(); // says itself what went wrong
            NameBox.Focus();
            NameBox.SelectAll();
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                viewModel.CancelCommand.Execute(null);
            }
        };
    }
}
