using System.Windows;
using System.Windows.Input;
using Maswadda.Application.Services;

namespace Maswadda.App.Slides;

/// <summary>
/// The slides full screen. Next: the arrow in reading direction, Down, Space, Page Down, Enter or a click; back: the other
/// arrow, Up, Page Up or Backspace; Home and End; Escape ends it.
/// </summary>
public partial class SlideShowWindow : Window
{
    private readonly IReadOnlyList<SlideViewModel> _slides;
    private readonly bool _isRightToLeft;
    private int _at;

    public SlideShowWindow(IReadOnlyList<SlideViewModel> slides, int from = 0)
    {
        ArgumentNullException.ThrowIfNull(slides);
        ArgumentOutOfRangeException.ThrowIfZero(slides.Count);
        _slides = slides;
        _isRightToLeft = ScriptDriftGuard.IsPrimarilyArabic(string.Join('\n', slides.Select(s => $"{s.Title}\n{s.PointsText}")));
        InitializeComponent();
        GoTo(from);
    }

    public SlideViewModel Current => _slides[_at];

    /// <summary>Opens over the whole screen that <paramref name="window"/> is on.</summary>
    public void ShowOnScreenOf(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        // Its place in the middle of the other window names the screen, also when that one is maximized; Windows fills it.
        Point middle = window.PointToScreen(new Point(window.ActualWidth / 2, window.ActualHeight / 2));
        if (PresentationSource.FromVisual(window)?.CompositionTarget is { } target)
        {
            middle = target.TransformFromDevice.Transform(middle);
        }

        (Width, Height) = (200, 120);
        (Left, Top) = (middle.X - (Width / 2), middle.Y - (Height / 2));
        WindowState = WindowState.Maximized; // before it shows, so that it is laid out once
        Show();
        Activate();
        Focus();
    }

    private void GoTo(int slide)
    {
        _at = Math.Clamp(slide, 0, _slides.Count - 1);
        View.Slide = Current;
        Place.Text = $"{_at + 1} / {_slides.Count}";
    }

    private void OnClick(object sender, MouseButtonEventArgs e) => GoTo(_at + 1);

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        int? to = e.Key switch
        {
            Key.Right => _at + (_isRightToLeft ? -1 : 1),
            Key.Left => _at + (_isRightToLeft ? 1 : -1),
            Key.Down or Key.Space or Key.PageDown or Key.Enter => _at + 1,
            Key.Up or Key.PageUp or Key.Back => _at - 1,
            Key.Home => 0,
            Key.End => _slides.Count - 1,
            _ => null
        };
        if (to is { } slide)
        {
            GoTo(slide);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
    }
}
