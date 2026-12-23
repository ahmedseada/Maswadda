using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using Maswadda.App.Checker;
using Maswadda.App.Services;
using Maswadda.App.StagedWriting;
using Maswadda.App.Terminal;
using Maswadda.App.Validation;
using Maswadda.App.ViewModels;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Microsoft.Win32;

namespace Maswadda.App;

/// <summary>Main desktop window hosting boards sidebar, custom toolbar, spatial canvas, drawers, and close confirmation.</summary>
public partial class MainWindow : Window
{
    private const int WmGetMinMaxInfo = 0x0024;
    private const int WmSetIcon = 0x0080;
    private const uint MonitorDefaultToNearest = 0x00000002;
    private static readonly IntPtr IconSmall = IntPtr.Zero;
    private static readonly IntPtr IconBig = new(1);

    private readonly MainViewModel _viewModel;
    private readonly TerminalPanelHost _terminalHost;
    private HwndSource? _hwndSource;
    private bool _isCloseConfirmed;
    private bool _isClosingPromptOpen;
    private IntPtr _largeIconHandle;
    private IntPtr _smallIconHandle;

    public MainWindow(MainViewModel viewModel, TerminalSessionService terminal, VoiceInputViewModel voice, CheckerViewModel checker, ValidationPanelViewModel validation, StagedWriterHostFactory stagedWriter)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;
        CheckerPanel.DataContext = checker;
        CheckerToggleButton.DataContext = checker;
        _terminalHost = new TerminalPanelHost(this, terminal, TerminalPanel, TerminalRow, TerminalSplitter, TerminalToggleButton);
        _terminalHost.FolderNotFound += (_, path) =>
            _viewModel.Notifications.Publish("Open in Terminal", $"Folder not found: {path}", ToastSeverity.Warning);
        ValidationDrawer.DataContext = validation;
        ValidationPanelHost.Attach(this, validation);
        stagedWriter.Attach(this, viewModel.Board, session => { terminal.Activate(session); Activate(); TerminalPanel.FocusTerminal(); });
        _viewModel.ThemeChanged += OnThemeChanged;
        _viewModel.ExportBoardImageRequested += OnExportBoardImageRequested;
        _viewModel.ExportStudySheetRequested += OnExportStudySheetRequested;
        StateChanged += OnWindowStateChanged;
        InitializePadSidebar();
        InitializeVoiceInput(voice);
        Closed += (_, _) =>
        {
            _viewModel.ThemeChanged -= OnThemeChanged;
            _viewModel.ExportBoardImageRequested -= OnExportBoardImageRequested;
            _viewModel.ExportStudySheetRequested -= OnExportStudySheetRequested;
            StateChanged -= OnWindowStateChanged;
            _hwndSource?.RemoveHook(WndProc);
            ReleaseNativeIcons();
        };
        SyncWindowChromeState();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
        {
            _hwndSource = HwndSource.FromHwnd(hwnd);
            _hwndSource?.AddHook(WndProc);
        }

        ApplyTaskbarIcon(hwnd);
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

    private void ApplyTaskbarIcon(IntPtr hwnd)
    {
        try
        {
            var iconUri = new Uri("pack://application:,,,/Assets/maswadda.ico", UriKind.Absolute);
            if (System.Windows.Application.GetResourceStream(iconUri)?.Stream is { } stream)
            {
                using (stream)
                {
                    var decoder = new IconBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                    BitmapFrame? bestFrame = decoder.Frames
                        .OrderBy(f => Math.Abs(f.PixelWidth - 32))
                        .FirstOrDefault();
                    if (bestFrame is not null)
                    {
                        Icon = bestFrame;
                    }
                }
            }

            string? exePath = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(exePath) && hwnd != IntPtr.Zero)
            {
                if (ExtractIconEx(exePath, 0, out IntPtr big, out IntPtr small, 1) > 0)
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

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmGetMinMaxInfo)
        {
            ApplyMonitorWorkAreaMinMax(hwnd, lParam);
            handled = true;
        }

        return IntPtr.Zero;
    }

