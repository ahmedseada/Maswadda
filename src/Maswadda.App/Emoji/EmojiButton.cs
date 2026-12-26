using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace Maswadda.App.Emoji;

/// <summary>
/// <c>EmojiButton.Show="True"</c> gives a text box a small button that opens Windows' emoji list, while someone types in it.
/// It hangs under the microphone (Behaviors/VoiceDictation), in room that is free already, so no text moves.
/// </summary>
public static class EmojiButton
{
    public static readonly DependencyProperty ShowProperty = DependencyProperty.RegisterAttached(
        "Show", typeof(bool), typeof(EmojiButton), new PropertyMetadata(false, OnShowChanged));

    /// <summary>On a button of a view's own: the text box it opens the list for.</summary>
    public static readonly DependencyProperty OpensProperty = DependencyProperty.RegisterAttached(
        "Opens", typeof(TextBox), typeof(EmojiButton), new PropertyMetadata(null, OnOpensChanged));

    private static readonly DependencyProperty AdornerProperty = DependencyProperty.RegisterAttached(
        "Adorner", typeof(ButtonAdorner), typeof(EmojiButton), new PropertyMetadata(null));

    public static bool GetShow(DependencyObject element) => (bool)element.GetValue(ShowProperty);

    public static void SetShow(DependencyObject element, bool value) => element.SetValue(ShowProperty, value);

    public static TextBox? GetOpens(DependencyObject element) => (TextBox?)element.GetValue(OpensProperty);

    public static void SetOpens(DependencyObject element, TextBox? value) => element.SetValue(OpensProperty, value);

    private static void OnOpensChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is Button button)
        {
            button.Click -= OnOpen;
            button.Click += OnOpen;
        }
    }

    private static void OnOpen(object sender, RoutedEventArgs e)
    {
        if (GetOpens((Button)sender) is { } box)
        {
            e.Handled = true;
            EmojiPanel.OpenFor(box);
        }
    }

    private static void OnShowChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBox box)
        {
            return;
        }

        box.GotKeyboardFocus -= OnGotFocus;
        box.LostKeyboardFocus -= OnLostFocus;
        if ((bool)e.NewValue)
        {
            box.GotKeyboardFocus += OnGotFocus;
            box.LostKeyboardFocus += OnLostFocus;
        }
        else
        {
            Remove(box);
        }
    }

    private static void OnGotFocus(object sender, KeyboardFocusChangedEventArgs e) => Add((TextBox)sender);

    private static void OnLostFocus(object sender, KeyboardFocusChangedEventArgs e) => Remove((TextBox)sender);

    /// <summary>Made only for the box that has the keyboard, so a pad full of boxes costs nothing.</summary>
    private static void Add(TextBox box)
    {
        if (box.IsReadOnly || box.GetValue(AdornerProperty) is not null || AdornerLayer.GetAdornerLayer(box) is not { } layer)
        {
            return;
        }

        var adorner = new ButtonAdorner(box, layer);
        layer.Add(adorner);
        box.SetValue(AdornerProperty, adorner);
    }

    private static void Remove(TextBox box)
    {
        if (box.GetValue(AdornerProperty) is ButtonAdorner adorner)
        {
            adorner.Layer.Remove(adorner);
            box.ClearValue(AdornerProperty);
        }
    }

    private sealed class ButtonAdorner : Adorner
    {
        private const double Side = 22;

        private readonly VisualCollection _visuals;

        public ButtonAdorner(TextBox box, AdornerLayer layer)
            : base(box)
        {
            Layer = layer;
            var face = new TextBlock { FontSize = 13 };
            EmojiText.SetText(face, "\U0001F642");
            Button = new Button { Content = face, Focusable = false, IsTabStop = false, Cursor = Cursors.Hand, ToolTip = "Emoji (Win + ;)" };
            AutomationProperties.SetName(Button, "Emoji");
            if (box.TryFindResource("VoiceMicButtonStyle") is Style style)
            {
                Button.Style = style;
            }

            Button.Click += (_, e) =>
            {
                e.Handled = true;
                EmojiPanel.OpenFor(box);
            };
            _visuals = new VisualCollection(this) { Button };
        }

        public Button Button { get; }

        public AdornerLayer Layer { get; }

        protected override int VisualChildrenCount => _visuals.Count;

        protected override Visual GetVisualChild(int index) => _visuals[index];

        protected override Size MeasureOverride(Size constraint)
        {
            Button.Measure(new Size(Side, Side));
            return base.MeasureOverride(constraint);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            var box = (TextBox)AdornedElement;
            Button.Arrange(new Rect(Math.Max(0, box.ActualWidth - Side - 3), Top(box), Side, Side));
            return finalSize;
        }

        /// <summary>Under the microphone: inside a tall box, below a one-line box, or above it where below is cut off.</summary>
        private double Top(TextBox box)
        {
            if (box.ActualHeight >= (2 * Side) + 6)
            {
                return Side + 6;
            }

            bool isCutBelow = box.TranslatePoint(new Point(0, box.ActualHeight + Side), Layer).Y > Layer.ActualHeight;
            return isCutBelow ? -Side : box.ActualHeight;
        }
    }
}
