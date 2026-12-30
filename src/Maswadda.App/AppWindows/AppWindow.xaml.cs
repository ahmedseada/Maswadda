using System.ComponentModel;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using Maswadda.App.Behaviors;
using Maswadda.App.Controls;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;

namespace Maswadda.App.AppWindows;

/// <summary>The window of one card or pad.</summary>
public partial class AppWindow : Window
{
    private readonly AppWindowsHost _host;
    private Task _identity = Task.CompletedTask;
    private bool _isClosing;
    private bool _isReady;
    private bool _isMaximized;

    internal AppWindow(AppWindowViewModel viewModel, AppWindowsHost host)
    {
        ViewModel = viewModel;
        _host = host;
        InitializeComponent();
        DataContext = viewModel;
        if (viewModel.IsPad)
        {
            PadHost.Content = Canvas = new SpatialCanvasControl { DataContext = viewModel.Board };
        }

        // Made when they are first needed: most windows never ask for them, and a window opens faster without.
        When(viewModel, nameof(AppWindowViewModel.HasToolbar), () => viewModel.HasToolbar && ToolbarHost.Child is null, () => ToolbarHost.Child = new ElementsBar());
        When(viewModel.Preview, nameof(QuickPreviewViewModel.IsOpen), () => viewModel.Preview.IsOpen && PreviewHost.Child is null, () => PreviewHost.Child = new QuickPreviewDrawer { DataContext = viewModel.Preview });
        When(viewModel.Dialog, nameof(DialogViewModel.IsOpen), () => viewModel.Dialog.IsOpen && DialogHost.Child is null, () => DialogHost.Child = new CustomDialogOverlay { DataContext = viewModel.Dialog });

        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AppWindowViewModel.Opacity) && Handle != IntPtr.Zero)
            {
                SeeThrough.Apply(Handle, viewModel.Opacity);
            }
        };
        StateChanged += (_, _) => _isMaximized = WindowState == WindowState.Maximized || (WindowState == WindowState.Minimized && _isMaximized);
        viewModel.IdentityChanged += (_, _) => ApplyIdentity();
        viewModel.CloseRequested += (_, _) => Close();
        Activated += (_, _) =>
        {
            viewModel.SelectCard();
            _ = _host.OnActivatedAsync(viewModel.Board);
        };
    }

    public AppWindowViewModel ViewModel { get; }

    /// <summary>The canvas of a pad; null for a card.</summary>
    internal SpatialCanvasControl? Canvas { get; }

    /// <summary>The part that takes the typing of this window.</summary>
    internal UIElement TypingArea => Canvas ?? (UIElement)CardView;

    /// <summary>Its last icon file is written and Windows knows its name.</summary>
    public Task IdentityApplied => _identity;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        TaskbarIdentity.Apply(Handle, ViewModel.Target); // before the taskbar shows the window
        SeeThrough.Allow(Handle, () => ViewModel.Opacity < 1);
        SeeThrough.Apply(Handle, ViewModel.Opacity);
    }

    protected override async void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_isReady || e.Cancel)
        {
            return;
        }

        e.Cancel = true;
        if (_isClosing)
        {
            return;
        }

        _isClosing = true;
        try
        {
            await ViewModel.Board.CommitTypedInAsync();
            await ViewModel.RememberPlaceAsync(PlaceNow());
        }
        catch (Exception ex)
        {
            _host.Report("Close Window", ex);
        }

        TaskbarIdentity.Clear(Handle);
        _isReady = true;
        await Dispatcher.InvokeAsync(Close); // a window cannot be closed while it is being asked
    }

    private static void When(INotifyPropertyChanged source, string property, Func<bool> isNeeded, Action make)
    {
        source.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == property)
            {
                MakeIfNeeded();
            }
        };
        MakeIfNeeded();

        void MakeIfNeeded()
        {
            if (isNeeded())
            {
                make();
            }
        }
    }

    private IntPtr Handle => new WindowInteropHelper(this).Handle;

    private AppWindowPlace PlaceNow()
    {
        Rect place = WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
        return place.IsEmpty ? new AppWindowPlace(double.NaN, 0, 0, 0, false) : new AppWindowPlace(place.X, place.Y, place.Width, place.Height, _isMaximized);
    }

    /// <summary>One after another, the newest name and icon last.</summary>
    private void ApplyIdentity() => _identity = ApplyIdentityAsync(_identity);

    private async Task ApplyIdentityAsync(Task before)
    {
        await before;
        try
        {
            string icon = await ViewModel.WriteIconAsync();
            if (!_isClosing && Handle != IntPtr.Zero)
            {
                TaskbarIdentity.Apply(Handle, ViewModel.Target, _host.Shortcuts.Program, ViewModel.Name, icon);
            }
        }
        catch (Exception ex)
        {
            _host.Report("Window Icon", ex);
        }
    }

    private void OnMenuClick(object sender, RoutedEventArgs e) => ActionMenus.Show(MenuButton, ViewModel.Menu(), PlacementMode.Bottom);

    private void OnTitleRightClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        ActionMenus.Show(TitleBar, ViewModel.Menu(), PlacementMode.MousePoint);
    }

    /// <summary>As on the pad: a click beside the editors ends the typing, a double-click runs what the card is for.</summary>
    private async void OnCardMouseDown(object sender, MouseButtonEventArgs e)
    {
        try
        {
            if (ViewModel.Card is not { } card || ElementChrome.IsInteractiveChild(e.OriginalSource as DependencyObject, CardView))
            {
                return;
            }

            if (e.ClickCount == 2)
            {
                ViewModel.SelectCard();
                card.ActivatePrimary();
                e.Handled = true;
            }
            else if (VisualTreeQueries.IsTextInput(Keyboard.FocusedElement))
            {
                Stage.Focus();
                await ViewModel.Board.CommitAllEditsAsync();
            }
        }
        catch (Exception ex)
        {
            _host.Report("Open Card", ex);
        }
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        try
        {
            if (e.Key != Key.Escape && CardWebView.HasKeyboard(e.OriginalSource))
            {
                return;
            }

            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            ModifierKeys modifiers = Keyboard.Modifiers;
            bool isTyping = VisualTreeQueries.IsTextInput(Keyboard.FocusedElement);
            bool inCardEditor = isTyping && Keyboard.FocusedElement is DependencyObject focused && ElementChrome.GetOwner(focused) is not null;
            if (key == Key.Escape && (InlineRename.TryCompleteFocused(commit: false) || Variables.VariableOffer.Dismiss() || ChatInputBox.CloseList() || (ToolbarHost.Child as ElementsBar)?.CloseOpenGroup() == true))
            {
                e.Handled = true;
            }
            else if (!ViewModel.Dialog.IsOpen && CardLinePanel.TakesKey(key, modifiers, e.IsRepeat))
            {
                e.Handled = true;
            }
            else if (FolderTreePanel.TakesKey(key, modifiers))
            {
                e.Handled = true;
            }
            else if (key == Key.Escape)
            {
                if (isTyping && !ViewModel.Dialog.IsOpen)
                {
                    Keyboard.ClearFocus();
                    (Canvas ?? (UIElement)Stage).Focus();
                }

                ViewModel.Escape();
                e.Handled = true;
            }
            else if (!ViewModel.Dialog.IsOpen)
            {
                e.Handled = ViewModel.TryRunShortcut(key, modifiers, isTyping, inCardEditor);
            }
        }
        catch (Exception ex)
        {
            _host.Report("Keyboard Shortcut", ex);
        }
    }
}
