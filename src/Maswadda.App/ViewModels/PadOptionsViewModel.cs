using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows.Input;
using System.Windows.Media;
using Maswadda.App.CanvasLayer;
using Maswadda.App.Services;
using Maswadda.App.Settings;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Microsoft.Win32;

namespace Maswadda.App.ViewModels;

/// <summary>A pattern preset in the Pad ▾ gallery.</summary>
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

/// <summary>A background image in the Pad ▾ gallery (a built-in wallpaper or a recent image).</summary>
public sealed class BackgroundImageOptionViewModel : ObservableObject
{
    private bool _isSelected;

    public BackgroundImageOptionViewModel(BackgroundImageEntry entry, ImageSource? thumbnail)
    {
        Key = entry.Key;
        Name = entry.Name;
        Thumbnail = thumbnail;
    }

    public string Key { get; }

    public string Name { get; }

    public ImageSource? Thumbnail { get; }

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }
}

/// <summary>
/// The labelled "Pad ▾" popover on the canvas toolbar: the open pad's background (pattern gallery, or an image with its
/// display options) and its snap grid (on/off plus the grid size). Every option row is generated from setting
/// descriptors with the same row types and templates as the Settings page; the grid size row is the very same row
/// object as on the Settings page, so both always agree.
/// </summary>
public sealed class PadOptionsViewModel : ObservableObject, IDisposable
{
    private static readonly string[] ImageExtensions = [".png", ".jpg", ".jpeg", ".bmp", ".gif", ".tif", ".tiff", ".webp"];

    private readonly BoardViewModel _board;
    private readonly SettingsViewModel _settings;
    private readonly IClipboardPort? _clipboard;
    private readonly INotificationCenter? _notifications;
    private int _imageRefresh;
    private readonly BackgroundImageStore _images;
    private readonly List<SettingRowViewModel> _imageRows = [];
    private bool _isOpen;
    private bool _isBusy;
    private int _disposed;

    public PadOptionsViewModel(
        BoardViewModel board,
        SettingsViewModel settings,
        IClipboardPort? clipboard = null,
        INotificationCenter? notifications = null,
        BackgroundImageStore? imageStore = null)
    {
        _board = board;
        _settings = settings;
        _clipboard = clipboard;
        _notifications = notifications;
        _images = imageStore ?? BackgroundImageStore.Default;

        Backgrounds = CanvasBackgroundPresets.All.Select(p => new BackgroundPresetOptionViewModel(p)).ToList();
        SelectBackgroundCommand = new AsyncRelayCommand<BackgroundPresetOptionViewModel>(
            o => o is null ? Task.CompletedTask : ApplySpecAsync(WithPattern(Spec, o.Preset)), onError: Report);
        SelectImageCommand = new AsyncRelayCommand<BackgroundImageOptionViewModel>(
            o => o is null ? Task.CompletedTask : UseImageKeyAsync(o.Key), onError: Report);
        ChooseImageCommand = new AsyncRelayCommand(ChooseImageAsync, onError: Report);
        PasteImageCommand = new AsyncRelayCommand(PasteImageAsync, onError: Report);
        RemoveImageCommand = new AsyncRelayCommand(() => ApplySpecAsync(Spec with { ImageKey = null }), () => HasImage, Report);
        UseForNewPadsCommand = new AsyncRelayCommand(UseForNewPadsAsync, onError: Report);
        SetCardImageAsBackgroundCommand = new AsyncRelayCommand<CanvasItemViewModel>(SetCardImageAsBackgroundAsync, onError: Report);
        board.SetCardImageAsBackgroundCommand = SetCardImageAsBackgroundCommand; // Image cards' "Set as Pad Background"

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
        foreach (SettingDescriptor descriptor in ImageOptionDescriptors)
        {
            if (SettingRowFactory.CreateValueRow<CanvasBackgroundSpec>(descriptor, () => Spec, change => ApplySpecAsync(change(Spec)), onError: Report) is { } row)
            {
                _imageRows.Add(row);
            }
        }

        _board.PropertyChanged += OnBoardPropertyChanged;
        RefreshImageOptions();
        SyncSelection();
    }

