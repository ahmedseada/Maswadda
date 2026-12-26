using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Maswadda.App.Services;

namespace Maswadda.App.Terminal;

/// <summary>
/// Hosts the <see cref="IntegratedTerminalPanel"/> in a window: sizes its grid row (splitter, maximize/restore,
/// hide), keeps the toolbar toggle in sync, handles Ctrl+` / Ctrl+J and the <see cref="TerminalCommands"/>, and
/// closes every shell when the window closes. Keeps the window's own code-behind change to a few lines.
/// </summary>
public sealed class TerminalPanelHost : IDisposable
{
    private const double MinPanelHeight = 120;
    private const double MinCanvasHeight = 90;

    private readonly Window _window;
    private readonly TerminalSessionService _service;
    private readonly IntegratedTerminalPanel _panel;
    private readonly RowDefinition _row;
    private readonly GridSplitter _splitter;
    private readonly ToggleButton? _toggleButton;
    private readonly CommandBinding _openFolderBinding;
    private readonly CommandBinding _toggleBinding;
    private bool _disposed;
    private bool _syncingToggle;

    public TerminalPanelHost(
        Window window,
        TerminalSessionService service,
        IntegratedTerminalPanel panel,
        RowDefinition terminalRow,
        GridSplitter splitter,
        ToggleButton? toggleButton = null)
    {
        _window = window;
        _service = service;
        _panel = panel;
        _row = terminalRow;
        _splitter = splitter;
        _toggleButton = toggleButton;

        _panel.Initialize(service);
        _service.Changed += OnServiceChanged;
        _splitter.DragCompleted += OnSplitterDragCompleted;
        _window.SizeChanged += OnWindowSizeChanged;
        _window.Closed += OnWindowClosed;
        if (_toggleButton is not null)
        {
            // Checked/Unchecked (not Click) so keyboard, mouse and UI Automation toggling all work.
            _toggleButton.Checked += OnToggleButtonChanged;
            _toggleButton.Unchecked += OnToggleButtonChanged;
        }

        _openFolderBinding = new CommandBinding(TerminalCommands.OpenFolder, OnOpenFolderExecuted);
        _toggleBinding = new CommandBinding(TerminalCommands.TogglePanel, (_, e) =>
        {
            TogglePanel();
            e.Handled = true;
        });
        _window.CommandBindings.Add(_openFolderBinding);
        _window.CommandBindings.Add(_toggleBinding);

        RefreshLayout();
    }

    /// <summary>
    /// Call first from the window's PreviewKeyDown. Handles Ctrl+` and, outside the terminal, Ctrl+J (inside it that is
    /// "new line" for many programs), and returns true when the key must
    /// not reach the window's own shortcuts because it belongs to the focused terminal (letters, Ctrl+V, Delete...).
    /// </summary>
    public bool HandleWindowPreviewKeyDown(KeyEventArgs e)
    {
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        ModifierKeys modifiers = Keyboard.Modifiers;
        bool inTerminal = _panel.IsVisible && _panel.IsTerminalFocused;
        if (!inTerminal && Keyboard.FocusedElement is AnsiTerminalControl)
        {
            return true; // the terminal of a card, which has Ctrl+` too: it gives the keyboard back to the pad
        }

        if ((modifiers & ModifierKeys.Control) != 0 && (modifiers & (ModifierKeys.Alt | ModifierKeys.Shift)) == 0 &&
            (key == Key.Oem3 || key == Key.J && !inTerminal))
        {
            TogglePanel();
            e.Handled = true;
            return true;
        }

        return inTerminal;
    }

    public void TogglePanel()
    {
        bool opening = !_service.IsPanelOpen;
        _service.TogglePanel();
        if (opening)
        {
            _panel.FocusTerminal();
        }
        else if (_panel.IsTerminalFocused)
        {
            Keyboard.ClearFocus();
        }
    }

    /// <summary>Opens a new tab in a folder; a missing folder is reported instead of silently opening home.</summary>
    public bool OpenFolder(string? path)
    {
        string? trimmed = path?.Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(trimmed) || !(QuickDisk.FolderExists(trimmed) || QuickDisk.FileExists(trimmed)))
        {
            return false;
        }

