using System.IO;
using System.Windows.Input;
using System.Windows.Media;
using Maswadda.App.Elements;
using Maswadda.App.Services;
using Maswadda.Application.Ports;
using Maswadda.Domain.Enums;

namespace Maswadda.App.ViewModels;

/// <summary>
/// Audio popup tools (agent C2): G's spectrogram with click-to-seek and drag-to-select, "Cut selection to new card"
/// (the original recording is not changed; the cut is added as a linked card after the user approves it), and Ctrl+F
/// search in the timed transcript (Arabic-aware matching through <see cref="ITextSearchMatcherPort"/>).
/// </summary>
public sealed partial class QuickPreviewViewModel
{
    private readonly ElementTools? _elementTools;
    private SpectrogramImage? _spectrogram;
    private ImageSource? _spectrogramSource;
    private bool _isSpectrogramVisible;
    private bool _isSpectrogramLoading;
    private string? _spectrogramStatus;
    private CancellationTokenSource? _spectrogramCts;
    private double? _selectionStartSeconds;
    private double? _selectionEndSeconds;
    private bool _isCutting;
    private CancellationTokenSource? _cutCts;
    private bool _isTranscriptSearchOpen;
    private string _transcriptSearchQuery = string.Empty;
    private string _transcriptSearchStatus = string.Empty;
    private readonly List<TranscriptSegmentItemViewModel> _searchMatches = [];
    private int _currentMatch = -1;

    /// <summary>Shows or hides the spectrogram (rendered on first show, with Cancel while it renders).</summary>
    public ICommand ToggleSpectrogramCommand { get; private set; } = null!;

    /// <summary>Cuts the selected range into a new linked Audio card (after approval).</summary>
    public ICommand CutSelectionCommand { get; private set; } = null!;

    public ICommand ClearSelectionCommand { get; private set; } = null!;

    /// <summary>Stops a running spectrogram render or cut.</summary>
    public ICommand CancelAudioToolCommand { get; private set; } = null!;

    public ICommand OpenTranscriptSearchCommand { get; private set; } = null!;
    public ICommand CloseTranscriptSearchCommand { get; private set; } = null!;
    public ICommand FindNextInTranscriptCommand { get; private set; } = null!;
    public ICommand FindPreviousInTranscriptCommand { get; private set; } = null!;

    /// <summary>The rendered spectrogram (time left to right, low frequencies at the bottom).</summary>
    public ImageSource? SpectrogramSource
    {
        get => _spectrogramSource;
        private set => SetProperty(ref _spectrogramSource, value);
    }

    public bool IsSpectrogramVisible
    {
        get => _isSpectrogramVisible;
        private set
        {
            if (SetProperty(ref _isSpectrogramVisible, value))
            {
                OnPropertyChanged(nameof(SpectrogramToggleLabel));
            }
        }
    }

    public string SpectrogramToggleLabel => IsSpectrogramVisible ? "Hide Spectrogram" : "Spectrogram";

    /// <summary>True when the audio tools are available (the spectrogram button is enabled).</summary>
    public bool CanShowSpectrogram => _elementTools?.Spectrogram is not null && IsAudioPreview && HasFileOnDisk;

    public string SpectrogramToolTip =>
        _elementTools?.Spectrogram is null
            ? "Not available: the spectrogram renderer is not installed in this build."
            : "Show the spectrogram: click to jump there, drag to select a range you can cut into a new card";

    public bool IsSpectrogramLoading
    {
        get => _isSpectrogramLoading;
        private set
        {
            if (SetProperty(ref _isSpectrogramLoading, value))
            {
                OnPropertyChanged(nameof(IsAudioToolBusy));
            }
        }
    }

    /// <summary>"Rendering spectrogram…" or an error; null when the image shows.</summary>
    public string? SpectrogramStatus
    {
        get => _spectrogramStatus;
        private set => SetProperty(ref _spectrogramStatus, value);
    }

    public double? SelectionStartSeconds => _selectionStartSeconds;

    public double? SelectionEndSeconds => _selectionEndSeconds;

    public bool HasSpectrogramSelection => _selectionStartSeconds is not null && _selectionEndSeconds is not null;

    public string SpectrogramSelectionLabel =>
        HasSpectrogramSelection
            ? $"Selected {FormatClock(_selectionStartSeconds!.Value)} – {FormatClock(_selectionEndSeconds!.Value)}"
            : "Click to jump · drag to select a range";

