using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;

namespace Maswadda.App.Checker;

/// <summary>Slide-over Checker drawer (see <see cref="CheckerViewModel"/>).</summary>
public partial class CheckerPanel : UserControl
{
    public CheckerPanel()
    {
        InitializeComponent();
    }

    private void OnAddFolderClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not CheckerViewModel vm)
        {
            return;
        }

        var dialog = new OpenFolderDialog
        {
            Title = "Link a repo folder (read-only) for the Checker",
            Multiselect = false
        };

        if (dialog.ShowDialog(Window.GetWindow(this)) == true && !string.IsNullOrWhiteSpace(dialog.FolderName))
        {
            vm.AddLinkedFolder(dialog.FolderName);
        }
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && DataContext is CheckerViewModel { IsOpen: true } vm)
        {
            if (vm.IsBusy)
            {
                vm.CancelCommand.Execute(null);
            }
            else
            {
                vm.Close();
            }

            e.Handled = true;
        }
    }
}