    /// <summary>Display options of a pad's background image, described once and rendered by the shared row templates.</summary>
    public static IReadOnlyList<SettingDescriptor> ImageOptionDescriptors { get; } =
    [
        new ChoiceSettingDescriptor<CanvasBackgroundSpec>(
            "ImageFit", SettingCategory.Pads, "Fill mode", "How the image fills the area behind the cards.",
            [
                new ChoiceOption(BackgroundImageFit.Fill, "Fill (cover)", "Cover everything, cropping the edges."),
                new ChoiceOption(BackgroundImageFit.Fit, "Fit", "Show the whole image."),
                new ChoiceOption(BackgroundImageFit.Stretch, "Stretch", "Stretch to the area."),
                new ChoiceOption(BackgroundImageFit.Tile, "Tile", "Repeat at natural size."),
                new ChoiceOption(BackgroundImageFit.Center, "Center", "One image in the middle.")
            ],
            s => s.Fit,
            ChoiceSettingDescriptor<CanvasBackgroundSpec>.EnumSetter<BackgroundImageFit>((s, v) => s with { Fit = v })),
        new NumberSettingDescriptor<CanvasBackgroundSpec>(
            "ImageOpacity", SettingCategory.Pads, "Image opacity", "How strongly the image shows.",
            new NumberRange(10, 100, WholeNumber: true, Unit: "%"),
            s => Math.Round(s.Opacity * 100), (s, v) => s with { Opacity = v / 100.0 }),
        new NumberSettingDescriptor<CanvasBackgroundSpec>(
            "ImageDim", SettingCategory.Pads, "Dim with the theme colour",
            "A light veil in light themes, a dark one in dark themes, so cards stay readable.",
            new NumberRange(0, 85, WholeNumber: true, Unit: "%"),
            s => Math.Round(s.Dim * 100), (s, v) => s with { Dim = v / 100.0 }),
        new NumberSettingDescriptor<CanvasBackgroundSpec>(
            "ImageBlur", SettingCategory.Pads, "Blur", "Soften busy photos.",
            new NumberRange(0, 30, WholeNumber: true, Unit: "px"),
            s => s.Blur, (s, v) => s with { Blur = v }),
        new ToggleSettingDescriptor<CanvasBackgroundSpec>(
            "PatternOverImage", SettingCategory.Pads, "Pattern over the image",
            "Draw the pattern chosen above on top of the image (for example faint squares over a photo).",
            s => s.PatternOverImage, (s, v) => s with { PatternOverImage = v }),
        new ToggleSettingDescriptor<CanvasBackgroundSpec>(
            "MovesWithCanvas", SettingCategory.Pads, "Move with the cards",
            "Off: the image stays still like a wallpaper. On: it pans and zooms with the cards.",
            s => s.MovesWithCanvas, (s, v) => s with { MovesWithCanvas = v })
    ];

    public IReadOnlyList<BackgroundPresetOptionViewModel> Backgrounds { get; }

    /// <summary>Built-in wallpapers and recent images.</summary>
    public ObservableCollection<BackgroundImageOptionViewModel> ImageOptions { get; } = [];

    /// <summary>Snap on/off for this pad and the (app-wide) grid size.</summary>
    public IReadOnlyList<SettingRowViewModel> Rows { get; }

    /// <summary>Fill mode, opacity, dim, blur, pattern-over-image and movement of the pad's image.</summary>
    public IReadOnlyList<SettingRowViewModel> ImageRows => _imageRows;

    public ICommand SelectBackgroundCommand { get; }
    public ICommand SelectImageCommand { get; }
    public ICommand ChooseImageCommand { get; }
    public ICommand PasteImageCommand { get; }
    public ICommand RemoveImageCommand { get; }
    public ICommand UseForNewPadsCommand { get; }