    public bool IsCutting
    {
        get => _isCutting;
        private set
        {
            if (SetProperty(ref _isCutting, value))
            {
                OnPropertyChanged(nameof(IsAudioToolBusy));
            }
        }
    }

    /// <summary>True while a spectrogram render or a cut runs (the popup shows Cancel).</summary>
    public bool IsAudioToolBusy => IsSpectrogramLoading || IsCutting;

    public bool IsTranscriptSearchOpen
    {
        get => _isTranscriptSearchOpen;
        private set => SetProperty(ref _isTranscriptSearchOpen, value);
    }

    public string TranscriptSearchQuery
    {
        get => _transcriptSearchQuery;
        set
        {
            if (SetProperty(ref _transcriptSearchQuery, value ?? string.Empty))
            {
                RunTranscriptSearch();
            }
        }
    }

    /// <summary>"2 of 5", "No matches" or a hint.</summary>
    public string TranscriptSearchStatus
    {
        get => _transcriptSearchStatus;
        private set => SetProperty(ref _transcriptSearchStatus, value);
    }

    /// <summary>
    /// Maps a horizontal position on the spectrogram (shown <paramref name="shownWidth"/> wide) to a time: the
    /// spectrogram's own duration when rendered, else the player's.
    /// </summary>
    public TimeSpan SpectrogramTimeAt(double x, double shownWidth)
    {
        if (_spectrogram is { } image)
        {
            return image.TimeAt(x, shownWidth);
        }

        return shownWidth <= 0 || MediaDurationSeconds <= 0
            ? TimeSpan.Zero
            : TimeSpan.FromSeconds(MediaDurationSeconds * Math.Clamp(x / shownWidth, 0, 1));
    }

    /// <summary>The duration the spectrogram maps across its width (the playhead uses it).</summary>
    public double SpectrogramDurationSeconds => _spectrogram?.Duration.TotalSeconds is > 0 and var d ? d : MediaDurationSeconds;

    /// <summary>Moves the player to <paramref name="seconds"/> (spectrogram click, transcript search).</summary>
    public void SeekTo(double seconds)
    {
        double clamped = Math.Max(0, MediaDurationSeconds > 0 ? Math.Min(seconds, MediaDurationSeconds) : seconds);
        MediaPositionSeconds = clamped;
        MediaSeekRequested?.Invoke(this, clamped);
    }

    /// <summary>Sets the selected range from two positions on the spectrogram.</summary>
    public void SetSpectrogramSelection(double x1, double x2, double shownWidth)
    {
        double a = SpectrogramTimeAt(Math.Min(x1, x2), shownWidth).TotalSeconds;
        double b = SpectrogramTimeAt(Math.Max(x1, x2), shownWidth).TotalSeconds;
        if (b - a < 0.05)
        {
            ClearSpectrogramSelection();
            return;
        }

        _selectionStartSeconds = a;
        _selectionEndSeconds = b;
        NotifySelection();
    }

    public void ClearSpectrogramSelection()
    {
        _selectionStartSeconds = null;
        _selectionEndSeconds = null;
        NotifySelection();
    }

    /// <summary>Ctrl+F in the popup: opens the transcript search when a media preview is open. False otherwise.</summary>
    public bool BeginTranscriptSearch()
    {
        if (!IsOpen || !IsMediaPreview)
        {
            return false;
        }

        IsTranscriptSearchOpen = true;
        RunTranscriptSearch();
        return true;
    }

