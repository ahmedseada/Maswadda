using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Maswadda.App.ScreenTools;

/// <summary>What the user sees while the screen is recorded: a red frame outside the area, and a bar with the time and Stop.</summary>
public sealed class RecordingSign : IDisposable
{
    public const int Thickness = 3;

    private static readonly Color Red = Color.FromRgb(0xEF, 0x44, 0x44);

    private readonly ScreenShape? _frame;
    private readonly Bar _bar;

    public RecordingSign(PixelRect area, Action stop)
    {
        PixelRect screens;
        using (RealPixels pixels = RealPixels.Use())
        {
            screens = ScreenNative.AllScreens();
        }

        PixelRect outer = area.Grown(Thickness);
        _frame = new ScreenShape(outer, Red);
        _frame.ShowFrame(FrameHole(area, screens, _frame.IsLeftOut), Thickness);
        _frame.Show();
        _bar = new Bar(stop);
        _bar.ShowAt(area);
    }

    /// <summary>
    /// What the frame leaves free: the whole area. Where the area ends with the screen the frame would not be seen, so there it goes
    /// inside, if Windows keeps it out of the picture.
    /// </summary>
    public static PixelRect FrameHole(PixelRect area, PixelRect screens, bool isLeftOut)
    {
        if (!isLeftOut)
        {
            return area;
        }

        int left = area.Left <= screens.Left ? Thickness : 0;
        int top = area.Top <= screens.Top ? Thickness : 0;
        int right = area.Right >= screens.Right ? Thickness : 0;
        int bottom = area.Bottom >= screens.Bottom ? Thickness : 0;
        return new PixelRect(area.Left + left, area.Top + top, Math.Max(1, area.Width - left - right), Math.Max(1, area.Height - top - bottom));
    }

    public ScreenSign BarWindow => _bar;

    public void ShowTime(TimeSpan elapsed, TimeSpan most) => _bar.ShowTime(elapsed, most);

    public void Dispose()
    {
        _frame?.Dispose();
        _bar.Close();
    }

    public static string TimeOf(TimeSpan time) => string.Create(CultureInfo.InvariantCulture, $"{(int)time.TotalMinutes}:{time.Seconds:00}");

    private sealed class Bar : ScreenSign
    {
        private readonly TextBlock _time = new() { Foreground = Ink, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(7, 0, 0, 0) };
        private readonly TextBlock _most = new() { Foreground = Quiet, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 10, 0) };

        public Bar(Action stop)
            : this(new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10, 5, 5, 5) }, stop)
        {
        }

        private Bar(StackPanel row, Action stop)
            : base(row, new Size(220, 44), takesClicks: true)
        {
            row.Children.Add(new Ellipse { Width = 9, Height = 9, Fill = Frozen(Red), VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(_time);
            row.Children.Add(_most);
            var button = new Button
            {
                Content = "Stop", Foreground = Ink, Background = Frozen(Red), BorderThickness = new Thickness(0), Padding = new Thickness(12, 4, 12, 4), Cursor = Cursors.Hand, Focusable = false,
                Template = (ControlTemplate)System.Windows.Markup.XamlReader.Parse(
                    "<ControlTemplate xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" TargetType=\"Button\"><Border Background=\"{TemplateBinding Background}\" CornerRadius=\"4\" Padding=\"{TemplateBinding Padding}\"><ContentPresenter/></Border></ControlTemplate>")
            };
            AutomationProperties.SetName(button, "Stop recording");
            button.Click += (_, _) => stop();
            row.Children.Add(button);
            MouseLeftButtonDown += (_, e) =>
            {
                if (e.ButtonState == MouseButtonState.Pressed)
                {
                    DragMove(); // it may lie over something the user wants to use
                }
            };
        }

        public void ShowAt(PixelRect area)
        {
            ShowTime(TimeSpan.Zero, ScreenGifLimits.Default.Length);
            Show();
            PlaceAt((width, height) => ScreenPlaces.Bar(area, width, height, ScreenNative.ScreenAt(new PixelPoint(area.Left + (area.Width / 2), area.Bottom - 1), work: true), Thickness));
        }

        public void ShowTime(TimeSpan elapsed, TimeSpan most)
        {
            _time.Text = TimeOf(elapsed);
            _most.Text = "/ " + TimeOf(most);
        }
    }
}
