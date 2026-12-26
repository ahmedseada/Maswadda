using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Maswadda.App.Terminal;

/// <summary>
/// Bottom terminal panel: tab strip (one ConPTY shell per tab), new-tab button and shell menu, the active tab's
/// working-directory badge with its git branch, and restart / clear / maximize / hide actions.
/// </summary>
public partial class IntegratedTerminalPanel : UserControl
{
    private readonly ObservableCollection<TerminalTabViewModel> _tabs = [];
    private TerminalSessionService? _service;

    public IntegratedTerminalPanel()
    {
        InitializeComponent();
        TabsList.ItemsSource = _tabs;
        TerminalView.TabSwitchRequested += OnTabSwitchRequested;
        TerminalView.SizeChanged += OnTerminalViewSizeChanged;
        TerminalView.ViewChanged += OnTerminalViewChanged;
        TerminalView.LinkClicked += (_, address) => OpenAddress(address);
    }

    /// <summary>Opens a web address from the terminal: in the browser, except in tests.</summary>
    public Action<string> OpenAddress { get; set; } = OpenInBrowser;

    public void Initialize(TerminalSessionService service)
    {
        if (_service is not null)
        {
            _service.Changed -= OnServiceChanged;
            _service.SessionStateChanged -= OnSessionStateChanged;
        }

        _service = service;
        service.Changed += OnServiceChanged;
        service.SessionStateChanged += OnSessionStateChanged;
        NewDefaultButton.ToolTip = service.DefaultProfile is { } profile
            ? $"New {profile.DisplayName} tab"
            : "No shell detected";
        SyncTabs();
    }

    public void Detach()
    {
        if (_service is not null)
        {
            _service.Changed -= OnServiceChanged;
            _service.SessionStateChanged -= OnSessionStateChanged;
            _service = null;
        }

        TerminalView.Attach(null);
    }

