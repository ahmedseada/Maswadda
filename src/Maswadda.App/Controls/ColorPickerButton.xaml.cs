using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Maswadda.App.Controls;

/// <summary>Compact color picker button opening a swatch + RGB + hex popup bound cleanly to any MVVM color command.</summary>
public partial class ColorPickerButton : UserControl
{
    private static readonly string[] DefaultPalette =
    [
        "#F8FAFC", "#CBD5E1", "#64748B", "#334155", "#1E293B", "#0F172A",
        "#EF4444", "#F97316", "#F59E0B", "#EAB308", "#22C55E", "#10B981",
        "#06B6D4", "#3B82F6", "#6366F1", "#8B5CF6", "#EC4899", "#F43F5E",
        "#FEF3C7", "#DBEAFE", "#DCFCE7", "#FCE7F3", "#282A36", "#312E81"
    ];

    public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(
        nameof(Label), typeof(string), typeof(ColorPickerButton), new PropertyMetadata("Pick Color"));

    public static readonly DependencyProperty SelectedColorHexProperty = DependencyProperty.Register(
        nameof(SelectedColorHex), typeof(string), typeof(ColorPickerButton),
        new PropertyMetadata(null, OnSelectedColorHexChanged));

    public static readonly DependencyProperty ApplyCommandProperty = DependencyProperty.Register(
        nameof(ApplyCommand), typeof(ICommand), typeof(ColorPickerButton), new PropertyMetadata(null));

    private bool _updatingSliders;

    public ColorPickerButton()
    {
        InitializeComponent();
        PopulateSwatches();
        SyncPreview(null);
    }

    public string Label
    {
        get => (string)GetValue(LabelProperty);
        set => SetValue(LabelProperty, value);
    }

    public string? SelectedColorHex
    {
        get => (string?)GetValue(SelectedColorHexProperty);
        set => SetValue(SelectedColorHexProperty, value);
    }

    public ICommand? ApplyCommand
    {
        get => (ICommand?)GetValue(ApplyCommandProperty);
        set => SetValue(ApplyCommandProperty, value);
    }

    private static void OnSelectedColorHexChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is ColorPickerButton picker)
        {
            picker.SyncPreview(e.NewValue as string);
        }
    }

    private void PopulateSwatches()
    {
        SwatchesGrid.Children.Clear();
        foreach (string hex in DefaultPalette)
        {
            var color = (Color)ColorConverter.ConvertFromString(hex);
            var brush = new SolidColorBrush(color);
            brush.Freeze();

            var btn = new Button
            {
                Width = 24,
                Height = 22,
                Margin = new Thickness(2),
                Padding = new Thickness(0),
                Cursor = Cursors.Hand,
                ToolTip = hex,
                Tag = hex
            };

            var template = new ControlTemplate(typeof(Button));
            var borderFactory = new FrameworkElementFactory(typeof(Border));
            borderFactory.SetValue(Border.BackgroundProperty, brush);
            borderFactory.SetValue(Border.CornerRadiusProperty, new CornerRadius(5));
            borderFactory.SetValue(Border.BorderBrushProperty, Brushes.Gray);
            borderFactory.SetValue(Border.BorderThicknessProperty, new Thickness(0.75));
            template.VisualTree = borderFactory;
            btn.Template = template;

            btn.Click += OnPresetSwatchClick;
            SwatchesGrid.Children.Add(btn);
        }
    }

    private void SyncPreview(string? hex)
    {
        if (!string.IsNullOrWhiteSpace(hex))
        {
            try
            {
                if (ColorConverter.ConvertFromString(hex) is Color c)
                {
                    var b = new SolidColorBrush(c);
                    b.Freeze();
                    PreviewSwatch.Background = b;
                    CustomColorChip.Background = b;
                    _updatingSliders = true;
                    SliderR.Value = c.R;
                    SliderG.Value = c.G;
                    SliderB.Value = c.B;
                    HexInputBox.Text = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
                    _updatingSliders = false;
                    return;
                }
            }
            catch
            {
                // Ignore invalid color string.
            }
        }

        PreviewSwatch.Background = Brushes.Transparent;
        CustomColorChip.Background = Brushes.Transparent;
        _updatingSliders = true;
        SliderR.Value = 59;
        SliderG.Value = 130;
        SliderB.Value = 246;
        HexInputBox.Text = "#3B82F6";
        _updatingSliders = false;
    }

    private void OnTriggerClick(object sender, RoutedEventArgs e)
    {
        SyncPreview(SelectedColorHex);
        PickerPopup.IsOpen = !PickerPopup.IsOpen;
    }

    private void OnPresetSwatchClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is string hex)
        {
            CommitColor(hex);
            PickerPopup.IsOpen = false;
        }
    }

    private void OnRgbSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updatingSliders || HexInputBox is null || CustomColorChip is null)
        {
            return;
        }

        byte r = (byte)SliderR.Value;
        byte g = (byte)SliderG.Value;
        byte b = (byte)SliderB.Value;
        Color color = Color.FromRgb(r, g, b);
        var brush = new SolidColorBrush(color);
        brush.Freeze();

        CustomColorChip.Background = brush;
        HexInputBox.Text = $"#{r:X2}{g:X2}{b:X2}";
    }

    private void OnApplyHexClick(object sender, RoutedEventArgs e)
    {
        CommitColor(HexInputBox.Text.Trim());
        PickerPopup.IsOpen = false;
    }

    private void OnHexBoxKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            CommitColor(HexInputBox.Text.Trim());
            PickerPopup.IsOpen = false;
            e.Handled = true;
        }
    }

    private void OnClearClick(object sender, RoutedEventArgs e)
    {
        CommitColor(string.Empty);
        PickerPopup.IsOpen = false;
    }

    private void CommitColor(string? hex)
    {
        string value = hex ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(value))
        {
            try
            {
                if (ColorConverter.ConvertFromString(value) is not Color)
                {
                    return;
                }
            }
            catch
            {
                return;
            }
        }

        if (ApplyCommand?.CanExecute(value) == true)
        {
            ApplyCommand.Execute(value);
        }
    }
}
