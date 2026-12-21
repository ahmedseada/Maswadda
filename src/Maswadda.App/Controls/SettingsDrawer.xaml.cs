using System.Windows.Controls;
using System.Windows.Input;
using Maswadda.App.ViewModels;

namespace Maswadda.App.Controls;

/// <summary>Slide-over settings drawer editing all persisted <see cref="Application.Models.AppSettings"/>.</summary>
public partial class SettingsDrawer : UserControl
{
    public SettingsDrawer()
    {
        InitializeComponent();
    }

    private void OnBackdropMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is SettingsViewModel vm)
        {
            vm.Close();
            e.Handled = true;
        }
    }
}
