using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Maswadda.App.ViewModels;
using Maswadda.Application.Models;

namespace Maswadda.App;

/// <summary>Main desktop window hosting boards sidebar, toolbar, spatial canvas, preview drawer, and notification center.</summary>
public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;

    public MainWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;
        _viewModel.ThemeChanged += OnThemeChanged;
        StateChanged += OnWindowStateChanged;
        Closed += (_, _) =>
        {
            _viewModel.ThemeChanged -= OnThemeChanged;
            StateChanged -= OnWindowStateChanged;
        };
        SyncWindowChromeState();
    }

    private void OnWindowStateChanged(object? sender, EventArgs e) => SyncWindowChromeState();

    private void SyncWindowChromeState()
    {
        bool maximized = WindowState == WindowState.Maximized;
        RootChromeGrid.Margin = maximized ? new Thickness(6) : new Thickness(0);
        MaximizeRestoreButton.Content = maximized ? "❐" : "□";
    }

    private void OnMinimizeClick(object sender, RoutedEventArgs e) =>
        WindowState = WindowState.Minimized;

    private void OnMaximizeRestoreClick(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private void OnThemeChanged(object? sender, AppTheme theme)
    {
        if (System.Windows.Application.Current is App app)
        {
            app.ApplyTheme(theme);
        }
    }

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        try
        {
            bool isTypingInTextBox = Keyboard.FocusedElement is TextBoxBase;
            bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;

            if (ctrl && e.Key == Key.F)
            {
                GlobalSearchBox.Focus();
                GlobalSearchBox.SelectAll();
                e.Handled = true;
                return;
            }

            if (ctrl && e.Key == Key.N)
            {
                _viewModel.NewNoteCommand.Execute(null);
                e.Handled = true;
                return;
            }

            if (e.Key == Key.Escape)
            {
                if (isTypingInTextBox)
                {
                    Keyboard.ClearFocus();
                    CanvasControl.Focus();
                }

                _viewModel.HandleEscape();
                e.Handled = true;
                return;
            }

            if (isTypingInTextBox)
            {
                return;
            }

            if (ctrl && e.Key == Key.V)
            {
                _viewModel.PasteCommand.Execute(null);
                e.Handled = true;
            }
            else if (ctrl && e.Key == Key.A)
            {
                _viewModel.Board.SelectAllCommand.Execute(null);
                e.Handled = true;
            }
            else if (e.Key == Key.Delete)
            {
                _viewModel.Board.DeleteSelectedCommand.Execute(null);
                e.Handled = true;
            }
        }
        catch (Exception ex)
        {
            _viewModel.Notifications.ReportCrash("Keyboard Shortcut", ex);
        }
    }

    private void OnBoardRenameKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.DataContext is not BoardListItemViewModel board)
        {
            return;
        }

        if (e.Key == Key.Enter)
        {
            _viewModel.CommitRenameBoardCommand.Execute(board);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            _viewModel.CancelRenameBoardCommand.Execute(board);
            e.Handled = true;
        }
    }

    private void OnBoardRenameLostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is BoardListItemViewModel board && board.IsRenaming)
        {
            _viewModel.CommitRenameBoardCommand.Execute(board);
        }
    }
}
