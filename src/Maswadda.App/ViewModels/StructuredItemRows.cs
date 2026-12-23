using System.Collections.ObjectModel;
using System.Windows;
using Maswadda.Domain.Entities;

namespace Maswadda.App.ViewModels;

/// <summary>Structured bullet or interactive task row inside a <see cref="CanvasItemViewModel"/>.</summary>
public sealed class StructuredListRowViewModel : ObservableObject
{
    private string _text;
    private bool _isChecked;
    private int _rowIndex;
    private string? _markerStyle;

    public StructuredListRowViewModel(string text, bool isChecked, int rowIndex, string? markerStyle)
    {
        _text = text;
        _isChecked = isChecked;
        _rowIndex = rowIndex;
        _markerStyle = markerStyle;
    }

    public string Text
    {
        get => _text;
        set => SetProperty(ref _text, value);
    }

    public bool IsChecked
    {
        get => _isChecked;
        set => SetProperty(ref _isChecked, value);
    }

    public int RowIndex
    {
        get => _rowIndex;
        set
        {
            if (SetProperty(ref _rowIndex, value))
            {
                OnPropertyChanged(nameof(DisplayMarker));
            }
        }
    }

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

    public string DisplayMarker => (MarkerStyle ?? "Disc") switch
    {
        "Circle" => "◦",
        "Square" => "▪",
        "Dash" => "—",
        "Arrow" => "▸",
        "Numbered" => $"{RowIndex + 1}.",
        "Check" => "✓",
        _ => "•"
    };
}

/// <summary>Foldable hierarchical node inside a <see cref="CanvasItemViewModel"/> Tree View card.</summary>
public sealed class TreeNodeRowViewModel : ObservableObject
{
    private string _title;
    private int _depth;
    private bool _isExpanded;
    private bool _hasChildren;
    private bool _isVisible = true;

    public TreeNodeRowViewModel(string title, int depth, bool isExpanded = true, bool hasChildren = false)
    {
        _title = title;
        _depth = depth;
        _isExpanded = isExpanded;
        _hasChildren = hasChildren;
    }

    public string Title
    {
        get => _title;
        set => SetProperty(ref _title, value);
    }

    public int Depth
    {
        get => _depth;
        set
        {
            if (SetProperty(ref _depth, value))
            {
                OnPropertyChanged(nameof(IndentMargin));
            }
        }
    }

    public Thickness IndentMargin => new(Depth * 16, 0, 0, 0);

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (SetProperty(ref _isExpanded, value))
            {
                OnPropertyChanged(nameof(ChevronGlyph));
            }
        }
    }

    public bool HasChildren
    {
        get => _hasChildren;
        set
        {
            if (SetProperty(ref _hasChildren, value))
            {
                OnPropertyChanged(nameof(ChevronGlyph));
            }
        }
    }

    public string ChevronGlyph => HasChildren ? (IsExpanded ? "▾" : "▸") : "•";

    public bool IsVisible
    {
        get => _isVisible;
        set => SetProperty(ref _isVisible, value);
    }
}

/// <summary>Sidebar folder group containing ordered scratchpad boards.</summary>
public sealed class BoardFolderViewModel : ObservableObject
{
    private string _name;
    private string _editableName;
    private bool _isCollapsed;
    private bool _isRenaming;

    public BoardFolderViewModel(BoardFolder model)
    {
        Model = model ?? throw new ArgumentNullException(nameof(model));
        _name = model.Name;
        _editableName = model.Name;
        _isCollapsed = model.IsCollapsed;
        Section = new PadSectionViewModel(Maswadda.Application.Models.PadSectionRef.Folder(model.Id), model.Name, this);
        AccentColor = SidebarPalette.ColorFor(model.Id);
    }

    public BoardFolder Model { get; private set; }
    public Guid Id => Model.Id;

    /// <summary>The folder's pad rows (a folder is one sidebar section).</summary>
    public PadSectionViewModel Section { get; }
    public string AccentColor { get; }
    public ObservableCollection<PadRowViewModel> Rows => Section.Rows;

    public string Name
    {
        get => _name;
        set => SetProperty(ref _name, value);
    }

    public string EditableName
    {
        get => _editableName;
        set => SetProperty(ref _editableName, value);
    }

    public bool IsCollapsed
    {
        get => _isCollapsed;
        set
        {
            if (SetProperty(ref _isCollapsed, value))
            {
                OnPropertyChanged(nameof(CollapseGlyph));
            }
        }
    }

    public string CollapseGlyph => IsCollapsed ? "▸" : "▾";

    public bool IsRenaming
    {
        get => _isRenaming;
        set => SetProperty(ref _isRenaming, value);
    }

    public void UpdateModel(BoardFolder updated)
    {
        Model = updated;
        Name = updated.Name;
        EditableName = updated.Name;
        IsCollapsed = updated.IsCollapsed;
    }
}
