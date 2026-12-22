using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using Maswadda.App.ViewModels;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;

namespace Maswadda.App;

/// <summary>Main desktop window hosting boards sidebar, custom toolbar, spatial canvas, drawers, and close confirmation.</summary>
public partial class MainWindow : Window
{
    private const int WmSetIcon = 0x0080;
    private static readonly IntPtr IconSmall = IntPtr.Zero;
    private static readonly IntPtr IconBig = new(1);

    private readonly MainViewModel _viewModel;
    private bool _isCloseConfirmed;
    private bool _isClosingPromptOpen;
    private IntPtr _largeIconHandle;
    private IntPtr _smallIconHandle;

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
            ReleaseNativeIcons();
        };
        SyncWindowChromeState();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        ApplyTaskbarIcon();
    }

    protected override async void OnClosing(CancelEventArgs e)
    {
        if (_isCloseConfirmed)
        {
            base.OnClosing(e);
            return;
        }

        e.Cancel = true;
        if (_isClosingPromptOpen)
        {
            return;
        }

        _isClosingPromptOpen = true;
        try
        {
            string message = _viewModel.IsRecording
                ? "A voice note recording is currently in progress. Stop recording, save your board, and exit Maswadda?"
                : "Are you sure you want to close Maswadda? All board positions and notes are saved locally.";

            bool confirmed = await _viewModel.Dialog.ConfirmAsync(
                "Exit Maswadda",
                message,
                confirmLabel: "Exit",
                cancelLabel: "Stay",
                tone: _viewModel.IsRecording ? DialogTone.Danger : DialogTone.Warning);

            if (confirmed)
            {
                await _viewModel.PrepareForCloseAsync();
                _isCloseConfirmed = true;
                Close();
            }
        }
        catch (Exception ex)
        {
            _viewModel.Notifications.ReportCrash("Close Application", ex);
        }
        finally
        {
            _isClosingPromptOpen = false;
        }
    }

    private void ApplyTaskbarIcon()
    {
        try
        {
            var iconUri = new Uri("pack://application:,,,/Assets/maswadda.ico", UriKind.Absolute);
            if (System.Windows.Application.GetResourceStream(iconUri)?.Stream is { } stream)
            {
                using (stream)
                {
                    BitmapFrame frame = BitmapFrame.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                    Icon = frame;
                }
            }

            string? exePath = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(exePath))
            {
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd != IntPtr.Zero && ExtractIconEx(exePath, 0, out IntPtr big, out IntPtr small, 1) > 0)
                {
                    _largeIconHandle = big;
                    _smallIconHandle = small;
                    if (big != IntPtr.Zero)
                    {
                        SendMessage(hwnd, WmSetIcon, IconBig, big);
                    }

                    if (small != IntPtr.Zero)
                    {
                        SendMessage(hwnd, WmSetIcon, IconSmall, small);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _viewModel.Notifications.Publish("Taskbar Icon", $"Could not apply native window icon: {ex.Message}", ToastSeverity.Warning);
        }
    }

    private void ReleaseNativeIcons()
    {
        if (_largeIconHandle != IntPtr.Zero)
        {
            DestroyIcon(_largeIconHandle);
            _largeIconHandle = IntPtr.Zero;
        }

        if (_smallIconHandle != IntPtr.Zero)
        {
            DestroyIcon(_smallIconHandle);
            _smallIconHandle = IntPtr.Zero;
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ExtractIconEx(string lpszFile, int nIconIndex, out IntPtr phiconLarge, out IntPtr phiconSmall, uint nIcons);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    private void OnWindowStateChanged(object? sender, EventArgs e) => SyncWindowChromeState();

    private void SyncWindowChromeState()
    {
        bool maximized = WindowState == WindowState.Maximized;
        RootChromeGrid.Margin = maximized ? new Thickness(7) : new Thickness(0);
        MaximizeRestoreIcon.Data = (System.Windows.Media.Geometry)FindResource(maximized ? "IconRestore" : "IconMax");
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