    private static void ApplyMonitorWorkAreaMinMax(IntPtr hwnd, IntPtr lParam)
    {
        IntPtr monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        if (monitor == IntPtr.Zero)
        {
            return;
        }

        var monitorInfo = new MonitorInfo { cbSize = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(monitor, ref monitorInfo))
        {
            return;
        }

        MinMaxInfo mmi = Marshal.PtrToStructure<MinMaxInfo>(lParam);
        RectStruct rcWork = monitorInfo.rcWork;
        RectStruct rcMonitor = monitorInfo.rcMonitor;

        mmi.ptMaxPosition.X = Math.Abs(rcWork.Left - rcMonitor.Left);
        mmi.ptMaxPosition.Y = Math.Abs(rcWork.Top - rcMonitor.Top);
        mmi.ptMaxSize.X = Math.Abs(rcWork.Right - rcWork.Left);
        mmi.ptMaxSize.Y = Math.Abs(rcWork.Bottom - rcWork.Top);
        Marshal.StructureToPtr(mmi, lParam, fDeleteOld: true);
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

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr handle, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MonitorInfo lpmi);

    [StructLayout(LayoutKind.Sequential)]
    private struct PointStruct
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        public PointStruct ptReserved;
        public PointStruct ptMaxSize;
        public PointStruct ptMaxPosition;
        public PointStruct ptMinTrackSize;
        public PointStruct ptMaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RectStruct
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MonitorInfo
    {
        public int cbSize;
        public RectStruct rcMonitor;
        public RectStruct rcWork;
        public uint dwFlags;
    }

    private void OnWindowStateChanged(object? sender, EventArgs e) => SyncWindowChromeState();

    private void SyncWindowChromeState()
    {
        bool maximized = WindowState == WindowState.Maximized;
        RootChromeGrid.Margin = new Thickness(0);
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
            if (_terminalHost.HandleWindowPreviewKeyDown(e))
            {
                return;
            }

            bool isTypingInTextBox = Keyboard.FocusedElement is TextBoxBase;
            bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
            bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;

            if (ctrl && e.Key == Key.OemComma)
            {
                _viewModel.Settings.OpenSettingsCommand.Execute(null);
                e.Handled = true;
                return;
            }

            // The Settings page owns the keyboard while it is open; only Esc (back to the board) is global.
            if (_viewModel.Settings.IsOpen && e.Key != Key.Escape)
            {
                return;
            }

            // Pads sidebar keys and Escape-cancels-rename (pads, folders, card titles) run first.
            if (TryHandlePadKeys(e))
            {
                return;
            }

            if (ctrl && e.Key == Key.P)
            {
                if (shift)
                {
                    _viewModel.OpenCommandPaletteCommand.Execute(null);
                }
                else
                {
                    _viewModel.OpenQuickOpenCommand.Execute(null);
                }

                e.Handled = true;
                return;
            }

            if (ctrl && e.Key == Key.K)
            {
                _viewModel.OpenCommandPaletteCommand.Execute(null);
                e.Handled = true;
                return;
            }

            if (ctrl && e.Key == Key.F)
            {
                // WAVE2-MERGE: C2 — in an open audio/video popup Ctrl+F searches its transcript; elsewhere global search.
                if (_viewModel.Preview.BeginTranscriptSearch())
                {
                    e.Handled = true;
                    return;
                }

                GlobalSearchBox.Focus();
                GlobalSearchBox.SelectAll();
                _viewModel.ReopenSearchPopup();
                e.Handled = true;
                return;
            }

            if (ctrl && e.Key == Key.N)
            {
                _viewModel.NewNoteCommand.Execute(null);
                e.Handled = true;
                return;
            }

            if (ctrl && e.Key == Key.E)
            {
                _viewModel.ExportBoardPngCommand.Execute(null);
                e.Handled = true;
                return;
            }

            // Per-card Frame property: Frameless on/off for the selected cards (the "card.frameless" action's shortcut).
            // WAVE2-MERGE: B1 may move this into the shortcut table built from the action descriptors.
            if (ctrl && shift && e.Key == Key.B && _viewModel.Board.HasSelection)
            {
                _viewModel.Board.ToggleSelectedFramelessCommand.Execute(null);
                e.Handled = true;
                return;
            }

            if (ctrl && e.Key == Key.B)
            {
                _viewModel.ToggleSidebarCommand.Execute(null);
                e.Handled = true;
                return;
            }

            if (ctrl && (e.Key == Key.D0 || e.Key == Key.NumPad0))
            {
                _viewModel.Board.FitToContentCommand.Execute(null);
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
            else if (e.Key == Key.F2)
            {
                _viewModel.Board.RenamePrimaryCommand.Execute(null);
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

    private void OnGlobalSearchGotFocus(object sender, RoutedEventArgs e) =>
        _viewModel.ReopenSearchPopup();

    private void OnGlobalSearchMouseDown(object sender, MouseButtonEventArgs e) =>
        _viewModel.ReopenSearchPopup();

    private void OnGlobalSearchLostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            bool searchFocused = GlobalSearchBox.IsKeyboardFocusWithin || SearchResultsPopup.IsKeyboardFocusWithin || SearchResultsPopup.IsMouseOver;
            if (!searchFocused)
            {
                _viewModel.IsSearchPopupOpen = false;
            }
        });
    }

