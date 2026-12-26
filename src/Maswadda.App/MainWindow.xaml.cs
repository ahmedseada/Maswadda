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
public partial class MainWindow : Window, AppWindows.IFullWindow
{
    private const int WmGetMinMaxInfo = 0x0024;
    private const int WmSetIcon = 0x0080;
    private const uint MonitorDefaultToNearest = 0x00000002;
    private static readonly IntPtr IconSmall = IntPtr.Zero;
    private static readonly IntPtr IconBig = new(1);

    private readonly MainViewModel _viewModel;
    private readonly TerminalPanelHost _terminalHost;
    private HwndSource? _hwndSource;
    private AppWindows.AppWindowsHost? _appWindows;
    private bool _isCloseConfirmed;
    private bool _isClosingPromptOpen;
    private IntPtr _largeIconHandle;
    private IntPtr _smallIconHandle;

    public MainWindow(MainViewModel viewModel, TerminalSessionService terminal, VoiceInputViewModel voice, CheckerViewModel checker, ValidationPanelViewModel validation, StagedWriterHostFactory stagedWriter, ClaudeCode.SendToClaudeCodeHost sendToClaudeCode)
    {
        InitializeComponent();
        Size normal = NormalSize(new Size(Width, Height), SystemParameters.WorkArea.Size);
        (Width, Height) = (normal.Width, normal.Height);
        if (LaunchShowState.RequestedMinimized())
        {
            WindowState = WindowState.Minimized; // a shortcut's "Run: Minimized" (or a minimized launch) wins over the maximized default
        }

        _viewModel = viewModel;
        DataContext = viewModel;
        CheckerPanel.DataContext = checker;
        CheckerToggleButton.DataContext = checker;
        viewModel.CommandEntryProviders.Add(checker.CommandEntries);
        _terminalHost = new TerminalPanelHost(this, terminal, TerminalPanel, TerminalRow, TerminalSplitter, TerminalToggleButton);
        terminal.DefaultFolder = () => ProjectFolders.ProjectFolderOrder.PadFolder(viewModel.Board);
        Activated += (_, _) => viewModel.ProjectFolder.Refresh(); // the branch or the folder may have changed in another program
        _terminalHost.FolderNotFound += (_, path) =>
            _viewModel.Notifications.Publish("Open in Terminal", $"Folder not found: {path}", ToastSeverity.Warning);
        ValidationDrawer.DataContext = validation;
        ValidationPanelHost.Attach(this, validation);
        viewModel.EscapeHandlers.Add(checker.CloseOnEscape);
        viewModel.EscapeHandlers.Add(() =>
        {
            bool wasOpen = validation.IsOpen;
            validation.Close();
            return wasOpen;
        });
        Action<TerminalSession> revealTerminal = session => { terminal.Activate(session); Activate(); TerminalPanel.FocusTerminal(); };
        stagedWriter.Attach(this, viewModel.Board, revealTerminal);
        sendToClaudeCode.Attach(this, viewModel.Board, revealTerminal);
        _viewModel.ThemeChanged += OnThemeChanged;
        _viewModel.ExportBoardImageRequested += OnExportBoardImageRequested;
        _viewModel.ExportStudySheetRequested += OnExportStudySheetRequested;
        InitializePadSidebar();
        InitializeVoiceInput(voice);
        Closed += (_, _) =>
        {
            _viewModel.ThemeChanged -= OnThemeChanged;
            _viewModel.ExportBoardImageRequested -= OnExportBoardImageRequested;
            _viewModel.ExportStudySheetRequested -= OnExportStudySheetRequested;
            _hwndSource?.RemoveHook(WndProc);
            ReleaseNativeIcons();
        };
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

    /// <summary>Its size when it is not maximized: clearly smaller than the screen, or Restore would seem to do nothing.</summary>
    public static Size NormalSize(Size wanted, Size screen) => new(Math.Min(wanted.Width, screen.Width * 0.8), Math.Min(wanted.Height, screen.Height * 0.8));

    /// <summary>Cards and pads that are open as apps go on when this window closes.</summary>
    internal void Attach(AppWindows.AppWindowsHost appWindows)
    {
        _appWindows = appWindows;
        appWindows.Attach(this);
        Activated += (_, _) => _ = appWindows.OnActivatedAsync(_viewModel.Board);
    }

    bool AppWindows.IFullWindow.IsOpen => IsVisible;

    void AppWindows.IFullWindow.Show()
    {
        if (_isCloseConfirmed)
        {
            return;
        }

        if (_appWindows?.IsExported == true)
        {
            _appWindows.ShowInstead();
            return;
        }

        Show();
        if (WindowState == WindowState.Minimized)
        {
            SystemCommands.RestoreWindow(this); // to maximized when it was
        }

        Activate();
    }

    async Task AppWindows.IFullWindow.EndAsync()
    {
        await _viewModel.PrepareForCloseAsync();
        _isCloseConfirmed = true;
        Close();
    }

    protected override async void OnClosing(CancelEventArgs e)
    {
        if (_isCloseConfirmed)
        {
            base.OnClosing(e);
            return;
        }

        e.Cancel = true;
        if (_appWindows?.GoesOnWithoutFullWindow == true)
        {
            await LeaveToAppWindowsAsync();
            return;
        }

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

    /// <summary>Closed for the user; it stays hidden, because what runs belongs to the app and the app goes on.</summary>
    private async Task LeaveToAppWindowsAsync()
    {
        try
        {
            if (_viewModel.IsRecording)
            {
                _viewModel.ToggleVoiceRecordingCommand.Execute(null); // nobody would see that it still records
            }

            await _viewModel.Board.CommitTypedInAsync();
            Hide();
        }
        catch (Exception ex)
        {
            _viewModel.Notifications.ReportCrash("Close Window", ex);
        }
    }

    /// <summary>
    /// Sets the icon again once the app is idle after starting. The taskbar asks for the icon when the window appears; while
    /// the app is still busy it gets no answer and keeps Windows' generic icon until a new one is set.
    /// </summary>
    public void RefreshTaskbarIconWhenIdle() =>
        Dispatcher.InvokeAsync(() =>
        {
            if (_hwndSource is { IsDisposed: false } source)
            {
                ApplyTaskbarIcon(source.Handle);
            }
        }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);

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
                    (IntPtr oldLarge, IntPtr oldSmall) = (_largeIconHandle, _smallIconHandle);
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

                    DestroyIcons(oldLarge, oldSmall);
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
        DestroyIcons(_largeIconHandle, _smallIconHandle);
        _largeIconHandle = IntPtr.Zero;
        _smallIconHandle = IntPtr.Zero;
    }

    private static void DestroyIcons(params IntPtr[] icons)
    {
        foreach (IntPtr icon in icons.Where(i => i != IntPtr.Zero))
        {
            DestroyIcon(icon);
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

            if (e.Key != Key.Escape && Elements.CardWebView.HasKeyboard(e.OriginalSource))
            {
                return;
            }

            bool isTypingInTextBox = Behaviors.VisualTreeQueries.IsTextInput(Keyboard.FocusedElement);
            bool inCardEditor = isTypingInTextBox && Keyboard.FocusedElement is DependencyObject focused && Elements.ElementChrome.GetOwner(focused) is not null;
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            ModifierKeys modifiers = Keyboard.Modifiers;

            // The Settings page owns the keyboard while it is open: only Esc (back to the board) and Ctrl+, are global.
            if (_viewModel.Settings.IsOpen && e.Key != Key.Escape && !(key == Key.OemComma && modifiers == ModifierKeys.Control))
            {
                return;
            }

            // The window sees Escape before the box does: the first one only closes the list of variables, or of cards in a chat.
            if (e.Key == Key.Escape && (Variables.VariableOffer.Dismiss() || Elements.ChatInputBox.CloseList()))
            {
                e.Handled = true;
                return;
            }

            if (Elements.FolderTreePanel.TakesKey(key, modifiers))
            {
                e.Handled = true;
                return;
            }

            // Pads sidebar keys, tab keys and Escape-cancels-rename (pads, folders, card titles) run first.
            if (TryHandlePadKeys(e))
            {
                return;
            }

            // An open group of the elements toolbar has the keyboard, so it closes before any panel.
            if (e.Key == Key.Escape && ElementsBar.CloseOpenGroup())
            {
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

            // Every other shortcut comes from the one shortcut catalog (also shown in the palette and Settings › Shortcuts).
            if (_viewModel.TryRunShortcut(key, modifiers, isTypingInTextBox, inCardEditor))
            {
                e.Handled = true;
            }
        }
        catch (Exception ex)
        {
            _viewModel.Notifications.ReportCrash("Keyboard Shortcut", ex);
        }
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
    /// <summary>The project folder's sign on the toolbar opens Pad ▾, where the folder can be changed, opened or unlinked.</summary>
    private void OnProjectFolderSignClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel.PadOptions is { } padOptions)
        {
            padOptions.IsOpen = true;
        }
    }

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
