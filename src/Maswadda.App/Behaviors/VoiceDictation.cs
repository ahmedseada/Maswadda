using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Path = System.Windows.Shapes.Path;
using Maswadda.App.ViewModels;
using Maswadda.Application.Services.Voice;

namespace Maswadda.App.Behaviors;

/// <summary>
/// The one reusable dictation behaviour for text fields. <c>VoiceDictation.ShowMic="True"</c> on a TextBox (directly or
/// through a style setter) adds a small mic button inside its end edge (shown while the field is focused, hovered or
/// listening); clicking it dictates into the field, inserting each phrase at the caret. The voice hotkey dictates into
/// ANY focused TextBox, with or without the button. No per-control code.
/// </summary>
/// <remarks>
/// Set today on ElementChrome's title editor, the shared ElementEditorStyle (every element body editor) and the Settings
/// search box. The button uses the one VoiceMicButtonStyle (Themes/VoiceInput.xaml, based on the shared IconButton).
/// WAVE2-MERGE: add <c>behaviors:VoiceDictation.ShowMic="True"</c> (and a <c>VoiceDictation.TargetName</c>) to J's
/// checker paste box ("Checker input") and K2's persona editor ("AI persona") when they land.
/// </remarks>
public static class VoiceDictation
{
    public static readonly DependencyProperty ShowMicProperty = DependencyProperty.RegisterAttached(
        "ShowMic",
        typeof(bool),
        typeof(VoiceDictation),
        new PropertyMetadata(false, OnShowMicChanged));

    /// <summary>What the field is called in the listening indicator ("Quick Open", "Card title").</summary>
    public static readonly DependencyProperty TargetNameProperty = DependencyProperty.RegisterAttached(
        "TargetName",
        typeof(string),
        typeof(VoiceDictation),
        new PropertyMetadata(null));

