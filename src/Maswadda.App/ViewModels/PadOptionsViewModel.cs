using System.ComponentModel;
using System.Windows.Input;
using Maswadda.App.CanvasLayer;
using Maswadda.App.Settings;
using Maswadda.Application.Models;

namespace Maswadda.App.ViewModels;

/// <summary>A background preset in the Pad ▾ gallery.</summary>
public sealed class BackgroundPresetOptionViewModel : ObservableObject
{
    private bool _isSelected;

    public BackgroundPresetOptionViewModel(CanvasBackgroundPreset preset)
    {
        Preset = preset;
    }

    public CanvasBackgroundPreset Preset { get; }

    public string Id => Preset.Id;

    public string DisplayName => Preset.DisplayName;

    public string Description => Preset.Description;

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }
}

/// <summary>
/// The labelled "Pad ▾" popover on the canvas toolbar: the open pad's background gallery (swatches with names) and its
/// snap grid (on/off plus the grid size). The snap rows reuse the generic setting rows and templates of the Settings
/// page; the grid size row is the very same row object as on the Settings page, so both always agree.
/// </summary>
public sealed class PadOptionsViewModel : ObservableObject, IDisposable
{
    private readonly BoardViewModel _board;
    private bool _isOpen;
    private int _disposed;

    public PadOptionsViewModel(BoardViewModel board, SettingsViewModel settings)
    {
        _board = board;
        Backgrounds = CanvasBackgroundPresets.All.Select(p => new BackgroundPresetOptionViewModel(p)).ToList();
        SelectBackgroundCommand = new RelayCommand<BackgroundPresetOptionViewModel>(o =>
        {
            if (o is not null)
            {
                _board.SetCanvasBackgroundStyleCommand.Execute(o.Id);
            }
        });

        var snapRow = new ToggleSettingRow(
            "PadGridSnap",
            "Snap cards to the grid",
            "Cards on this pad line up on the grid when moved, resized or created. The grid is drawn while this is on.",
            () => _board.IsGridSnapEnabled,
            async v =>
            {
                if (_board.IsGridSnapEnabled != v)
                {
                    await _board.SetGridSnapAsync(v);
                }
            });
        var rows = new List<SettingRowViewModel> { snapRow };
        if (settings.FindRow(nameof(AppSettings.GridSize)) is { } gridSizeRow)
        {
            rows.Add(gridSizeRow);
        }

        Rows = rows;
        _board.PropertyChanged += OnBoardPropertyChanged;
        SyncSelection();
    }

    public IReadOnlyList<BackgroundPresetOptionViewModel> Backgrounds { get; }

    /// <summary>Snap on/off for this pad and the (app-wide) grid size.</summary>
    public IReadOnlyList<SettingRowViewModel> Rows { get; }

    public ICommand SelectBackgroundCommand { get; }

    public bool IsOpen
    {
        get => _isOpen;
        set
        {
            if (SetProperty(ref _isOpen, value) && value)
            {
                SyncSelection();
                foreach (SettingRowViewModel row in Rows)
                {
                    row.Refresh();
                }
            }
        }
    }

    public string CurrentBackgroundName => CanvasBackgroundPresets.Resolve(_board.CanvasBackgroundStyle).DisplayName;

    public string ButtonTooltip =>
        $"Options for this pad: background ({CurrentBackgroundName}) and snap to grid ({(_board.IsGridSnapEnabled ? "on" : "off")})";

    private void OnBoardPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(BoardViewModel.CanvasBackgroundStyle) or nameof(BoardViewModel.ActiveBoard))
        {
            SyncSelection();
        }

        if (e.PropertyName is nameof(BoardViewModel.IsGridSnapEnabled) or nameof(BoardViewModel.ActiveBoard))
        {
            Rows[0].Refresh();
            OnPropertyChanged(nameof(ButtonTooltip));
        }
    }

    private void SyncSelection()
    {
        string current = CanvasBackgroundPresets.Resolve(_board.CanvasBackgroundStyle).Id;
        foreach (BackgroundPresetOptionViewModel option in Backgrounds)
        {
            option.IsSelected = option.Id == current;
        }

        OnPropertyChanged(nameof(CurrentBackgroundName));
        OnPropertyChanged(nameof(ButtonTooltip));
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _board.PropertyChanged -= OnBoardPropertyChanged;
    }
}
