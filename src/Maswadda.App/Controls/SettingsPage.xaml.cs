using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Maswadda.App.ViewModels;

namespace Maswadda.App.Controls;

/// <summary>Full-page Settings view (replaces the old side drawer). Rows come from the generic setting row templates.</summary>
public partial class SettingsPage : UserControl
{
    public SettingsPage()
    {
        InitializeComponent();
    }

    private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true)
        {
            // Ready to type a search right after Ctrl+, or the gear.
            Dispatcher.BeginInvoke(() =>
            {
                SearchBox.Focus();
                SearchBox.SelectAll();
            });
        }
    }

    private void OnCategoryClicked(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is SettingsViewModel vm && vm.IsSearching)
        {
            vm.SearchText = string.Empty;
        }

        RowsScroll.ScrollToTop();
    }
}
