using System.Windows;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;

namespace Maswadda.App.Elements;

/// <summary>
/// One row of a row-based element: a bullet, a checklist task or a tree node. All three share this row and
/// <see cref="StructuredListElementViewModel"/> (one row-editing model): text, nesting depth, a done check (tasks),
/// fold state (tree nodes with children), the marker shown in front of it and whether it reads as code.
/// </summary>
public sealed class ListRowViewModel : ObservableObject, ITypingStart
{
    /// <summary>Indent of one nesting level, in device-independent pixels.</summary>
    public const double IndentStep = 16;

    private string _text;
    private int _depth;
    private bool _isChecked;
    private bool _isExpanded;
    private bool _hasChildren;
    private bool _isVisible = true;
    private int _rowIndex;
    private int _number = 1;
    private string? _markerStyle;
    private bool _isCodeLike;
    private bool _typingStart;

    public ListRowViewModel(string text, int depth = 0, bool isChecked = false, bool isExpanded = true, string? markerStyle = null)
    {
        _text = text ?? string.Empty;
        _depth = Math.Max(0, depth);
        _isChecked = isChecked;
        _isExpanded = isExpanded;
        _markerStyle = markerStyle;
        _isCodeLike = TextDirectionRules.IsCodeLine(_text);
    }

    /// <summary>The row's editor takes the cursor when it shows.</summary>
    public void StartTyping() => _typingStart = true;

    bool ITypingStart.TakeTypingStart()
    {
        bool start = _typingStart;
        _typingStart = false;
        return start;
    }

    /// <summary>A row without a text; one that has no children either is only there to type in, and is not saved.</summary>
    public bool IsBlank => string.IsNullOrWhiteSpace(_text);

    /// <summary>The row's text (bullet text, task label, node title).</summary>
    public string Text
    {
        get => _text;
        set
        {
            if (SetProperty(ref _text, value ?? string.Empty))
            {
                IsCodeLike = TextDirectionRules.IsCodeLine(_text);
            }
        }
    }

    /// <summary>Nesting level, 0 = top level.</summary>
    public int Depth
    {
        get => _depth;
        set
        {
            if (SetProperty(ref _depth, Math.Max(0, value)))
            {
                OnPropertyChanged(nameof(IndentMargin));
                OnPropertyChanged(nameof(DisplayMarker));
            }
        }
    }

    /// <summary>Leading indent for the row; it mirrors to the right edge on RTL cards (FlowDirection).</summary>
    public Thickness IndentMargin => new(Depth * IndentStep, 0, 0, 0);

    /// <summary>Done state of a checklist row.</summary>
    public bool IsChecked
    {
        get => _isChecked;
        set => SetProperty(ref _isChecked, value);
    }

    /// <summary>Unfolded (children shown). Only rows with children can be folded.</summary>
    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (SetProperty(ref _isExpanded, value))
            {
                OnPropertyChanged(nameof(ChevronGlyph));
                OnPropertyChanged(nameof(IsFolded));
            }
        }
    }

    /// <summary>True when the row has children and they are hidden.</summary>
    public bool IsFolded => HasChildren && !IsExpanded;

    public bool HasChildren
    {
        get => _hasChildren;
        set
        {
            if (SetProperty(ref _hasChildren, value))
            {
                OnPropertyChanged(nameof(ChevronGlyph));
                OnPropertyChanged(nameof(IsFolded));
            }
        }
    }

    /// <summary>Fold toggle glyph of tree nodes (a dot for leaves).</summary>
    public string ChevronGlyph => HasChildren ? (IsExpanded ? "▾" : "▸") : "•";

    /// <summary>False when a folded ancestor hides the row.</summary>
    public bool IsVisible
    {
        get => _isVisible;
        set => SetProperty(ref _isVisible, value);
    }

    /// <summary>Position in the list (0-based).</summary>
    public int RowIndex
    {
        get => _rowIndex;
        set => SetProperty(ref _rowIndex, value);
    }

    /// <summary>1-based position among its siblings (the number of a Numbered bullet).</summary>
    public int Number
    {
        get => _number;
        set
        {
            if (SetProperty(ref _number, value))
            {
                OnPropertyChanged(nameof(DisplayMarker));
            }
        }
    }

    /// <summary>Bullet marker style (Disc, Circle, Square, Dash, Arrow, Numbered, Check).</summary>
    public string? MarkerStyle
    {
        get => _markerStyle;
        set
        {
            if (SetProperty(ref _markerStyle, value))
            {
                OnPropertyChanged(nameof(DisplayMarker));
            }
        }
    }

    /// <summary>The marker glyph; Disc lists alternate •, ◦, ▪ by level so nesting stays readable.</summary>
    public string DisplayMarker => (MarkerStyle ?? "Disc") switch
    {
        "Circle" => "◦",
        "Square" => "▪",
        "Dash" => "—",
        "Arrow" => "▸",
        "Numbered" => $"{Number}.",
        "Check" => "✓",
        _ => (Depth % 3) switch { 1 => "◦", 2 => "▪", _ => "•" }
    };

    /// <summary>True when the row's text looks like code: it is laid out left-to-right even on an RTL card.</summary>
    public bool IsCodeLike
    {
        get => _isCodeLike;
        private set => SetProperty(ref _isCodeLike, value);
    }
}
