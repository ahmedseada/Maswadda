using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Maswadda.App.ViewModels;

namespace Maswadda.App;

/// <summary>
/// Tab strip keys and "Reveal in sidebar". Keys (also while typing, like a browser; never while the terminal has focus):
/// Ctrl+Tab / Ctrl+Shift+Tab = next / previous tab by position, Ctrl+W = close tab, Ctrl+Shift+T = reopen closed tab,
/// Ctrl+1–8 = tab 1–8, Ctrl+9 = last tab. The strip itself is Controls/PadTabStrip.
/// </summary>
public partial class MainWindow
{
    private void InitializeTabStrip()
    {
        _viewModel.PadRevealRequested += OnPadRevealRequested;
        Closed += (_, _) => _viewModel.PadRevealRequested -= OnPadRevealRequested;
    }

    /// <summary>Called from <see cref="TryHandlePadKeys"/>. Returns true when the key was a tab key.</summary>
    private bool TryHandleTabKeys(KeyEventArgs e)
    {
        ModifierKeys modifiers = Keyboard.Modifiers;
        if ((modifiers & ModifierKeys.Control) == 0 || (modifiers & ModifierKeys.Alt) != 0 ||
            _viewModel.Dialog.IsOpen || _viewModel.QuickOpen.IsOpen)
        {
            return false;
        }

        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        bool shift = (modifiers & ModifierKeys.Shift) != 0;
        (ICommand Command, object? Parameter)? action = (key, shift) switch
        {
            (Key.Tab, false) => (_viewModel.NextTabCommand, null),
            (Key.Tab, true) => (_viewModel.PreviousTabCommand, null),
            (Key.W, false) => (_viewModel.CloseActiveTabCommand, null),
            (Key.T, true) => (_viewModel.ReopenClosedTabCommand, null),
            ( >= Key.D1 and <= Key.D9, false) => (_viewModel.GoToTabCommand, key - Key.D0),
            ( >= Key.NumPad1 and <= Key.NumPad9, false) => (_viewModel.GoToTabCommand, key - Key.NumPad0),
            _ => null
        };

        if (action is not { } run)
        {
            return false;
        }

        // Leave a text box first so its edit is committed before the pad changes.
        if (Behaviors.VisualTreeQueries.IsTextInput(Keyboard.FocusedElement))
        {
            Keyboard.ClearFocus();
            CanvasControl.Focus();
        }

        RunCommand(run.Command, run.Parameter);
        e.Handled = true;
        return true;
    }

    /// <summary>Scrolls the pad's row (in its folder or PADS, not the Pinned pads copy) into view and focuses it.</summary>
    private void OnPadRevealRequested(object? sender, Guid padId) =>
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            FrameworkElement? row = FindPadRows(PadSidebar, padId)
                .OrderBy(r => r.DataContext is PadRowViewModel { Section.Kind: Maswadda.Application.Models.PadSectionKind.Pinned } ? 1 : 0)
                .FirstOrDefault();
            if (row is null)
            {
                return;
            }

            row.BringIntoView();
            row.Focus();
        });

    private static IEnumerable<FrameworkElement> FindPadRows(DependencyObject root, Guid padId)
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is FrameworkElement { Focusable: true, DataContext: PadRowViewModel row } element && row.Pad.Id == padId)
            {
                yield return element;
                continue;
            }

            foreach (FrameworkElement match in FindPadRows(child, padId))
            {
                yield return match;
            }
        }
    }
}
