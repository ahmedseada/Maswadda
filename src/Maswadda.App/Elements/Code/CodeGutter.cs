using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Maswadda.Application.Elements;

namespace Maswadda.App.Elements;

/// <summary>
/// Keeps a line-number gutter (a TextBlock) level with a code TextBox, including wrapped lines: after each text, size,
/// font, wrapping or scroll change it reads the rows that show and writes <see cref="CodeGutterLayout"/>'s text into the
/// gutter (numbers on the first row of each logical line, blanks on continuation rows). The box scrolls itself, so that a long
/// text is laid out only where it shows; the gutter's parent clips. Usage:
/// <c>&lt;TextBox elements:CodeGutter.Gutter="{Binding ElementName=Gutter}"/&gt;</c>.
/// </summary>
public static class CodeGutter
{
    public static readonly DependencyProperty GutterProperty = DependencyProperty.RegisterAttached(
        "Gutter", typeof(TextBlock), typeof(CodeGutter), new PropertyMetadata(null, OnGutterChanged));

    private static readonly DependencyProperty PendingProperty = DependencyProperty.RegisterAttached(
        "Pending", typeof(bool), typeof(CodeGutter), new PropertyMetadata(false));

    private static readonly DependencyPropertyDescriptor? WrappingDescriptor =
        DependencyPropertyDescriptor.FromProperty(TextBox.TextWrappingProperty, typeof(TextBox));

    private static readonly DependencyPropertyDescriptor? FontSizeDescriptor =
        DependencyPropertyDescriptor.FromProperty(Control.FontSizeProperty, typeof(TextBox));

    public static TextBlock? GetGutter(DependencyObject d) => (TextBlock?)d.GetValue(GutterProperty);

    public static void SetGutter(DependencyObject d, TextBlock? value) => d.SetValue(GutterProperty, value);

    private static void OnGutterChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBox box)
        {
            return;
        }

        box.TextChanged -= OnChanged;
        box.SizeChanged -= OnChanged;
        box.Loaded -= OnChanged;
        box.RemoveHandler(ScrollViewer.ScrollChangedEvent, OnScrolled);
        WrappingDescriptor?.RemoveValueChanged(box, OnPropertyChanged);
        FontSizeDescriptor?.RemoveValueChanged(box, OnPropertyChanged);
        if (e.NewValue is TextBlock)
        {
            box.TextChanged += OnChanged;
            box.SizeChanged += OnChanged;
            box.Loaded += OnChanged;
            box.AddHandler(ScrollViewer.ScrollChangedEvent, OnScrolled);
            WrappingDescriptor?.AddValueChanged(box, OnPropertyChanged);
            FontSizeDescriptor?.AddValueChanged(box, OnPropertyChanged);
            Schedule(box);
        }
    }

    private static readonly ScrollChangedEventHandler OnScrolled = (sender, _) =>
    {
        Update((TextBox)sender);
        Schedule((TextBox)sender); // the box may still be laying out more rows
    };

    private static void OnChanged(object sender, RoutedEventArgs e) => Schedule((TextBox)sender);

    private static void OnPropertyChanged(object? sender, EventArgs e)
    {
        if (sender is TextBox box)
        {
            Schedule(box);
        }
    }

    /// <summary>Recomputes once layout has settled (visual rows are only known after the editor measured its text).</summary>
    private static void Schedule(TextBox box)
    {
        if ((bool)box.GetValue(PendingProperty))
        {
            return;
        }

        box.SetValue(PendingProperty, true);
        box.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            box.SetValue(PendingProperty, false);
            Update(box);
        });
    }

    private static void Update(TextBox box)
    {
        if (GetGutter(box) is not { } gutter)
        {
            return;
        }

        string text = box.Text ?? string.Empty;
        List<int> starts = [];
        double top = 0;

        // By place and not by row index: WPF rounds the height of a row, so its indexes are some rows off far down in a long text.
        for (double y = 1; y < box.ViewportHeight;)
        {
            int index = box.GetCharacterIndexFromPoint(new Point(0, y), snapToText: true);
            if (index < 0 || box.GetRectFromCharacterIndex(index) is not { Height: > 0 } row || row.Bottom <= y)
            {
                break; // nothing is laid out here, or this is below the last row
            }

            int line = index == 0 ? 0 : text.LastIndexOf('\n', index - 1) + 1;
            bool startsLine = Math.Abs(box.GetRectFromCharacterIndex(line).Top - row.Top) < 1;
            if (starts.Count == 0)
            {
                top = row.Top;
            }

            starts.Add(startsLine ? line : index);
            y = row.Bottom + 1;
        }

        if (starts.Count == 0)
        {
            gutter.Text = "1";
            return;
        }

        // As wide as the last number, so that the code does not move while it is scrolled.
        int width = (LongText.WholeOf(box).AsSpan().Count('\n') + 1).ToString(CultureInfo.InvariantCulture).Length;
        gutter.Text = string.Join('\n', CodeGutterLayout.Build(text, starts).Split('\n').Select(n => n.PadLeft(width)));
        gutter.Margin = gutter.Margin with { Top = top };
    }
}
