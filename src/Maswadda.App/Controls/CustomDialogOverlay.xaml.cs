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
                    // Enter must not take something away.
                    (vm is { IsDanger: true, ShowCancel: true } ? CancelButton : ConfirmButton).Focus();
                }
            });
        }
    }

    private void OnChoiceDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is DialogViewModel { SelectedChoice: not null } vm &&
            (e.OriginalSource as DependencyObject) is { } source && ItemsControl.ContainerFromElement(ChoiceList, source) is ListBoxItem)
        {
            vm.Confirm();
            e.Handled = true;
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
            if (vm.ConfirmCommand.CanExecute(null))
            {
                vm.Confirm();
            }

            e.Handled = true;
        }
        else if (vm.IsChoiceMode && e.Key is Key.Down or Key.Up)
        {
            vm.MoveSelection(e.Key == Key.Down ? 1 : -1);
            ChoiceList.ScrollIntoView(vm.SelectedChoice);
            e.Handled = true;
        }
    }

    /// <summary>Escape closes every kind of dialog, in every window that shows this overlay.</summary>
    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && DataContext is DialogViewModel { IsOpen: true } vm)
        {
            vm.Cancel();
            e.Handled = true;
        }
    }
}
