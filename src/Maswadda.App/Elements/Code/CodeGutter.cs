using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Maswadda.Application.Elements;

namespace Maswadda.App.Elements;

/// <summary>
/// Keeps a line-number gutter (a TextBlock) level with a code TextBox, including wrapped lines: after each text, size,
/// font or wrapping change it reads the editor's visual rows and writes <see cref="CodeGutterLayout"/>'s text into the
/// gutter (numbers on the first row of each logical line, blanks on continuation rows). Usage:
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
        WrappingDescriptor?.RemoveValueChanged(box, OnPropertyChanged);
        FontSizeDescriptor?.RemoveValueChanged(box, OnPropertyChanged);
        if (e.NewValue is TextBlock)
        {
            box.TextChanged += OnChanged;
            box.SizeChanged += OnChanged;
            box.Loaded += OnChanged;
            WrappingDescriptor?.AddValueChanged(box, OnPropertyChanged);
            FontSizeDescriptor?.AddValueChanged(box, OnPropertyChanged);
            Schedule(box);
        }
    }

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
        if (box.TextWrapping == TextWrapping.NoWrap)
        {
            gutter.Text = CodeGutterLayout.Build(text);
            return;
        }

        int rows = box.LineCount;
        if (rows <= 0)
        {
            gutter.Text = CodeGutterLayout.Build(text);
            return;
        }

        var starts = new int[rows];
        for (int row = 0; row < rows; row++)
        {
            starts[row] = box.GetCharacterIndexFromLineIndex(row);
        }

        gutter.Text = CodeGutterLayout.Build(text, starts);
    }
}
