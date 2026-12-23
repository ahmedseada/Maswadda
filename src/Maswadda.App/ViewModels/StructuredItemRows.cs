using System.Collections.ObjectModel;
using System.Windows;
using Maswadda.Domain.Entities;

namespace Maswadda.App.ViewModels;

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