        _service.OpenAtFolder(trimmed);
        _panel.FocusTerminal();
        return true;
    }

    /// <summary>Raised when an "Open in Terminal" target folder does not exist (argument: the path).</summary>
    public event EventHandler<string>? FolderNotFound;

    private void OnOpenFolderExecuted(object sender, ExecutedRoutedEventArgs e)
    {
        string? path = e.Parameter as string;
        if (!OpenFolder(path))
        {
            FolderNotFound?.Invoke(this, path ?? string.Empty);
        }

        e.Handled = true;
    }

    private void OnToggleButtonChanged(object sender, RoutedEventArgs e)
    {
        if (_syncingToggle || _toggleButton is null)
        {
            return;
        }

        bool wantOpen = _toggleButton.IsChecked == true;
        if (wantOpen != _service.IsPanelOpen)
        {
            TogglePanel();
        }

        RefreshLayout();
    }

    private void OnServiceChanged(object? sender, EventArgs e)
    {
        if (_window.Dispatcher.CheckAccess())
        {
            RefreshLayout();
        }
        else
        {
            _window.Dispatcher.BeginInvoke(RefreshLayout);
        }
    }

    private void OnWindowSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_service.IsPanelOpen)
        {
            RefreshLayout();
        }
    }

    private void OnSplitterDragCompleted(object sender, DragCompletedEventArgs e)
    {
        if (!_service.IsMaximized && _row.ActualHeight > 0)
        {
            _service.PanelHeight = Math.Max(MinPanelHeight, Math.Round(_row.ActualHeight));
        }
    }

    private void RefreshLayout()
    {
        if (_disposed)
        {
            return;
        }

        bool open = _service.IsPanelOpen && _service.Sessions.Count > 0;
        if (_toggleButton is not null && _toggleButton.IsChecked != open)
        {
            _syncingToggle = true;
            try
            {
                _toggleButton.IsChecked = open;
            }
            finally
            {
                _syncingToggle = false;
            }
        }

        if (!open)
        {
            _panel.Visibility = Visibility.Collapsed;
            _splitter.Visibility = Visibility.Collapsed;
            _row.MinHeight = 0;
            _row.MaxHeight = double.PositiveInfinity;
            _row.Height = new GridLength(0);
            return;
        }

        _panel.Visibility = Visibility.Visible;
        double available = AvailableHeight();
        if (_service.IsMaximized)
        {
            _splitter.Visibility = Visibility.Collapsed;
            double height = Math.Max(MinPanelHeight, available - MinCanvasHeight / 2);
            _row.MinHeight = 0;
            _row.MaxHeight = double.PositiveInfinity;
            _row.Height = new GridLength(height);
        }
        else
        {
            _splitter.Visibility = Visibility.Visible;
            double max = Math.Max(MinPanelHeight, available - MinCanvasHeight);
            _row.MinHeight = Math.Min(MinPanelHeight, max);
            _row.MaxHeight = max;
            _row.Height = new GridLength(Math.Clamp(_service.PanelHeight, _row.MinHeight, max));
        }
    }

    /// <summary>Height shared by the canvas and the terminal: the hosting grid minus its other fixed rows.</summary>
    private double AvailableHeight()
    {
        if (_panel.Parent is not Grid grid || grid.ActualHeight <= 0)
        {
            return Math.Max(400, _window.ActualHeight - 160);
        }

        double other = 0;
        int terminalIndex = grid.RowDefinitions.IndexOf(_row);
        for (int i = 0; i < grid.RowDefinitions.Count; i++)
        {
            RowDefinition definition = grid.RowDefinitions[i];
            if (i != terminalIndex && !definition.Height.IsStar)
            {
                other += definition.ActualHeight;
            }
        }

        return Math.Max(MinPanelHeight + MinCanvasHeight, grid.ActualHeight - other);
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        // End every shell (and everything started in it) now, not only when the app's container is disposed.
        _service.CloseAll();
        Dispose();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _service.Changed -= OnServiceChanged;
        _splitter.DragCompleted -= OnSplitterDragCompleted;
        _window.SizeChanged -= OnWindowSizeChanged;
        _window.Closed -= OnWindowClosed;
        if (_toggleButton is not null)
        {
            _toggleButton.Checked -= OnToggleButtonChanged;
            _toggleButton.Unchecked -= OnToggleButtonChanged;
        }

        _window.CommandBindings.Remove(_openFolderBinding);
        _window.CommandBindings.Remove(_toggleBinding);
        _panel.Detach();
    }
}