    private void OnExportMenuClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { ContextMenu: { } menu } button)
        {
            menu.PlacementTarget = button;
            menu.Placement = PlacementMode.Bottom;
            menu.DataContext = _viewModel;
            menu.IsOpen = true;
        }
    }

    private void OnPadPopupDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void OnPadPopupDrop(object sender, DragEventArgs e)
    {
        try
        {
            e.Handled = true;
            if (_viewModel.PadOptions is { } padOptions && e.Data.GetData(DataFormats.FileDrop) is string[] files)
            {
                await padOptions.UseDroppedFilesAsync(files);
            }
        }
        catch (Exception ex)
        {
            _viewModel.Notifications.ReportCrash("Drop Background Image", ex);
        }
    }

    private void OnPadDefaultsClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel.PadOptions is { } padOptions)
        {
            padOptions.IsOpen = false;
        }

        _viewModel.Settings.OpenSettingsCommand.Execute(null);
        _viewModel.Settings.ShowCategory(Settings.SettingCategory.Appearance);
    }

    // Pad ▾ › AI persona…: close the popup, then open the per-pad persona editor (L3.26).
    private void OnPadPersonaClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel.PadOptions is { } padOptions)
        {
            padOptions.IsOpen = false;
        }

        if (_viewModel.Persona?.OpenEditorCommand is { } open && open.CanExecute(null))
        {
            open.Execute(null);
        }
    }

    private void OnElementSliderLeftClick(object sender, RoutedEventArgs e) =>
        ElementsSliderScroll.ScrollToHorizontalOffset(Math.Max(0, ElementsSliderScroll.HorizontalOffset - 180));

    private void OnElementSliderRightClick(object sender, RoutedEventArgs e) =>
        ElementsSliderScroll.ScrollToHorizontalOffset(ElementsSliderScroll.HorizontalOffset + 180);

    private void OnElementSliderMouseWheel(object sender, MouseWheelEventArgs e)
    {
        ElementsSliderScroll.ScrollToHorizontalOffset(Math.Max(0, ElementsSliderScroll.HorizontalOffset - (e.Delta * 0.6)));
        e.Handled = true;
    }

    private async void OnExportBoardImageRequested(object? sender, EventArgs e)
    {
        try
        {
            var dialog = new SaveFileDialog
            {
                Title = "Export Scratchpad as PNG Image",
                Filter = "PNG Image (*.png)|*.png",
                DefaultExt = ".png",
                FileName = $"{_viewModel.Board.BoardTitle.Replace(' ', '_')}.png"
            };

            if (dialog.ShowDialog(this) != true || string.IsNullOrWhiteSpace(dialog.FileName))
            {
                return;
            }

            await CanvasPngExporter.ExportBoardToPngAsync(CanvasControl, dialog.FileName, _viewModel.ExportIncludesBackground);
            _viewModel.Notifications.Publish("Exported PNG", $"Saved scratchpad snapshot to \"{System.IO.Path.GetFileName(dialog.FileName)}\".", ToastSeverity.Success);
        }
        catch (Exception ex)
        {
            _viewModel.Notifications.ReportCrash("Export Scratchpad PNG", ex);
        }
    }

    private async void OnExportStudySheetRequested(object? sender, StudySheetPaperStyle? paperStyle)
    {
        try
        {
            var dialog = new SaveFileDialog
            {
                Title = "Export Study Sheet",
                Filter = "PNG Image (*.png)|*.png",
                DefaultExt = ".png",
                FileName = $"{_viewModel.Board.BoardTitle.Replace(' ', '_')}_StudySheet.png"
            };

            if (dialog.ShowDialog(this) != true || string.IsNullOrWhiteSpace(dialog.FileName))
            {
                return;
            }

            await _viewModel.ExportStudySheetAsync(dialog.FileName, paperStyle);
        }
        catch (Exception ex)
        {
            _viewModel.Notifications.ReportCrash("Export Study Sheet", ex);
        }
    }
}