    /// <summary>"Set as pad background" for an Image card (parameter: the card; defaults to the selected card); offered by
    /// the Image card's context menu (ImageElement, action <c>image.setBackground</c>).</summary>
    public ICommand SetCardImageAsBackgroundCommand { get; }

    public CanvasBackgroundSpec Spec => CanvasBackgroundSpec.Parse(_board.CanvasBackgroundStyle);

    public bool HasImage => Spec.HasImage;

    public bool IsBusy
    {
        get => _isBusy;
        private set => SetProperty(ref _isBusy, value);
    }

    public bool IsOpen
    {
        get => _isOpen;
        set
        {
            if (SetProperty(ref _isOpen, value) && value)
            {
                RefreshImageOptions();
                SyncSelection();
                foreach (SettingRowViewModel row in Rows.Concat(_imageRows))
                {
                    row.Refresh();
                }
            }
        }
    }

    public string CurrentBackgroundName
    {
        get
        {
            CanvasBackgroundSpec spec = Spec;
            string pattern = CanvasBackgroundPresets.Resolve(spec.PatternId).DisplayName;
            return spec.HasImage ? (spec.PatternOverImage ? $"Image + {pattern}" : "Image") : pattern;
        }
    }

    public string ButtonTooltip =>
        $"Options for this pad: project folder, background ({CurrentBackgroundName}) and snap to grid ({(_board.IsGridSnapEnabled ? "on" : "off")})";

    /// <summary>Uses the first image among dropped files as the pad background.</summary>
    public async Task<bool> UseDroppedFilesAsync(IEnumerable<string> paths)
    {
        string? image = paths?.FirstOrDefault(IsImageFile);
        if (image is null)
        {
            _notifications?.Publish("Not an Image", "Drop a PNG, JPEG, BMP, GIF or TIFF file to use it as the background.", ToastSeverity.Warning);
            return false;
        }

        await ImportAndUseAsync(() => _images.ImportFile(image));
        return true;
    }

