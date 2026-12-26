using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;

namespace Maswadda.App.Controls;

/// <summary>
/// Reusable slide-over drawer chrome unifying header, optional banner/footer, and backdrop close handling
/// across Settings, AI Workbench, Notification Center, and Quick Preview drawers.
/// </summary>
[ContentProperty(nameof(BodyContent))]
public partial class DrawerFrame : UserControl
{
    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(DrawerFrame), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty SubtitleProperty = DependencyProperty.Register(
        nameof(Subtitle), typeof(string), typeof(DrawerFrame), new PropertyMetadata(null));

    public static readonly DependencyProperty DrawerWidthProperty = DependencyProperty.Register(
        nameof(DrawerWidth), typeof(double), typeof(DrawerFrame), new PropertyMetadata(440.0));

    public static readonly DependencyProperty CanResizeProperty = DependencyProperty.Register(
        nameof(CanResize), typeof(bool), typeof(DrawerFrame), new PropertyMetadata(false));

    private const double SmallestWidth = 340;

    public static readonly DependencyProperty IsDrawerOpenProperty = DependencyProperty.Register(
        nameof(IsDrawerOpen), typeof(bool), typeof(DrawerFrame), new PropertyMetadata(false));

    public static readonly DependencyProperty ShowBackdropProperty = DependencyProperty.Register(
        nameof(ShowBackdrop), typeof(bool), typeof(DrawerFrame), new PropertyMetadata(false));

    public static readonly DependencyProperty CloseCommandProperty = DependencyProperty.Register(
        nameof(CloseCommand), typeof(ICommand), typeof(DrawerFrame), new PropertyMetadata(null));

    public static readonly DependencyProperty HeaderActionsProperty = DependencyProperty.Register(
        nameof(HeaderActions), typeof(object), typeof(DrawerFrame), new PropertyMetadata(null));

    public static readonly DependencyProperty BannerContentProperty = DependencyProperty.Register(
        nameof(BannerContent), typeof(object), typeof(DrawerFrame), new PropertyMetadata(null));

    public static readonly DependencyProperty BodyContentProperty = DependencyProperty.Register(
        nameof(BodyContent), typeof(object), typeof(DrawerFrame), new PropertyMetadata(null));

    public static readonly DependencyProperty FooterContentProperty = DependencyProperty.Register(
        nameof(FooterContent), typeof(object), typeof(DrawerFrame), new PropertyMetadata(null));

    public DrawerFrame()
    {
        InitializeComponent();
    }

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string? Subtitle
    {
        get => (string?)GetValue(SubtitleProperty);
        set => SetValue(SubtitleProperty, value);
    }

    public double DrawerWidth
    {
        get => (double)GetValue(DrawerWidthProperty);
        set => SetValue(DrawerWidthProperty, value);
    }

    /// <summary>The left edge can be dragged, up to most of the window.</summary>
    public bool CanResize
    {
        get => (bool)GetValue(CanResizeProperty);
        set => SetValue(CanResizeProperty, value);
    }

    public bool IsDrawerOpen
    {
        get => (bool)GetValue(IsDrawerOpenProperty);
        set => SetValue(IsDrawerOpenProperty, value);
    }

    public bool ShowBackdrop
    {
        get => (bool)GetValue(ShowBackdropProperty);
        set => SetValue(ShowBackdropProperty, value);
    }

    public ICommand? CloseCommand
    {
        get => (ICommand?)GetValue(CloseCommandProperty);
        set => SetValue(CloseCommandProperty, value);
    }

    public object? HeaderActions
    {
        get => GetValue(HeaderActionsProperty);
        set => SetValue(HeaderActionsProperty, value);
    }

    public object? BannerContent
    {
        get => GetValue(BannerContentProperty);
        set => SetValue(BannerContentProperty, value);
    }

    public object? BodyContent
    {
        get => GetValue(BodyContentProperty);
        set => SetValue(BodyContentProperty, value);
    }

    public object? FooterContent
    {
        get => GetValue(FooterContentProperty);
        set => SetValue(FooterContentProperty, value);
    }

    private void OnEdgeDragged(object sender, DragDeltaEventArgs e)
    {
        double largest = (Window.GetWindow(this)?.ActualWidth ?? double.PositiveInfinity) * 0.8;
        SetCurrentValue(DrawerWidthProperty, Math.Clamp(DrawerWidth - e.HorizontalChange, SmallestWidth, Math.Max(SmallestWidth, largest)));
    }

    private void OnBackdropMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (CloseCommand?.CanExecute(null) == true)
        {
            CloseCommand.Execute(null);
            e.Handled = true;
        }
    }
}
