using System.Collections.Specialized;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Maswadda.App.Actions;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Microsoft.Win32;

namespace Maswadda.App.Elements;

/// <summary>Ink: freehand drawing with pens, a highlighter and an eraser.</summary>
public sealed class InkElementDefinition : ElementDefinition
{
    public override CanvasItemType Type => CanvasItemType.Ink;
    public override string DisplayName => "Ink";
    public override string Description => "Freehand drawing: pen colours and sizes, highlighter, eraser; export PNG or SVG";
    public override string BadgeColor => "#7C3AED";
    public override string IconKey => "IconElementInk";
    public override ElementCategory Category => ElementCategory.Tools;
    public override int SliderOrder => 30;
    public override Size DefaultSize => new(420, 320);
    public override ElementCapabilities Capabilities => ElementCapabilities.None;
    public override string? ResourceDictionaryPath => "Elements/Ink/InkElement.xaml";

    public override IPersistedElementCore? LoadCore(string? storedText) => InkElementCore.Load(storedText);

    protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) =>
        new InkElementViewModel(this, model, services);
}

/// <summary>
/// Ink element: a WPF <see cref="StrokeCollection"/> mirrored into <see cref="InkElementCore"/> strokes. Drawing appends
/// strokes, the eraser removes whole strokes it touches (<see cref="InkElementCore.EraseAt"/>), Clear can be undone until
/// the next stroke, and every change is saved. The card and the popup draw on the same strokes.
/// </summary>
public sealed class InkElementViewModel : CanvasItemViewModel
{
    public const double EraserRadius = 8;

    private StrokeCollection _strokes = [];
    private DrawingAttributes _drawingAttributes = new();
    private IReadOnlyList<InkStrokeData>? _lastCleared;
    private bool _syncing;

