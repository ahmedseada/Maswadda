using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace Maswadda.App.ScreenTools;

/// <summary>
/// A small dark window over everything, for a size or a time. It never takes the focus and is in no picture of the screen. Its
/// colours are its own: it lies on other programs, not on a pad. The window itself keeps one size, and what is around the content
/// is transparent: WPF stops the window's thread for a tenth of a second whenever a window changes its size.
/// </summary>
public class ScreenSign : Window
{
    protected static readonly Brush Ink = Frozen(Color.FromRgb(0xF4, 0xF4, 0xF5));
    protected static readonly Brush Quiet = Frozen(Color.FromRgb(0xA1, 0xA1, 0xAA));
    private static readonly Brush Ground = Frozen(Color.FromRgb(0x18, 0x18, 0x1B));

    private readonly bool _takesClicks;
    private readonly Border _shown;

    protected ScreenSign(UIElement content, Size most, bool takesClicks)
    {
        _takesClicks = takesClicks;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        (Width, Height) = (most.Width, most.Height);
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;
        Topmost = true;
        Background = null;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 12.5;
        UseLayoutRounding = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        WindowStartupLocation = WindowStartupLocation.Manual;
        _shown = new Border { Background = Ground, Child = content, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        Content = _shown;
    }

    /// <summary>The part of the window that is seen, in real pixels.</summary>
    public PixelRect Place
    {
        get
        {
            using RealPixels pixels = RealPixels.Use();
            _ = ScreenNative.GetWindowRect(Handle, out ScreenNative.Rect now);
            return new PixelRect(now.Left, now.Top, (int)Math.Ceiling((now.Right - now.Left) * _shown.ActualWidth / Width), (int)Math.Ceiling((now.Bottom - now.Top) * _shown.ActualHeight / Height));
        }
    }

    /// <summary>Windows leaves it out of every picture of the screen.</summary>
    public bool IsLeftOut { get; private set; }

    protected nint Handle => new WindowInteropHelper(this).Handle;

    protected static Brush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        nint style = ScreenNative.GetWindowLongPtr(Handle, -20);
        _ = ScreenNative.SetWindowLongPtr(Handle, -20, style | ScreenNative.ExNoActivate | ScreenNative.ExToolWindow | (_takesClicks ? 0 : ScreenNative.ExTransparent));
        IsLeftOut = ScreenNative.SetWindowDisplayAffinity(Handle, ScreenNative.ExcludedFromCapture);
    }

    /// <summary>Moves it to the place that <paramref name="find"/> gives for its size, all in real pixels.</summary>
    protected void PlaceAt(Func<int, int, PixelPoint> find)
    {
        UpdateLayout();
        PixelRect now = Place;
        PixelPoint at = find(now.Width, now.Height);
        using RealPixels pixels = RealPixels.Use();
        _ = ScreenNative.SetWindowPos(Handle, 0, at.X, at.Y, 0, 0, ScreenNative.NoSize | ScreenNative.NoZOrder | ScreenNative.NoActivate);
    }
}

/// <summary>The size beside the pointer.</summary>
public sealed class SizeSign : ScreenSign
{
    private readonly TextBlock _size = new() { Foreground = Ink, FontWeight = FontWeights.SemiBold };
    private readonly TextBlock _distance = new() { Foreground = Ink };
    private readonly TextBlock _hint = new() { Foreground = Quiet, FontSize = 11 };

    public SizeSign()
        : this(new StackPanel { Margin = new Thickness(9, 5, 9, 6) })
    {
    }

    private SizeSign(StackPanel lines)
        : base(lines, new Size(320, 80), takesClicks: false)
    {
        lines.Children.Add(_size);
        lines.Children.Add(_distance);
        lines.Children.Add(_hint);
    }

    public void Say(PixelPoint pointer, string? size, string? distance, string? hint)
    {
        Set(_size, size);
        Set(_distance, distance);
        Set(_hint, hint);
        if (!IsVisible)
        {
            Show();
        }

        PlaceAt((width, height) => ScreenPlaces.Beside(pointer, width, height, ScreenNative.ScreenAt(pointer, work: false)));

        static void Set(TextBlock line, string? text)
        {
            line.Text = text;
            line.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
        }
    }
}