    /// <summary>Moves keyboard focus into the terminal once layout has run.</summary>
    public void FocusTerminal() =>
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () => TerminalView.Focus());

    /// <summary>True while the terminal surface itself (not a panel button) has keyboard focus.</summary>
    public bool IsTerminalFocused => TerminalView.IsKeyboardFocusWithin;

    private void OnServiceChanged(object? sender, EventArgs e)
    {
        if (Dispatcher.CheckAccess())
        {
            SyncTabs();
        }
        else
        {
            Dispatcher.BeginInvoke(SyncTabs);
        }
    }

    private void OnSessionStateChanged(object? sender, TerminalSession session) =>
        Dispatcher.BeginInvoke(() =>
        {
            _tabs.FirstOrDefault(t => ReferenceEquals(t.Session, session))?.Refresh();
            if (ReferenceEquals(_service?.ActiveSession, session))
            {
                UpdateBadge(session);
            }

            TerminalView.InvalidateVisual();
        });

    private void SyncTabs()
    {
        if (_service is null)
        {
            return;
        }

        IReadOnlyList<TerminalSession> sessions = _service.Sessions;
        for (int i = _tabs.Count - 1; i >= 0; i--)
        {
            if (!sessions.Contains(_tabs[i].Session))
            {
                _tabs.RemoveAt(i);
            }
        }

        for (int i = 0; i < sessions.Count; i++)
        {
            if (i < _tabs.Count && ReferenceEquals(_tabs[i].Session, sessions[i]))
            {
                continue;
            }

            TerminalTabViewModel? existing = _tabs.FirstOrDefault(t => ReferenceEquals(t.Session, sessions[i]));
            if (existing is not null)
            {
                _tabs.Move(_tabs.IndexOf(existing), i);
            }
            else
            {
                _tabs.Insert(i, new TerminalTabViewModel(sessions[i]));
            }
        }

        TerminalSession? active = _service.ActiveSession;
        foreach (TerminalTabViewModel tab in _tabs)
        {
            tab.IsActive = ReferenceEquals(tab.Session, active);
            tab.Refresh();
        }

        bool wasAttached = ReferenceEquals(TerminalView.Session, active);
        TerminalView.Attach(active);
        UpdateBadge(active);

        bool maximized = _service.IsMaximized;
        MaximizeIcon.Data = (Geometry)FindResource(maximized ? "IconRestore" : "IconMax");
        MaximizeButton.ToolTip = maximized ? "Restore Panel Size" : "Maximize Panel";

        if (active is not null && !wasAttached && _service.IsPanelOpen)
        {
            ScrollTabIntoView(active);
            FocusTerminal();
        }
    }

    private void ScrollTabIntoView(TerminalSession session)
    {
        TerminalTabViewModel? tab = _tabs.FirstOrDefault(t => ReferenceEquals(t.Session, session));
        if (tab is null)
        {
            return;
        }

        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (TabsList.ItemContainerGenerator.ContainerFromItem(tab) is FrameworkElement container)
            {
                container.BringIntoView();
            }
        });
    }

    private void UpdateBadge(TerminalSession? session)
    {
        if (session is null)
        {
            WorkDirBadge.Visibility = Visibility.Collapsed;
            return;
        }

        WorkDirBadge.Visibility = Visibility.Visible;
        WorkDirText.Text = session.WorkingDirectory;
        BranchText.Text = session.GitBranch ?? string.Empty;
        BranchChip.Visibility = session.GitBranch is null ? Visibility.Collapsed : Visibility.Visible;
        WorkDirBadge.ToolTip = session.GitBranch is null
            ? session.WorkingDirectory
            : $"{session.WorkingDirectory}\nGit branch: {session.GitBranch}";
    }

    private void OnTerminalViewSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_service is not null && TerminalView.ComputeGridSize() is { } size)
        {
            _service.DefaultGridSize = size;
        }
    }

    private void OnTerminalViewChanged(object? sender, EventArgs e)
    {
        (int top, int end, int rows) = TerminalView.ScrollState;
        TerminalScroll.Maximum = end;
        TerminalScroll.ViewportSize = rows;
        TerminalScroll.LargeChange = Math.Max(1, rows - 1);
        TerminalScroll.Value = top;
        TerminalScroll.Visibility = end > 0 ? Visibility.Visible : Visibility.Collapsed;
        ScrollToEndHost.Visibility = top < end ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnTerminalScroll(object sender, ScrollEventArgs e) => TerminalView.ScrollToLine((int)Math.Round(e.NewValue));

    /// <summary>A click beside the thumb moves a page towards it; the app's slim scroll bar has no buttons for that.</summary>
    private void OnTerminalScrollMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (TerminalScroll.Track is { Thumb.IsMouseOver: false } track)
        {
            bool up = track.ValueFromPoint(e.GetPosition(track)) < TerminalScroll.Value;
            TerminalView.ScrollToLine((int)(TerminalScroll.Value + (up ? -1 : 1) * TerminalScroll.LargeChange));
            e.Handled = true;
        }
    }

    private void OnTerminalScrollWheel(object sender, MouseWheelEventArgs e) => TerminalView.Wheel(e);

    private void OnScrollToEndClick(object sender, RoutedEventArgs e)
    {
        TerminalView.ScrollToEnd();
        FocusTerminal();
    }

    private static void OpenInBrowser(string address)
    {
        try
        {
            Process.Start(new ProcessStartInfo(address) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            // No browser to open it with.
        }
    }

    private static TerminalTabViewModel? TabFrom(object sender) =>
        (sender as FrameworkElement)?.DataContext as TerminalTabViewModel;

    private void OnTabMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (TabFrom(sender) is { } tab)
        {
            _service?.Activate(tab.Session);
            FocusTerminal();
        }
    }

    private void OnTabMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Middle && TabFrom(sender) is { } tab)
        {
            _service?.Close(tab.Session);
            e.Handled = true;
        }
    }

    private void OnCloseTabClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (TabFrom(sender) is { } tab)
        {
            _service?.Close(tab.Session);
        }
    }

    private void OnTabsMouseWheel(object sender, MouseWheelEventArgs e)
    {
        TabsScroll.ScrollToHorizontalOffset(Math.Max(0, TabsScroll.HorizontalOffset - e.Delta * 0.5));
        e.Handled = true;
    }

    private void OnTabSwitchRequested(object? sender, int delta)
    {
        if (_service is null || _service.ActiveSession is null)
        {
            return;
        }

        IReadOnlyList<TerminalSession> sessions = _service.Sessions;
        int index = sessions.ToList().IndexOf(_service.ActiveSession);
        if (index < 0 || sessions.Count < 2)
        {
            return;
        }

        _service.Activate(sessions[(index + delta + sessions.Count) % sessions.Count]);
    }

    private void OnNewDefaultClick(object sender, RoutedEventArgs e) =>
        _service?.CreateSession(workingDirectory: _service.NewTabFolder);

    private void OnShellMenuClick(object sender, RoutedEventArgs e)
    {
        if (_service is null)
        {
            return;
        }

        var menu = new ContextMenu
        {
            PlacementTarget = ShellMenuButton,
            Placement = PlacementMode.Top
        };

        string? folder = _service.NewTabFolder;
        foreach (ShellProfile profile in _service.Profiles)
        {
            var item = new MenuItem
            {
                Header = profile.DisplayName,
                ToolTip = profile.ExecutablePath,
                InputGestureText = ReferenceEquals(profile, _service.DefaultProfile) ? "default" : string.Empty
            };
            ShellProfile chosen = profile;
            item.Click += (_, _) => _service?.CreateSession(chosen, folder);
            menu.Items.Add(item);
        }

        if (_service.Profiles.Count == 0)
        {
            menu.Items.Add(new MenuItem { Header = "No shells detected", IsEnabled = false });
        }
        else
        {
            menu.Items.Add(new Separator());
            var inFolder = new MenuItem { Header = "New Tab in Folder…" };
            inFolder.Click += (_, _) => OpenInChosenFolder();
            menu.Items.Add(inFolder);
        }

        menu.IsOpen = true;
    }

    private void OpenInChosenFolder()
    {
        if (_service is null)
        {
            return;
        }

        var dialog = new OpenFolderDialog
        {
            Title = "Open a terminal in folder",
            InitialDirectory = _service.NewTabFolder ?? string.Empty
        };

        if (dialog.ShowDialog(Window.GetWindow(this)) == true && !string.IsNullOrWhiteSpace(dialog.FolderName))
        {
            _service.OpenAtFolder(dialog.FolderName);
        }
    }

    private void OnRestartClick(object sender, RoutedEventArgs e)
    {
        if (_service?.ActiveSession is { } session)
        {
            session.Restart();
            FocusTerminal();
        }
    }

    private void OnClearClick(object sender, RoutedEventArgs e)
    {
        if (_service?.ActiveSession is { } session)
        {
            session.Clear();
            FocusTerminal();
        }
    }

    private void OnMaximizeClick(object sender, RoutedEventArgs e)
    {
        _service?.ToggleMaximize();
        FocusTerminal();
    }

    private void OnHideClick(object sender, RoutedEventArgs e) => _service?.HidePanel();
}