    public InkElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
        Action<Exception> onError = ex => Notifications.ReportCrash("Ink", ex);
        SelectPenCommand = new AsyncRelayCommand<string>(c => ChangeToolAsync(() => Ink.SetPen(c ?? Ink.Data.PenColor, Ink.Data.PenThickness)), onError: onError);
        SelectHighlighterCommand = new AsyncRelayCommand<string>(c => ChangeToolAsync(() => Ink.SetHighlighter(c ?? Ink.Data.HighlighterColor, Ink.Data.HighlighterThickness)), onError: onError);
        SelectEraserCommand = new AsyncRelayCommand(() => ChangeToolAsync(() => Ink.SelectTool(InkTool.Eraser)), onError: onError);
        SetThicknessCommand = new AsyncRelayCommand<object>(SetThicknessAsync, onError: onError);
        ClearCommand = new AsyncRelayCommand(ClearAsync, () => !Ink.IsEmpty, onError: onError);
        UndoClearCommand = new AsyncRelayCommand(UndoClearAsync, () => _lastCleared is not null, onError: onError);
        ExportPngCommand = new RelayCommand(() => Export(png: true), () => !Ink.IsEmpty, onError);
        ExportSvgCommand = new RelayCommand(() => Export(png: false), () => !Ink.IsEmpty, onError);
        EndEraseCommand = new AsyncRelayCommand(CommitEditsAsync, onError: onError, allowReentrancy: true);
    }

    public ICommand SelectPenCommand { get; }
    public ICommand SelectHighlighterCommand { get; }
    public ICommand SelectEraserCommand { get; }

    /// <summary>Sets the pen (or highlighter) thickness (parameter: a number).</summary>
    public ICommand SetThicknessCommand { get; }

    public ICommand ClearCommand { get; }
    public ICommand UndoClearCommand { get; }
    public ICommand ExportPngCommand { get; }
    public ICommand ExportSvgCommand { get; }

    /// <summary>Saves after an eraser gesture (the surface calls it on mouse up).</summary>
    public ICommand EndEraseCommand { get; }

    private InkElementCore Ink => (InkElementCore)PersistedCore!;

    /// <summary>The strokes drawn on the card and in the popup (same instance).</summary>
    public StrokeCollection Strokes
    {
        get => _strokes;
        private set
        {
            if (ReferenceEquals(_strokes, value))
            {
                return;
            }

            _strokes.StrokesChanged -= OnStrokesChanged;
            _strokes = value;
            _strokes.StrokesChanged += OnStrokesChanged;
            OnPropertyChanged();
        }
    }

    /// <summary>Attributes for the next stroke (current pen or highlighter).</summary>
    public DrawingAttributes DrawingAttributes
    {
        get => _drawingAttributes;
        private set => SetProperty(ref _drawingAttributes, value);
    }

    public InkTool Tool => Ink.Tool;
    public bool IsPen => Ink.Tool == InkTool.Pen;
    public bool IsHighlighter => Ink.Tool == InkTool.Highlighter;
    public bool IsEraser => Ink.Tool == InkTool.Eraser;

    /// <summary>InkCanvas mode: inking for pen/highlighter; the eraser is handled by <see cref="InkSurfaceBehaviors"/>.</summary>
    public InkCanvasEditingMode EditingMode => IsEraser ? InkCanvasEditingMode.None : InkCanvasEditingMode.Ink;

    public IReadOnlyList<string> PenColors => InkElementCore.PenColors;
    public IReadOnlyList<string> HighlighterColors => InkElementCore.HighlighterColors;
    public IReadOnlyList<double> PenThicknesses => InkElementCore.PenThicknesses;

    public string PenColor => Ink.Data.PenColor;
    public string HighlighterColor => Ink.Data.HighlighterColor;
    public double PenThickness => Ink.Data.PenThickness;

    public bool IsEmpty => Ink.IsEmpty;
    public bool CanUndoClear => _lastCleared is not null;
    public int StrokeCount => Ink.Strokes.Count;
    public string Summary => Ink.ToPlainText();

    /// <summary>Removes every stroke within <see cref="EraserRadius"/> of <paramref name="point"/>; returns how many.</summary>
    public int EraseAt(InkPoint point, double radius = EraserRadius)
    {
        int removed = Ink.EraseAt(point, radius);
        if (removed > 0)
        {
            _lastCleared = null;
            RebuildStrokes();
            NotifyDrawingChanged();
        }

        return removed;
    }

    /// <summary>The drawing as SVG at its own size plus a margin (background: the card colour, if any).</summary>
    public string ToSvg()
    {
        (double width, double height) = ExportSize();
        return Ink.ToSvg(width, height, HasCustomBackground ? BackgroundColor : null);
    }

    /// <summary>The drawing as PNG bytes (2× pixels; card colour or white behind it).</summary>
    public byte[] ToPng()
    {
        (double width, double height) = ExportSize();
        const double scale = 2;
        DrawingVisual visual = new();
        using (DrawingContext dc = visual.RenderOpen())
        {
            Color background = ColorValue.TryParse(BackgroundColor, out ColorValue bg) ? Color.FromRgb(bg.R, bg.G, bg.B) : Colors.White;
            dc.DrawRectangle(new SolidColorBrush(background), null, new Rect(0, 0, width, height));
            BuildStrokes(Ink.Strokes).Draw(dc);
        }

        RenderTargetBitmap bitmap = new((int)Math.Ceiling(width * scale), (int)Math.Ceiling(height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        PngBitmapEncoder encoder = new();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using MemoryStream stream = new();
        encoder.Save(stream);
        return stream.ToArray();
    }

    protected override void LoadElementData()
    {
        RebuildStrokes();
        NotifyToolChanged();
        NotifyDrawingChanged();
    }

    protected override void OnTextContentChanged()
    {
        base.OnTextContentChanged();
        RebuildStrokes();
        NotifyToolChanged();
        NotifyDrawingChanged();
    }

    public override ActionDescriptor? GetPrimaryAction(ElementActionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return new ActionDescriptor("card.preview", "Quick Preview", context.Board.PreviewPrimaryCommand);
    }

    protected override void ContributeActions(ActionList actions, ElementActionContext context)
    {
        base.ContributeActions(actions, context);
        actions.Add("ink.clear", "Clear Drawing", ClearCommand, ActionGroups.Element, 0, ActionPlacement.ContextMenu | ActionPlacement.CommandPalette,
            toolTip: "Remove every stroke (Undo appears on the card until you draw again)");
        actions.Add(new ActionDescriptor("ink.export", "Export Drawing")
        {
            Group = ActionGroups.Element,
            Order = 10,
            Placement = ActionPlacement.ContextMenu | ActionPlacement.Popover | ActionPlacement.CommandPalette,
            Children =
            [
                new ActionDescriptor("ink.export.png", "Export as PNG…", ExportPngCommand),
                new ActionDescriptor("ink.export.svg", "Export as SVG…", ExportSvgCommand)
            ]
        });
    }

    protected override void OnDisposing()
    {
        _strokes.StrokesChanged -= OnStrokesChanged;
        base.OnDisposing();
    }

    private void OnStrokesChanged(object? sender, StrokeCollectionChangedEventArgs e)
    {
        if (_syncing)
        {
            return;
        }

        if (e.Removed.Count > 0)
        {
            Ink.ReplaceStrokes(_strokes.Select(ToData).OfType<InkStrokeData>());
        }
        else
        {
            foreach (Stroke stroke in e.Added)
            {
                DrawingAttributes a = stroke.DrawingAttributes;
                Ink.AddStroke(
                    stroke.StylusPoints.Select(p => new InkPoint(p.X, p.Y)),
                    ToHex(a.Color),
                    a.Width,
                    a.IsHighlighter);
            }
        }

        _lastCleared = null;
        NotifyDrawingChanged();
        _ = CommitEditsAsync();
    }

    private async Task ChangeToolAsync(Action change)
    {
        change();
        NotifyToolChanged();
        await CommitEditsAsync();
    }

    private async Task SetThicknessAsync(object? parameter)
    {
        double thickness = parameter switch
        {
            double d => d,
            string s when double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) => parsed,
            _ => double.NaN
        };

        if (!double.IsFinite(thickness))
        {
            return;
        }

        if (IsHighlighter)
        {
            Ink.SetHighlighter(Ink.Data.HighlighterColor, thickness * 4);
        }
        else
        {
            Ink.SetPen(Ink.Data.PenColor, thickness);
        }

        NotifyToolChanged();
        await CommitEditsAsync();
    }

    private async Task ClearAsync()
    {
        if (Ink.IsEmpty)
        {
            return;
        }

        _lastCleared = Ink.Strokes;
        Ink.Clear();
        RebuildStrokes();
        NotifyDrawingChanged();
        await CommitEditsAsync();
    }

    private async Task UndoClearAsync()
    {
        if (_lastCleared is null)
        {
            return;
        }

        Ink.ReplaceStrokes(_lastCleared);
        _lastCleared = null;
        RebuildStrokes();
        NotifyDrawingChanged();
        await CommitEditsAsync();
    }

    private void Export(bool png)
    {
        SaveFileDialog dialog = new()
        {
            Title = png ? "Export drawing as PNG" : "Export drawing as SVG",
            Filter = png ? "PNG image (*.png)|*.png" : "SVG image (*.svg)|*.svg",
            FileName = SafeFileName.Create(Title, "drawing", png ? ".png" : ".svg"),
            AddExtension = true,
            OverwritePrompt = true
        };

        if (dialog.ShowDialog() != true)
        {
            return;
        }

        if (png)
        {
            File.WriteAllBytes(dialog.FileName, ToPng());
        }
        else
        {
            File.WriteAllText(dialog.FileName, ToSvg());
        }

        Notifications.Publish("Drawing exported", Path.GetFileName(dialog.FileName), Maswadda.Application.Ports.ToastSeverity.Success);
    }

    private (double Width, double Height) ExportSize()
    {
        const double margin = 16;
        (double X, double Y, double Width, double Height)? bounds = Ink.GetBounds();
        double width = Math.Max(Width, bounds is { } b ? b.X + b.Width + margin : 0);
        double height = Math.Max(Height, bounds is { } c ? c.Y + c.Height + margin : 0);
        return (Math.Max(32, width), Math.Max(32, height));
    }

    private void RebuildStrokes()
    {
        if (PersistedCore is not InkElementCore ink)
        {
            return;
        }

        _syncing = true;
        try
        {
            Strokes = BuildStrokes(ink.Strokes);
        }
        finally
        {
            _syncing = false;
        }
    }

    private static StrokeCollection BuildStrokes(IEnumerable<InkStrokeData> strokes)
    {
        StrokeCollection collection = [];
        foreach (InkStrokeData data in strokes)
        {
            if (data.PointCount == 0)
            {
                continue;
            }

            StylusPointCollection points = new(data.EnumeratePoints().Select(p => new StylusPoint(p.X, p.Y)));
            collection.Add(new Stroke(points, CreateAttributes(data.Color, data.Thickness, data.IsHighlighter)));
        }

        return collection;
    }

    private static DrawingAttributes CreateAttributes(string hex, double thickness, bool highlighter) => new()
    {
        Color = ToColor(hex, highlighter),
        Width = thickness,
        Height = thickness,
        IsHighlighter = highlighter,
        FitToCurve = true,
        StylusTip = highlighter ? StylusTip.Rectangle : StylusTip.Ellipse,
        IgnorePressure = true
    };

    private static InkStrokeData? ToData(Stroke stroke)
    {
        if (stroke.StylusPoints.Count == 0)
        {
            return null;
        }

        return new InkStrokeData
        {
            Color = ToHex(stroke.DrawingAttributes.Color),
            Thickness = stroke.DrawingAttributes.Width,
            IsHighlighter = stroke.DrawingAttributes.IsHighlighter,
            Points = stroke.StylusPoints.SelectMany(p => new[] { Math.Round(p.X, 1), Math.Round(p.Y, 1) }).ToList()
        };
    }

    private static Color ToColor(string hex, bool highlighter)
    {
        if (ColorValue.TryParse(hex, out ColorValue value))
        {
            return Color.FromRgb(value.R, value.G, value.B);
        }

        return highlighter ? Colors.Yellow : Colors.Black;
    }

    private static string ToHex(Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    private void NotifyToolChanged()
    {
        bool highlighter = Ink.Tool == InkTool.Highlighter;
        DrawingAttributes = CreateAttributes(
            highlighter ? Ink.Data.HighlighterColor : Ink.Data.PenColor,
            highlighter ? Ink.Data.HighlighterThickness : Ink.Data.PenThickness,
            highlighter);
        OnPropertyChanged(nameof(Tool));
        OnPropertyChanged(nameof(IsPen));
        OnPropertyChanged(nameof(IsHighlighter));
        OnPropertyChanged(nameof(IsEraser));
        OnPropertyChanged(nameof(EditingMode));
        OnPropertyChanged(nameof(PenColor));
        OnPropertyChanged(nameof(HighlighterColor));
        OnPropertyChanged(nameof(PenThickness));
    }

    private void NotifyDrawingChanged()
    {
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(CanUndoClear));
        OnPropertyChanged(nameof(StrokeCount));
        OnPropertyChanged(nameof(Summary));
        (ClearCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
        (UndoClearCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
        (ExportPngCommand as RelayCommand)?.NotifyCanExecuteChanged();
        (ExportSvgCommand as RelayCommand)?.NotifyCanExecuteChanged();
    }
}

/// <summary>
/// Pointer handling of the Ink surface (no code-behind in templates): presses on the surface never start a card drag,
/// and in eraser mode dragging erases whole strokes through <see cref="InkElementViewModel.EraseAt"/>.
/// </summary>
public static class InkSurfaceBehaviors
{
    public static readonly DependencyProperty IsInkSurfaceProperty = DependencyProperty.RegisterAttached(
        "IsInkSurface", typeof(bool), typeof(InkSurfaceBehaviors), new PropertyMetadata(false, OnIsInkSurfaceChanged));

    public static bool GetIsInkSurface(DependencyObject d) => (bool)d.GetValue(IsInkSurfaceProperty);

    public static void SetIsInkSurface(DependencyObject d, bool value) => d.SetValue(IsInkSurfaceProperty, value);

    private static void OnIsInkSurfaceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not InkCanvas canvas)
        {
            return;
        }

        canvas.RemoveHandler(UIElement.MouseLeftButtonDownEvent, (MouseButtonEventHandler)OnMouseDown);
        canvas.PreviewMouseLeftButtonDown -= OnPreviewMouseDown;
        canvas.PreviewMouseMove -= OnPreviewMouseMove;
        canvas.PreviewMouseLeftButtonUp -= OnPreviewMouseUp;
        if (e.NewValue is true)
        {
            canvas.AddHandler(UIElement.MouseLeftButtonDownEvent, (MouseButtonEventHandler)OnMouseDown, handledEventsToo: true);
            canvas.PreviewMouseLeftButtonDown += OnPreviewMouseDown;
            canvas.PreviewMouseMove += OnPreviewMouseMove;
            canvas.PreviewMouseLeftButtonUp += OnPreviewMouseUp;
        }
    }

    /// <summary>Keeps presses on the drawing surface from reaching the canvas (which would drag the card).</summary>
    private static void OnMouseDown(object sender, MouseButtonEventArgs e) => e.Handled = true;

    private static void OnPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is InkCanvas { DataContext: InkElementViewModel { IsEraser: true } vm } canvas)
        {
            canvas.CaptureMouse();
            Erase(canvas, vm, e.GetPosition(canvas));
            e.Handled = true;
        }
    }

    private static void OnPreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (sender is InkCanvas { DataContext: InkElementViewModel { IsEraser: true } vm } canvas &&
            canvas.IsMouseCaptured && e.LeftButton == MouseButtonState.Pressed)
        {
            Erase(canvas, vm, e.GetPosition(canvas));
        }
    }

    private static void OnPreviewMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is InkCanvas { DataContext: InkElementViewModel vm } canvas && canvas.IsMouseCaptured)
        {
            canvas.ReleaseMouseCapture();
            vm.EndEraseCommand.Execute(null);
            e.Handled = true;
        }
    }

    private static void Erase(InkCanvas canvas, InkElementViewModel vm, Point position) =>
        vm.EraseAt(new InkPoint(position.X, position.Y));

    /// <summary>(swatch colour, current colour, tool active) → true for the swatch in use.</summary>
    public static System.Windows.Data.IMultiValueConverter SwatchSelectedConverter { get; } = new SwatchSelected();

    private sealed class SwatchSelected : System.Windows.Data.IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object? parameter, CultureInfo culture) =>
            values.Length >= 3 && values[0] is string swatch && values[1] is string current && values[2] is true &&
            string.Equals(swatch, current, StringComparison.OrdinalIgnoreCase);

        public object[] ConvertBack(object value, Type[] targetTypes, object? parameter, CultureInfo culture) =>
            throw new NotSupportedException();
    }
}
