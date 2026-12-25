using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.IO;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using Maswadda.App.CanvasLayer;
using Maswadda.App.ViewModels;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Maswadda.Application.Sharing;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Infrastructure.Configuration;
using Maswadda.Infrastructure.Storage;
using Microsoft.Extensions.Logging.Abstractions;

namespace Maswadda.App.Sharing;

/// <summary>A card on its way from a shared pad to a pad of the guest, with the bytes of its file.</summary>
public sealed record CopiedCard(SharedCard Card, byte[]? File, string? Extension);

/// <summary>
/// The owner's pad on the guest's screen. It is drawn by the normal board view, on services that keep nothing
/// (<see cref="GuestPorts"/>), and lives only as long as its window.
/// </summary>
public sealed class SharedPadViewModel : ObservableObject, IAsyncDisposable
{
    /// <summary>A small picture file can unpack to gigabytes.</summary>
    private const long MaxPixels = 120_000_000;
    private const long MaxSessionBytes = 500L * 1024 * 1024;

    /// <summary>Files that a program opens and does not run.</summary>
    private static readonly FrozenSet<string> HarmlessFiles = new[]
    {
        ".pdf", ".txt", ".md", ".csv", ".json", ".xml", ".docx", ".xlsx", ".pptx", ".zip", ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".mp3", ".wav", ".m4a", ".ogg", ".mp4", ".webm",
        ".mov"
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private readonly PadVisit _visit;
    private readonly IUiDeliveryBus _bus;
    private readonly IDateTimeProvider _clock;
    private readonly GuestFolder _folder;
    private readonly LocalVaultStorageService _vault;
    private readonly Func<IReadOnlyList<CopiedCard>, IReadOnlyList<SharedLine>, Task<string>>? _copy;
    private readonly CancellationTokenSource _closed = new();
    private readonly ConcurrentQueue<PadVisitStep> _steps = new();
    private readonly SemaphoreSlim _wanted = new(0, 1);

    // The ids on the screen are not the owner's: visiting one's own pad must not mix with the open one.
    private readonly byte[] _idMask = Guid.NewGuid().ToByteArray();
    private readonly Guid _boardId = Guid.NewGuid();
    private readonly Dictionary<Guid, SharedCard> _cards = [];
    private readonly Dictionary<Guid, SharedLine> _lines = [];
    private readonly Dictionary<string, string?> _files = [];
    private SharedPadLook _look = new();
    private string? _background;
    private string _message = string.Empty;
    private bool _isShown;
    private long _sessionBytes;

    public SharedPadViewModel(
        PadVisit visit, IUiDeliveryBus bus, ISettingsService settings, IDateTimeProvider clock, string dataDirectory,
        Func<IReadOnlyList<CopiedCard>, IReadOnlyList<SharedLine>, Task<string>>? copy = null)
    {
        _visit = visit ?? throw new ArgumentNullException(nameof(visit));
        _bus = bus ?? throw new ArgumentNullException(nameof(bus));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _copy = copy;
        _folder = new GuestFolder(dataDirectory);
        _vault = new LocalVaultStorageService(new MaswaddaStorageOptions { DataDirectory = _folder.DirectoryPath });
        Backgrounds = new BackgroundImageStore(Path.Combine(_folder.DirectoryPath, "Backgrounds"));
        Board = NewBoard(new GuestPorts(settings));
        ZoomInCommand = new RelayCommand(Board.ZoomIn);
        ZoomOutCommand = new RelayCommand(Board.ZoomOut);
        FitCommand = new RelayCommand(Board.FitToContent);
        CopyAllCommand = new AsyncRelayCommand(() => CopyAsync([.. _cards.Values]), () => MayCopy, ex => Message = $"Could not copy: {ex.Message}");
        visit.Changed += OnVisitChanged;
        visit.Stepped += OnStepped;
    }

    public BoardViewModel Board { get; }

    public BackgroundImageStore Backgrounds { get; }

    public ICommand ZoomInCommand { get; }

    public ICommand ZoomOutCommand { get; }

    public ICommand FitCommand { get; }

    public AsyncRelayCommand CopyAllCommand { get; }

    public string Title => _look.Title.Length == 0 ? "Shared pad" : _look.Title;

    public string OwnerText => _visit.People is [var owner, ..] ? $"Shared by {owner}" : string.Empty;

    /// <summary>Who is there, the guest marked.</summary>
    public string PeopleText => string.Join(", ", _visit.People.Select(p => p == _visit.Name ? $"{p} (you)" : p));

    public bool MayCopy => IsLive && _visit.MayCopy && _copy is not null && _isShown;

    public bool IsLive => _visit.State == VisitState.Live;

    public bool IsEnded => _visit.State == VisitState.Ended;

    /// <summary>Words over the pad while there is nothing live to look at; null when all is well.</summary>
    public string? Notice => _visit.State switch
    {
        VisitState.Connecting => "Connecting…",
        VisitState.Waiting => "Waiting for the owner to let you in…",
        VisitState.Lost or VisitState.Ended => _visit.Problem ?? "Closed.",
        _ => null
    };

    /// <summary>What a copy did.</summary>
    public string Message
    {
        get => _message;
        private set => SetProperty(ref _message, value);
    }

    public void Start()
    {
        _visit.Start();
        _ = Task.Run(FetchPicturesAsync);
    }

    /// <summary>The card at a place on the pad, the top one first.</summary>
    public SharedCard? CardAt(double x, double y)
    {
        CanvasItemViewModel? top = Board.Items.Where(i => x >= i.X && x <= i.X + i.Width && y >= i.Y && y <= i.Y + i.EffectiveHeight).MaxBy(i => i.ZIndex);
        return top is null ? null : _cards.GetValueOrDefault(Map(top.Id));
    }

    public async Task CopyAsync(IReadOnlyList<SharedCard> cards)
    {
        ArgumentNullException.ThrowIfNull(cards);
        if (!MayCopy || _copy is null || cards.Count == 0)
        {
            return;
        }

        Message = "Copying…";
        var copied = new List<CopiedCard>();
        int left = 0;
        foreach (SharedCard card in cards)
        {
            string? extension = null;
            byte[]? bytes = null;
            if (card.File is { } file)
            {
                bytes = await _visit.FetchAsync(card.Id, file, _closed.Token);
                bool isPicture = SharedCards.TypeOf(card) is { } type && SharedCards.ShowsPicture(type);
                extension = bytes is null ? null : isPicture ? SharedCards.PictureExtension(bytes) : Path.GetExtension(file.Name);
                if (extension is null || !HarmlessFiles.Contains(extension))
                {
                    left++;
                    continue;
                }
            }

            copied.Add(new CopiedCard(card, bytes, extension));
        }

        var ids = copied.Select(c => c.Card.Id).ToHashSet();
        string done = await _copy(copied, [.. _lines.Values.Where(l => ids.Contains(l.From) && ids.Contains(l.To))]);
        Message = left == 0 ? done : $"{done} Left out, because their file is missing, too large or could run: {left}.";
    }

    public async ValueTask DisposeAsync()
    {
        if (_closed.IsCancellationRequested)
        {
            return;
        }

        _visit.Changed -= OnVisitChanged;
        _visit.Stepped -= OnStepped;
        await _closed.CancelAsync();
        await _visit.DisposeAsync();
        Board.Unload();
        Board.Dispose();
        _folder.Dispose();
    }

    private void OnVisitChanged() => _ = _bus.RunOnUiAsync(() =>
    {
        OnPropertyChanged(string.Empty);
        CopyAllCommand.NotifyCanExecuteChanged();
        Wake();
    });

    private void OnStepped(PadVisitStep step)
    {
        _steps.Enqueue(step);
        _ = _bus.RunOnUiAsync(() =>
        {
            while (!_closed.IsCancellationRequested && _steps.TryDequeue(out PadVisitStep? next))
            {
                Show(next);
            }
        });
    }

    private void Show(PadVisitStep step)
    {
        if (step.IsWhole)
        {
            _cards.Clear();
            _lines.Clear();
        }

        var before = new List<CanvasItem>();
        var linesBefore = new List<CanvasConnection>();
        foreach (Guid id in step.Gone)
        {
            if (_cards.Remove(id, out SharedCard? card))
            {
                before.Add(ItemOf(card));
            }

            if (_lines.Remove(id, out SharedLine? line))
            {
                linesBefore.Add(LineOf(line));
            }
        }

        foreach (SharedLine line in step.Lines)
        {
            // A line is drawn again when it changes.
            if (_lines.TryGetValue(line.Id, out SharedLine? old))
            {
                linesBefore.Add(LineOf(old));
            }

            _lines[line.Id] = line;
        }

        step.Cards.ToList().ForEach(c => _cards[c.Id] = c);
        _look = step.Look ?? _look;
        string? background = BackgroundNow();
        if (!_isShown || step.IsWhole || background != _background)
        {
            _background = background;
            ShowAll();
        }
        else
        {
            Board.ApplyChangeToView(new CanvasChangeSet("Shared", before, [], linesBefore, []));
            Board.ApplyChangeToView(new CanvasChangeSet("Shared", [], [.. step.Cards.Select(ItemOf)], [], [.. step.Lines.Select(LineOf)]));
            Board.ClearSelection();
        }

        OnPropertyChanged(string.Empty);
        Wake();
    }

    private void ShowAll()
    {
        ViewportState place = _isShown ? ViewportState.Create(Board.PanX, Board.PanY, Board.Zoom) : ViewportState.Default;
        DateTimeOffset now = _clock.UtcNow;
        Board board = Domain.Entities.Board.Rehydrate(_boardId, Title, null, place, false, now, now, canvasBackgroundStyle: _background);
        Board.LoadSnapshot(new BoardSnapshot(board, [.. _cards.Values.Select(ItemOf)], [.. _lines.Values.Select(LineOf)]));
        if (!_isShown)
        {
            _isShown = true;
            Board.FitToContent();
            CopyAllCommand.NotifyCanExecuteChanged();
        }
    }

    private string? BackgroundNow()
    {
        if (_look.Background is null)
        {
            return null;
        }

        CanvasBackgroundSpec spec = CanvasBackgroundSpec.Parse(_look.Background);
        string? own = _look.Picture is null ? null : _files.GetValueOrDefault(_look.Picture.Tag);
        return (own is null ? spec : spec with { ImageKey = own }).Serialize();
    }

    // ---- Pictures ----

    private void Wake()
    {
        if (_wanted.CurrentCount == 0)
        {
            _wanted.Release();
        }
    }

    private async Task FetchPicturesAsync()
    {
        try
        {
            while (true)
            {
                await _wanted.WaitAsync(_closed.Token).ConfigureAwait(false);
                while (await NextMissingAsync().ConfigureAwait(false) is { } missing)
                {
                    byte[]? bytes = await _visit.FetchAsync(missing.Card, missing.File, _closed.Token).ConfigureAwait(false);
                    if (bytes is null && !IsLive)
                    {
                        break; // asked again when the connection is back
                    }

                    string? stored = await StoreAsync(missing.Card, bytes).ConfigureAwait(false);
                    await _bus.RunOnUiAsync(() => ShowPicture(missing.Card, missing.File.Tag, stored), _closed.Token).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // The window closed.
        }
    }

    private async Task<(Guid Card, SharedFile File)?> NextMissingAsync()
    {
        (Guid, SharedFile)? next = null;
        await _bus.RunOnUiAsync(
            () =>
            {
                if (!IsLive)
                {
                    return;
                }

                if (_look.Picture is { } background && !_files.ContainsKey(background.Tag))
                {
                    next = (Guid.Empty, background);
                }
                else if (_cards.Values.FirstOrDefault(c => c.File is { } file && SharedCards.TypeOf(c) is { } type && SharedCards.ShowsPicture(type) && !_files.ContainsKey(file.Tag)) is { } card)
                {
                    next = (card.Id, card.File!);
                }
            },
            _closed.Token).ConfigureAwait(false);
        return next;
    }

    private async Task<string?> StoreAsync(Guid card, byte[]? bytes)
    {
        if (bytes is null || SharedCards.PictureExtension(bytes) is not { } extension || _sessionBytes + bytes.Length > MaxSessionBytes || !IsReasonable(bytes))
        {
            return null;
        }

        _sessionBytes += bytes.Length;
        try
        {
            return card == Guid.Empty ? Backgrounds.ImportBytes(bytes) : await _vault.SaveBytesAsync(_boardId, extension, bytes, _closed.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }

    private static bool IsReasonable(byte[] bytes)
    {
        try
        {
            // Reads the sizes only.
            BitmapDecoder decoder = BitmapDecoder.Create(new MemoryStream(bytes), BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
            return decoder.Frames.Count > 0 && (long)decoder.Frames[0].PixelWidth * decoder.Frames[0].PixelHeight * Math.Max(1, decoder.Frames.Count / 10) <= MaxPixels;
        }
        catch (Exception ex) when (ex is NotSupportedException or FileFormatException or IOException or ArgumentException or OverflowException or System.Runtime.InteropServices.COMException)
        {
            return false;
        }
    }

    private void ShowPicture(Guid card, string tag, string? stored)
    {
        _files[tag] = stored;
        if (stored is null || _closed.IsCancellationRequested)
        {
            return;
        }

        if (card == Guid.Empty)
        {
            _background = BackgroundNow();
            ShowAll();
            return;
        }

        Board.ApplyChangeToView(new CanvasChangeSet("Shared", [], [.. _cards.Values.Where(c => c.File?.Tag == tag).Select(ItemOf)], [], []));
        Board.ClearSelection();
    }

    // ---- The guest's own copies ----

    private Guid Map(Guid id)
    {
        byte[] bytes = id.ToByteArray();
        for (int i = 0; i < bytes.Length; i++)
        {
            bytes[i] ^= _idMask[i];
        }

        return new Guid(bytes);
    }

    private CanvasItem ItemOf(SharedCard card) =>
        SharedCards.ToItem(SharedCards.MapIds(card, Map), Map(card.Id), _boardId, _clock.UtcNow, card.File is { } file ? _files.GetValueOrDefault(file.Tag) : null);

    private CanvasConnection LineOf(SharedLine line) =>
        CanvasConnection.Rehydrate(Map(line.Id), _boardId, Map(line.From), Map(line.To), line.Label, (ConnectionStyle)line.Style, _clock.UtcNow);

    private BoardViewModel NewBoard(GuestPorts nothing)
    {
        var operations = new OperationTracker(_clock, NullLogger<OperationTracker>.Instance);
        var preview = new QuickPreviewViewModel(new QuickPreviewResolver(_vault), nothing, nothing, _bus, nothing, NullLogger<QuickPreviewViewModel>.Instance);
        return new BoardViewModel(
            new BoardWorkspaceService(nothing, nothing, nothing, _vault, _clock, NullLogger<BoardWorkspaceService>.Instance, operations),
            new ItemCaptureService(nothing, nothing, _vault, nothing, _clock, NullLogger<ItemCaptureService>.Instance, operations),
            new SpatialSelectionService(nothing, nothing, _vault, _clock, operations),
            _vault, nothing, _clock, nothing, operations, _bus, nothing, preview, NullLogger<BoardViewModel>.Instance);
    }
}