    public static bool IsImageFile(string? path) =>
        !string.IsNullOrWhiteSpace(path)
        && ImageExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase)
        && QuickDisk.FileExists(path);

    private async Task ChooseImageAsync()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Choose a background image for this pad",
            Filter = "Images|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff;*.webp|All files|*.*",
            Multiselect = false
        };
        if (dialog.ShowDialog() == true && !string.IsNullOrWhiteSpace(dialog.FileName))
        {
            string path = dialog.FileName;
            await ImportAndUseAsync(() => _images.ImportFile(path));
        }
    }

    private async Task PasteImageAsync()
    {
        ClipboardPayload? payload = _clipboard is null ? null : await _clipboard.InspectClipboardAsync();
        if (payload?.Kind == ClipboardPayloadKind.ImagePng && payload.ImagePngBytes is { Length: > 0 } bytes)
        {
            await ImportAndUseAsync(() => _images.ImportBytes(bytes));
            return;
        }

        if (payload?.Kind == ClipboardPayloadKind.Files && payload.FilePaths?.FirstOrDefault(IsImageFile) is { } file)
        {
            await ImportAndUseAsync(() => _images.ImportFile(file));
            return;
        }

        _notifications?.Publish("No Image to Paste", "Copy an image (or an image file) first, then choose Paste.", ToastSeverity.Info);
    }

    private async Task SetCardImageAsBackgroundAsync(CanvasItemViewModel? card)
    {
        card ??= _board.PrimarySelectedItem;
        string? path = card?.ResolvedFilePath;
        if (card is null || !IsImageFile(path))
        {
            _notifications?.Publish("Not an Image Card", "Select an Image card whose file is available, then try again.", ToastSeverity.Warning);
            return;
        }

        await ImportAndUseAsync(() => _images.ImportFile(path!));
    }

    private async Task ImportAndUseAsync(Func<string> import)
    {
        IsBusy = true;
        try
        {
            string key = await Task.Run(import);
            await UseImageKeyAsync(key);
        }
        catch (NotSupportedException ex)
        {
            _notifications?.Publish("Unreadable Image", ex.Message, ToastSeverity.Warning);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task UseImageKeyAsync(string key)
    {
        await Task.Run(() => _images.Touch(key));
        CanvasBackgroundSpec spec = Spec;
        await ApplySpecAsync(spec with { ImageKey = key });
        RefreshImageOptions();
        SyncSelection();
    }

    /// <summary>
    /// A picked pattern replaces the image, so the pick is always visible. Only "Pattern over the image" keeps the image,
    /// and "Plain" removes it even then.
    /// </summary>
    private static CanvasBackgroundSpec WithPattern(CanvasBackgroundSpec spec, CanvasBackgroundPreset pattern) =>
        spec with { PatternId = pattern.Id, ImageKey = spec.PatternOverImage && !pattern.IsSolid ? spec.ImageKey : null };

    private async Task UseForNewPadsAsync()
    {
        await _settings.SetDefaultPadBackgroundAsync(Spec.Serialize());
        _notifications?.Publish("Default Background", "New pads will start with this background.", ToastSeverity.Success);
    }

    private Task ApplySpecAsync(CanvasBackgroundSpec spec)
    {
        string serialized = spec.Serialize();
        if (string.Equals(serialized, _board.CanvasBackgroundStyle, StringComparison.Ordinal))
        {
            return Task.CompletedTask;
        }

        return ((AsyncRelayCommand<string>)_board.SetCanvasBackgroundStyleCommand).ExecuteAsync(serialized);
    }

    // Reading and drawing them takes a few hundred milliseconds: the ones that are shown stay until the new ones are there.
    private void RefreshImageOptions() => LastImageRefresh = RefreshImageOptionsAsync(++_imageRefresh);

    /// <summary>The last reading of the pictures to choose from (tests wait for it).</summary>
    internal Task LastImageRefresh { get; private set; } = Task.CompletedTask;

    private async Task RefreshImageOptionsAsync(int refresh)
    {
        try
        {
            List<(BackgroundImageEntry Entry, ImageSource? Image)> found = await Task.Run(() =>
                _images.Recent(6).Concat(BackgroundImageStore.BuiltInWallpapers).Select(entry => (entry, _images.Load(entry.Key))).ToList());
            if (refresh != _imageRefresh)
            {
                return;
            }

            ImageOptions.Clear();
            foreach ((BackgroundImageEntry entry, ImageSource? image) in found)
            {
                ImageOptions.Add(new BackgroundImageOptionViewModel(entry, image));
            }

            SyncSelection();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Report(ex);
        }
    }

    private void OnBoardPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(BoardViewModel.CanvasBackgroundStyle) or nameof(BoardViewModel.ActiveBoard))
        {
            SyncSelection();
            foreach (SettingRowViewModel row in _imageRows)
            {
                row.Refresh();
            }
        }

        if (e.PropertyName is nameof(BoardViewModel.IsGridSnapEnabled) or nameof(BoardViewModel.ActiveBoard))
        {
            Rows[0].Refresh();
            OnPropertyChanged(nameof(ButtonTooltip));
        }
    }

    private void SyncSelection()
    {
        CanvasBackgroundSpec spec = Spec;
        foreach (BackgroundPresetOptionViewModel option in Backgrounds)
        {
            option.IsSelected = option.Id == spec.PatternId;
        }

        foreach (BackgroundImageOptionViewModel option in ImageOptions)
        {
            option.IsSelected = string.Equals(option.Key, spec.ImageKey, StringComparison.Ordinal);
        }

        OnPropertyChanged(nameof(HasImage));
        OnPropertyChanged(nameof(CurrentBackgroundName));
        OnPropertyChanged(nameof(ButtonTooltip));
        ((AsyncRelayCommand)RemoveImageCommand).NotifyCanExecuteChanged();
    }

    private void Report(Exception ex) => _notifications?.ReportCrash("Pad Background", ex);

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _board.PropertyChanged -= OnBoardPropertyChanged;
    }
}
