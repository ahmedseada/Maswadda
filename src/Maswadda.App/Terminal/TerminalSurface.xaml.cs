using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using Maswadda.App.Services;

namespace Maswadda.App.Terminal;

/// <summary>A terminal with its scroll bar, its button back to the end and its links: what the terminal panel and the Terminal card show.</summary>
public partial class TerminalSurface : UserControl
{
    public TerminalSurface()
    {
        InitializeComponent();
        TerminalView.ViewChanged += OnTerminalViewChanged;
        TerminalView.LinkClicked += (_, address) => OpenAddress(address);
    }

    public AnsiTerminalControl View => TerminalView;

    /// <summary>Opens a web address from the terminal: in the browser, except in tests.</summary>
    public Action<string> OpenAddress { get; set; } = Browser.Open;

    /// <summary>Moves keyboard focus into the terminal once layout has run.</summary>
    public void FocusTerminal() =>
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () => TerminalView.Focus());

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
}