    /// <summary>Inherited: no dictation into the fields in here (another person's shared pad offers no AI).</summary>
    public static readonly DependencyProperty IsOffProperty = DependencyProperty.RegisterAttached(
        "IsOff",
        typeof(bool),
        typeof(VoiceDictation),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits));

    private static readonly DependencyProperty AdornerProperty = DependencyProperty.RegisterAttached(
        "Adorner",
        typeof(MicAdorner),
        typeof(VoiceDictation),
        new PropertyMetadata(null));

    /// <summary>The voice controller the mic buttons talk to (set once by the main window).</summary>
    public static VoiceInputViewModel? Controller { get; set; }

    public static bool GetShowMic(DependencyObject element) => (bool)element.GetValue(ShowMicProperty);

    public static void SetShowMic(DependencyObject element, bool value) => element.SetValue(ShowMicProperty, value);

    public static bool GetIsOff(DependencyObject element) => (bool)element.GetValue(IsOffProperty);

    public static void SetIsOff(DependencyObject element, bool value) => element.SetValue(IsOffProperty, value);

    public static string? GetTargetName(DependencyObject element) => (string?)element.GetValue(TargetNameProperty);

    public static void SetTargetName(DependencyObject element, string? value) => element.SetValue(TargetNameProperty, value);

    /// <summary>A dictation target for <paramref name="element"/> when it is an editable TextBox, else null.</summary>
    public static IDictationTarget? TargetFor(object? element) =>
        element is TextBox box && !GetIsOff(box) && TextBoxDictationTarget.IsEditable(box) ? new TextBoxDictationTarget(box) : null;

    private static void OnShowMicChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBox box)
        {
            return;
        }

        box.Loaded -= OnLoaded;
        box.Unloaded -= OnUnloaded;
        if (e.NewValue is true)
        {
            box.Loaded += OnLoaded;
            box.Unloaded += OnUnloaded;
            if (box.IsLoaded)
            {
                Attach(box);
            }
        }
        else
        {
            Detach(box);
        }
    }

    private static void OnLoaded(object sender, RoutedEventArgs e) => Attach((TextBox)sender);

    private static void OnUnloaded(object sender, RoutedEventArgs e) => Detach((TextBox)sender);

    private static void Attach(TextBox box)
    {
        if (GetIsOff(box) || box.GetValue(AdornerProperty) is MicAdorner || AdornerLayer.GetAdornerLayer(box) is not { } layer)
        {
            return;
        }

        var adorner = new MicAdorner(box);
        layer.Add(adorner);
        box.SetValue(AdornerProperty, adorner);
    }

    private static void Detach(TextBox box)
    {
        if (box.GetValue(AdornerProperty) is not MicAdorner adorner)
        {
            return;
        }

        adorner.Release();
        AdornerLayer.GetAdornerLayer(box)?.Remove(adorner);
        box.ClearValue(AdornerProperty);
    }

    /// <summary>Inserts dictated phrases at a TextBox's caret (undoable, like typing).</summary>
    internal sealed class TextBoxDictationTarget(TextBox box) : IDictationTarget
    {
        private readonly WeakReference<TextBox> _box = new(box);

        public string Name { get; } = NameOf(box);

        public object Identity => _box.TryGetTarget(out TextBox? b) ? b : this;

        public bool IsAvailable => _box.TryGetTarget(out TextBox? b) && b.IsLoaded && IsEditable(b);

        public static bool IsEditable(TextBox box) => box.IsEnabled && box.IsVisible && !box.IsReadOnly;

        public void Insert(string phrase)
        {
            if (!_box.TryGetTarget(out TextBox? b))
            {
                return;
            }

            DictationEdit edit = DictationTextInsertion.Compute(b.Text, b.SelectionStart, b.SelectionLength, phrase);
            if (edit.IsEmpty)
            {
                return;
            }

            b.Select(edit.SelectionStart, edit.SelectionLength);
            b.SelectedText = edit.InsertText;
            b.Select(Math.Min(edit.CaretAfter, b.Text.Length), 0);
        }

        private static string NameOf(TextBox box)
        {
            if (GetTargetName(box) is { Length: > 0 } name)
            {
                return name;
            }

            string automation = System.Windows.Automation.AutomationProperties.GetName(box);
            return string.IsNullOrWhiteSpace(automation) ? "the focused field" : automation;
        }
    }

    /// <summary>The mic button drawn inside a TextBox's end edge.</summary>
    private sealed class MicAdorner : Adorner
    {
        private const double Size = 22;

        private readonly TextBox _box;
        private readonly Button _button;
        private readonly Path _icon;
        private readonly VisualCollection _visuals;

        public MicAdorner(TextBox box)
            : base(box)
        {
            _box = box;
            _icon = new Path
            {
                Data = box.TryFindResource("IconMic") as Geometry,
                Width = 13,
                Height = 13,
                Stretch = Stretch.Uniform,
                StrokeThickness = 1.6
            };
            _button = new Button
            {
                Content = _icon,
                Width = Size,
                Height = Size,
                Focusable = false,
                IsTabStop = false,
                Cursor = Cursors.Hand,
                ToolTip = string.Empty
            };
            if (box.TryFindResource("VoiceMicButtonStyle") is Style style)
            {
                _button.Style = style;
            }

            _button.Click += OnClick;
            _button.ToolTipOpening += OnToolTipOpening;
            _visuals = new VisualCollection(this) { _button };

            // Room for the button so it never covers text.
            box.Padding = new Thickness(box.Padding.Left, box.Padding.Top, box.Padding.Right + Size, box.Padding.Bottom);

            box.IsKeyboardFocusWithinChanged += OnBoxStateChanged;
            box.MouseEnter += OnBoxStateChanged;
            box.MouseLeave += OnBoxStateChanged;
            box.IsVisibleChanged += OnBoxStateChanged;
            MouseEnter += OnBoxStateChanged; // the button is not part of the box, so pointing at it "leaves" the box
            MouseLeave += OnBoxStateChanged;
            if (Controller is { } controller)
            {
                controller.DictationStateChanged += Refresh;
            }

            Refresh();
        }

        protected override int VisualChildrenCount => _visuals.Count;

        public void Release()
        {
            _box.IsKeyboardFocusWithinChanged -= OnBoxStateChanged;
            _box.MouseEnter -= OnBoxStateChanged;
            _box.MouseLeave -= OnBoxStateChanged;
            _box.IsVisibleChanged -= OnBoxStateChanged;
            if (Controller is { } controller)
            {
                controller.DictationStateChanged -= Refresh;
            }

            // Only its own room: a row's action button (Elements/ListRowActions) may have added some too.
            _box.Padding = new Thickness(_box.Padding.Left, _box.Padding.Top, Math.Max(0, _box.Padding.Right - Size), _box.Padding.Bottom);
        }

        protected override Visual GetVisualChild(int index) => _visuals[index];

        protected override Size MeasureOverride(Size constraint)
        {
            _button.Measure(new Size(Size, Size));
            return base.MeasureOverride(constraint);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            double width = _box.ActualWidth;
            double height = _box.ActualHeight;
            double top = height <= 34 ? Math.Max(0, (height - Size) / 2) : 4; // centred in one-line boxes, top in tall editors
            _button.Arrange(new Rect(Math.Max(0, width - Size - 3), top, Size, Size));
            return finalSize;
        }

        private void OnBoxStateChanged(object? sender, EventArgs e) => Refresh();

        private void OnBoxStateChanged(object sender, DependencyPropertyChangedEventArgs e) => Refresh();

        private void Refresh()
        {
            bool listening = Controller?.IsDictatingInto(_box) == true;
            bool show = Controller is not null && _box.IsVisible && (listening || _box.IsKeyboardFocusWithin || _box.IsMouseOver || IsMouseOver);
            _button.Visibility = show ? Visibility.Visible : Visibility.Hidden;
            _button.Tag = listening ? "Listening" : null;
            _icon.Stroke = listening
                ? (_box.TryFindResource("DangerBrush") as Brush ?? Brushes.IndianRed)
                : (_box.TryFindResource("TextSecondaryBrush") as Brush ?? Brushes.Gray);
            InvalidateArrange();
        }

        private void OnToolTipOpening(object sender, ToolTipEventArgs e)
        {
            VoiceInputViewModel? controller = Controller;
            if (controller is null)
            {
                return;
            }

            _button.ToolTip = controller.IsDictatingInto(_box)
                ? "Stop dictating"
                : controller.CantRunReason() is { } reason
                    ? $"Dictation can't run here: {reason}"
                    : $"Dictate into this field (or press {controller.HotkeyText} while it is focused). Speech is transcribed on this machine; nothing is uploaded.";
        }

        private async void OnClick(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (Controller is not { } controller)
            {
                return;
            }

            try
            {
                if (!_box.IsKeyboardFocusWithin)
                {
                    _box.Focus();
                    _box.CaretIndex = _box.Text.Length;
                }

                await controller.ToggleDictationAsync(new TextBoxDictationTarget(_box));
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Voice dictation toggle failed: {ex}");
            }
        }
    }
}
