using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Maswadda.App.ViewModels;

namespace Maswadda.App.Controls;

/// <summary>Custom themed modal dialog overlay replacing OS message boxes.</summary>
public partial class CustomDialogOverlay : UserControl
{
    public CustomDialogOverlay()
    {
        InitializeComponent();
    }

    private void OnBackdropMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is DialogViewModel vm && vm.ShowCancel)
        {
            vm.Cancel();
            e.Handled = true;
        }
    }

    private void OnDialogVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true && DataContext is DialogViewModel vm)
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (vm.IsPromptMode)
                {
                    PromptInputBox.Focus();
                    PromptInputBox.SelectAll();
                }
                else
                {
                    ConfirmButton.Focus();
                }
            });
        }
    }

    private void OnPromptKeyDown(object sender, KeyEventArgs e)
    {
        if (DataContext is not DialogViewModel vm)
        {
            return;
        }

        if (e.Key == Key.Enter)
        {
            vm.Confirm();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            vm.Cancel();
            e.Handled = true;
        }
    }
}
