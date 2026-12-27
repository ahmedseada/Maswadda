using System.Windows;
using System.Windows.Controls;

namespace Maswadda.App.Slides;

/// <summary>One slide, as it is shown, or with boxes to change its texts.</summary>
public partial class SlideView : UserControl
{
    public static readonly DependencyProperty SlideProperty = DependencyProperty.Register(nameof(Slide), typeof(SlideViewModel), typeof(SlideView));

    public static readonly DependencyProperty IsEditableProperty = DependencyProperty.Register(nameof(IsEditable), typeof(bool), typeof(SlideView));

    public SlideView() => InitializeComponent();

    public SlideViewModel? Slide
    {
        get => (SlideViewModel?)GetValue(SlideProperty);
        set => SetValue(SlideProperty, value);
    }

    public bool IsEditable
    {
        get => (bool)GetValue(IsEditableProperty);
        set => SetValue(IsEditableProperty, value);
    }
}
