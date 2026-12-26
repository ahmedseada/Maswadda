using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;

namespace Maswadda.App.Elements;

/// <summary>
/// The text of a box that may be very long, instead of <c>Text</c>: WPF lays out all of a text at once, which stops the app for
/// seconds with a megabyte. A long one starts with its beginning and gets the rest in pieces, behind input and painting. What is
/// typed meanwhile is kept: the bound text is always the whole one. Usage: <c>&lt;TextBox elements:LongText.Text="{Binding TextContent}"/&gt;</c>.
/// </summary>
public static class LongText
{
    private const int Piece = 16_000;
    private const string NotSet = "\0"; // so that a first null is a change too

    public static readonly DependencyProperty TextProperty = DependencyProperty.RegisterAttached(
        "Text", typeof(string), typeof(LongText), new FrameworkPropertyMetadata(NotSet, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnTextSet)
        {
            DefaultUpdateSourceTrigger = System.Windows.Data.UpdateSourceTrigger.PropertyChanged
        });

    private static readonly ConditionalWeakTable<TextBox, Filling> Boxes = [];

    // As a class handler it runs before those of the box, so that they find the bound text up to date, as with a bound Text.
    static LongText() => EventManager.RegisterClassHandler(typeof(TextBox), TextBoxBase.TextChangedEvent, new TextChangedEventHandler((sender, _) =>
    {
        if (Boxes.TryGetValue((TextBox)sender, out Filling? filling))
        {
            filling.OnTyped();
        }
    }));

    public static string? GetText(DependencyObject d) => (string?)d.GetValue(TextProperty);

    public static void SetText(DependencyObject d, string? value) => d.SetValue(TextProperty, value);

    /// <summary>The whole text, also while the box has only its beginning.</summary>
    internal static string WholeOf(TextBox box) => Boxes.TryGetValue(box, out Filling? filling) && filling.IsFilling ? GetText(box) ?? string.Empty : box.Text;

    private static void OnTextSet(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is TextBox box)
        {
            Boxes.GetValue(box, b => new Filling(b)).Show((string?)e.NewValue ?? string.Empty);
        }
    }

    private sealed class Filling
    {
        private readonly TextBox _box;
        private string _source = string.Empty;
        private int _next;
        private int _round;
        private bool _isOwnChange;

        public Filling(TextBox box)
        {
            _box = box;
            box.IsVisibleChanged += (_, _) => FillSoon();
        }

        public bool IsFilling => _next < _source.Length;

        public void Show(string text)
        {
            if (_isOwnChange || (!IsFilling && _box.Text == text))
            {
                return;
            }

            _round++;
            _source = text;
            _next = End(0);
            _box.IsUndoEnabled = !IsFilling; // an undo must not take pieces away
            // "Auto" lays the text out without the bar first and then again with it, at every change of the box's size.
            _box.VerticalScrollBarVisibility = IsFilling ? ScrollBarVisibility.Visible : ScrollBarVisibility.Auto;
            Change(() => _box.Text = _source[.._next]);
            FillSoon();
        }

        private void FillSoon()
        {
            if (IsFilling && _box.IsVisible) // a hidden box would lay all of it out when it shows
            {
                int round = ++_round;
                _box.Dispatcher.BeginInvoke(() => Fill(round), DispatcherPriority.Background);
            }
        }

        private void Fill(int round)
        {
            if (round != _round || !_box.IsVisible)
            {
                return;
            }

            (int start, int length) = (_box.SelectionStart, _box.SelectionLength);
            string piece = _source[_next..End(_next)];
            _next += piece.Length;
            Change(() => _box.AppendText(piece));
            if (_box.SelectionStart != start || _box.SelectionLength != length)
            {
                _box.Select(start, length);
            }

            if (!IsFilling)
            {
                _box.IsUndoEnabled = true;
            }

            FillSoon();
        }

        public void OnTyped()
        {
            if (!_isOwnChange)
            {
                Change(() => _box.SetCurrentValue(TextProperty, IsFilling ? string.Concat(_box.Text, _source.AsSpan(_next)) : _box.Text));
            }
        }

        private void Change(Action change)
        {
            _isOwnChange = true;
            try
            {
                change();
            }
            finally
            {
                _isOwnChange = false;
            }
        }

        /// <summary>Where the piece that begins at <paramref name="from"/> ends: after a line if there is one, and never inside a character.</summary>
        private int End(int from)
        {
            int end = from + Piece;
            if (end >= _source.Length || _source.Length <= Piece * 2)
            {
                return _source.Length;
            }

            int line = _source.LastIndexOf('\n', end - 1, Piece);
            return line >= 0 ? line + 1 : char.IsHighSurrogate(_source[end - 1]) || _source[end - 1] == '\r' ? end - 1 : end;
        }
    }
}