    /// <summary>Renders the spectrogram of the current audio (progress + Cancel in the popup).</summary>
    public async Task LoadSpectrogramAsync()
    {
        string? path = ResolvedPath;
        if (_elementTools?.Spectrogram is not { } port || string.IsNullOrWhiteSpace(path) || !await QuickDisk.FileExistsAsync(path))
        {
            SpectrogramStatus = "The spectrogram is not available for this file.";
            return;
        }

        _spectrogramCts?.Cancel();
        _spectrogramCts?.Dispose();
        _spectrogramCts = new CancellationTokenSource();
        CancellationToken ct = _spectrogramCts.Token;
        IsSpectrogramLoading = true;
        SpectrogramStatus = "Rendering spectrogram…";
        try
        {
            AiResult<SpectrogramImage> result = await Task.Run(() => port.RenderAsync(path, SpectrogramRequest.Default, ct), ct);
            if (ct.IsCancellationRequested || !string.Equals(path, ResolvedPath, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            if (!result.IsSuccess)
            {
                SpectrogramStatus = result.Message ?? "The spectrogram could not be rendered.";
                return;
            }

            _spectrogram = result.Value;
            SpectrogramSource = PngImages.Decode(result.Value!.Png);
            SpectrogramStatus = SpectrogramSource is null ? "The spectrogram could not be shown." : null;
            OnPropertyChanged(nameof(SpectrogramDurationSeconds));
        }
        catch (OperationCanceledException)
        {
            SpectrogramStatus = "Cancelled.";
        }
        finally
        {
            IsSpectrogramLoading = false;
        }
    }

    /// <summary>
    /// Cuts the selected range into a new file (progress + Cancel), shows its length, and on approval adds it as a new
    /// Audio card linked to the previewed one. The original recording is not changed.
    /// </summary>
    public async Task CutSelectionToNewCardAsync()
    {
        string? input = ResolvedPath;
        if (_elementTools?.AudioClipEditor is not { } editor || CurrentItem is not AudioElementViewModel source ||
            !HasSpectrogramSelection || string.IsNullOrWhiteSpace(input) || !await QuickDisk.FileExistsAsync(input) || !HasSpectrogramSelection ||
            source.Host?.CreateActionContext().Board is not { } board)
        {
            return;
        }

        TimeSpan start = TimeSpan.FromSeconds(_selectionStartSeconds!.Value);
        TimeSpan end = TimeSpan.FromSeconds(_selectionEndSeconds!.Value);
        string output = source.AllocateDerivedAudioFile(out string relativePath);

        _cutCts?.Dispose();
        _cutCts = new CancellationTokenSource();
        CancellationToken ct = _cutCts.Token;
        IsCutting = true;
        AiResult<AudioClipResult>? result = null;
        try
        {
            result = await Task.Run(() => editor.CutRangeAsync(input, output, start, end, ct), ct);
        }
        catch (OperationCanceledException)
        {
            // Discarded below.
        }
        finally
        {
            IsCutting = false;
        }

        string range = $"{FormatClock(start.TotalSeconds)}–{FormatClock(end.TotalSeconds)}";
        if (ct.IsCancellationRequested || result is not { IsSuccess: true } || !await QuickDisk.FileExistsAsync(output))
        {
            await source.DiscardDerivedFileAsync(relativePath);
            if (!ct.IsCancellationRequested)
            {
                _notifications.Publish("Cut Audio", result?.Message ?? "The range could not be cut.", ToastSeverity.Warning, NotificationCategory.Feature);
            }

            return;
        }

        bool keep = await _elementTools.ConfirmAsync(
            "Cut audio: result ready",
            $"The range {range} ({result.Value!.ResultDuration.TotalSeconds:0.0} s) is ready.\n\nAdd it as a new Audio card linked to \"{source.Title}\"? The original recording is not changed.",
            "Add as new card");
        if (!keep)
        {
            await source.DiscardDerivedFileAsync(relativePath);
            return;
        }

        await board.AddDerivedFileCardAsync(
            source,
            CanvasItemType.Audio,
            relativePath,
            $"{source.Title} ({range})",
            range,
            durationMs: (long)result.Value.ResultDuration.TotalMilliseconds,
            mimeType: "audio/wav");
        ClearSpectrogramSelection();
    }

    private void InitializeAudioTools()
    {
        ToggleSpectrogramCommand = new AsyncRelayCommand(ToggleSpectrogramAsync, () => CanShowSpectrogram, ex => _notifications.ReportCrash("Spectrogram", ex));
        CutSelectionCommand = new AsyncRelayCommand(
            CutSelectionToNewCardAsync,
            () => HasSpectrogramSelection && _elementTools?.AudioClipEditor is not null && !IsCutting,
            ex => _notifications.ReportCrash("Cut Audio", ex));
        ClearSelectionCommand = new RelayCommand(ClearSpectrogramSelection, () => HasSpectrogramSelection);
        CancelAudioToolCommand = new RelayCommand(() =>
        {
            _spectrogramCts?.Cancel();
            _cutCts?.Cancel();
        });
        OpenTranscriptSearchCommand = new RelayCommand(() => BeginTranscriptSearch());
        CloseTranscriptSearchCommand = new RelayCommand(CloseTranscriptSearch);
        FindNextInTranscriptCommand = new RelayCommand(() => StepMatch(+1));
        FindPreviousInTranscriptCommand = new RelayCommand(() => StepMatch(-1));

        // The spectrogram button depends on the preview kind and file, which change after the tools are reset.
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(Kind) or nameof(ResolvedPath) or nameof(CurrentItem))
            {
                OnPropertyChanged(nameof(CanShowSpectrogram));
                (ToggleSpectrogramCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
            }
        };
    }

    private async Task ToggleSpectrogramAsync()
    {
        if (IsSpectrogramVisible)
        {
            IsSpectrogramVisible = false;
            return;
        }

        IsSpectrogramVisible = true;
        if (_spectrogram is null)
        {
            await LoadSpectrogramAsync();
        }
    }

    /// <summary>Called whenever the preview opens or closes: drops the previous audio's spectrogram, selection and search.</summary>
    private void ResetAudioTools()
    {
        _spectrogramCts?.Cancel();
        _cutCts?.Cancel();
        _spectrogram = null;
        SpectrogramSource = null;
        SpectrogramStatus = null;
        IsSpectrogramVisible = false;
        IsSpectrogramLoading = false;
        _selectionStartSeconds = null;
        _selectionEndSeconds = null;
        NotifySelection();
        CloseTranscriptSearch();
        OnPropertyChanged(nameof(CanShowSpectrogram));
        (ToggleSpectrogramCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
    }

    private void NotifySelection()
    {
        OnPropertyChanged(nameof(SelectionStartSeconds));
        OnPropertyChanged(nameof(SelectionEndSeconds));
        OnPropertyChanged(nameof(HasSpectrogramSelection));
        OnPropertyChanged(nameof(SpectrogramSelectionLabel));
        (CutSelectionCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
        (ClearSelectionCommand as RelayCommand)?.NotifyCanExecuteChanged();
    }

    private void CloseTranscriptSearch()
    {
        IsTranscriptSearchOpen = false;
        _transcriptSearchQuery = string.Empty;
        OnPropertyChanged(nameof(TranscriptSearchQuery));
        foreach (TranscriptSegmentItemViewModel segment in TranscriptSegments)
        {
            segment.IsSearchMatch = false;
        }

        _searchMatches.Clear();
        _currentMatch = -1;
        TranscriptSearchStatus = string.Empty;
    }

    /// <summary>Marks the transcript segments matching the query (exact, Arabic-folded, romanized, then typo-tolerant).</summary>
    private void RunTranscriptSearch()
    {
        _searchMatches.Clear();
        _currentMatch = -1;
        string query = _transcriptSearchQuery.Trim();
        foreach (TranscriptSegmentItemViewModel segment in TranscriptSegments)
        {
            bool match = query.Length > 0 && TranscriptMatches(query, segment.Text);
            segment.IsSearchMatch = match;
            if (match)
            {
                _searchMatches.Add(segment);
            }
        }

        if (TranscriptSegments.Count == 0)
        {
            TranscriptSearchStatus = "Load the transcript first (Transcript Scrubber).";
            return;
        }

        if (query.Length == 0)
        {
            TranscriptSearchStatus = "Type to find in the transcript";
            return;
        }

        if (_searchMatches.Count == 0)
        {
            TranscriptSearchStatus = "No matches";
            return;
        }

        StepMatch(+1);
    }

    private bool TranscriptMatches(string query, string text) =>
        _elementTools?.TextSearch is { } matcher
            ? matcher.Find(query, text, 0, TextSearchOptions.Default) is not null
            : text.Contains(query, StringComparison.CurrentCultureIgnoreCase);

    private void StepMatch(int direction)
    {
        if (_searchMatches.Count == 0)
        {
            return;
        }

        _currentMatch = (_currentMatch + direction + _searchMatches.Count) % _searchMatches.Count;
        TranscriptSegmentItemViewModel segment = _searchMatches[_currentMatch];
        TranscriptSearchStatus = $"{_currentMatch + 1} of {_searchMatches.Count}";
        SeekToSegmentCommand.Execute(segment);
    }

    private static string FormatClock(double seconds)
    {
        TimeSpan span = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return span.TotalHours >= 1 ? span.ToString(@"h\:mm\:ss") : span.ToString(@"m\:ss\.f");
    }

}
