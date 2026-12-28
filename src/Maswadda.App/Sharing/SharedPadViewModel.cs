using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Maswadda.App.Actions;
using Maswadda.App.CanvasLayer;
using Maswadda.App.Elements;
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

/// <summary>A change that the owner's side did not take, with what the guest had written.</summary>
public sealed record NotSaved(string Reason, string? Text)
{
    public bool HasText => Text is not null;
}

/// <summary>
/// The owner's pad on the guest's screen. It is drawn by the normal board view, on services that keep nothing
/// (<see cref="GuestPorts"/>), and lives only as long as its window.
/// </summary>
public sealed class SharedPadViewModel : ObservableObject, IAsyncDisposable, ICardActionProvider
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
    private readonly Dictionary<string, string?> _files = [];
    private readonly Action<string>? _copyText;
    private readonly CanvasChangeHistory _history;
    private Guid? _typedIn;
    private ShareRight _right;
    private bool _hasAsked;
    private bool _mayEdit;
    private bool _mayAskAgain = true;
    private SharedPadLook _look = new();
    private string? _background;
    private string _message = string.Empty;
    private bool _isShown;
    private long _sessionBytes;

    public SharedPadViewModel(
        PadVisit visit, IUiDeliveryBus bus, ISettingsService settings, IDateTimeProvider clock, string dataDirectory,
        Func<IReadOnlyList<CopiedCard>, IReadOnlyList<SharedLine>, Task<string>>? copy = null, Action<string>? copyText = null, IDialogService? dialogs = null)
    {
        _visit = visit ?? throw new ArgumentNullException(nameof(visit));
        _bus = bus ?? throw new ArgumentNullException(nameof(bus));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _copy = copy;
        _copyText = copyText;
        _folder = new GuestFolder(dataDirectory);
        _vault = new LocalVaultStorageService(new MaswaddaStorageOptions { DataDirectory = _folder.DirectoryPath });
        Backgrounds = new BackgroundImageStore(Path.Combine(_folder.DirectoryPath, "Backgrounds"));
        var store = new GuestStore(visit, Map, ItemOf, LineOf, OnUnsent) { IsBehind = ids => _steps.Any(s => s.Foreign.Any(ids.Contains)) };
        _history = new CanvasChangeHistory(store, store);
        Board = NewBoard(new GuestPorts(settings, text => Message = text), store, dialogs);
        Dialog = dialogs as DialogViewModel;
        Board.AttachHistory(new CardGraphRewriter(store, store, _vault, _clock, _history, DefaultCardPlainTextProvider.Instance), _history);
        Board.ShowAsGuest(GuestActions.Allows);
        Board.CardActionProviders.Add(this);
        ZoomInCommand = new RelayCommand(Board.ZoomIn);
        ZoomOutCommand = new RelayCommand(Board.ZoomOut);
        FitCommand = new RelayCommand(Board.FitToContent);
        CopyAllCommand = new AsyncRelayCommand(() => CopyAsync(_visit.Cards), () => MayCopy, ex => Message = $"Could not copy: {ex.Message}");
        AskCommand = new AsyncRelayCommand(AskAsync, () => CanAsk);
        CopyTextCommand = new RelayCommand<NotSaved>(n => _copyText?.Invoke(n?.Text ?? string.Empty));
        DismissCommand = new RelayCommand<NotSaved>(n => NotSaved.Remove(n!));
        visit.Changed += OnVisitChanged;
        visit.Stepped += OnStepped;
        visit.EditRefused += OnEditRefused;
    }

    /// <summary>The guest may not edit any more, or somebody else has the card: the keyboard must leave the cards.</summary>
    public event Action? LeaveCards;

    public BoardViewModel Board { get; }

    /// <summary>The questions of the guest's own window.</summary>
    public DialogViewModel? Dialog { get; }

    public BackgroundImageStore Backgrounds { get; }

    public ICommand ZoomInCommand { get; }

    public ICommand ZoomOutCommand { get; }

    public ICommand FitCommand { get; }

    public AsyncRelayCommand CopyAllCommand { get; }

    public AsyncRelayCommand AskCommand { get; }

    public ICommand CopyTextCommand { get; }

    public ICommand DismissCommand { get; }

    /// <summary>Changes that were not taken. They stay until the guest has read them, because their text is nowhere else.</summary>
    public ObservableCollection<NotSaved> NotSaved { get; } = [];

    /// <summary>The kinds of cards a guest can add: the basic ones. A guest has no switch on a card, so tasks have a line of their own.</summary>
    public static IReadOnlyList<ElementDefinition> Addable { get; } =
    [
        .. new[] { CanvasItemType.Text, CanvasItemType.BulletList, CanvasItemType.TaskList, CanvasItemType.Table, CanvasItemType.Code, CanvasItemType.Link }
            .Select(ElementRegistry.Default.Get)
    ];

    public bool MayEdit => _visit.MayEdit && _isShown;

    public string RightText => _visit.Right == ShareRight.Control ? "Can control" : "Preview only";

    public string RightHint => _visit.Right == ShareRight.Control
        ? "You can add, change and delete ordinary cards and lines. The pad itself, and cards that open or run something, stay with the owner."
        : "You can look around and zoom. Ask the owner for control to change something.";

    public bool CanAsk => IsLive && _visit.Right == ShareRight.Preview && !_visit.HasAsked && _mayAskAgain;

    public bool IsAskShown => IsLive && _visit.Right == ShareRight.Preview;

    public string AskText => _visit.HasAsked ? "Asked for control…" : "Ask for control";

    /// <summary>What the owner's side has not confirmed; null when everything is saved.</summary>
    public string? UnsavedText => _visit.UnsavedCount switch
    {
        0 => null,
        _ when IsLive => "Saving…",
        1 => "1 change is not saved yet",
        var count => $"{count} changes are not saved yet"
    };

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

    /// <summary>What the last action did.</summary>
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
        CanvasItemViewModel? top = Board.CardAt(x, y);
        return top is null ? null : _visit.Card(Map(top.Id));
    }

    public async Task CopyAsync(IReadOnlyList<SharedCard> cards)
    {
        ArgumentNullException.ThrowIfNull(cards);
        if (!MayCopy || _copy is null || cards.Count == 0)
        {
            return;
        }

        // A panel takes its cards along.
        HashSet<Guid> panels = [.. cards.Where(c => SharedCards.TypeOf(c) == CanvasItemType.Panel).Select(c => c.Id)];
        cards = [.. cards, .. _visit.Cards.Where(c => c.In is { } panel && panels.Contains(panel) && cards.All(o => o.Id != c.Id))];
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
        string done = await _copy(copied, [.. _visit.Lines.Where(l => ids.Contains(l.From) && ids.Contains(l.To))]);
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
        _visit.EditRefused -= OnEditRefused;
        await _closed.CancelAsync();
        await _visit.DisposeAsync();
        Board.Unload();
        Board.Dispose();
        _folder.Dispose();
    }

    private void OnVisitChanged()
    {
        // As it is now: a quick no may already be there when the screen has its turn.
        bool hasAsked = _visit.HasAsked;
        _ = _bus.RunOnUiAsync(() => ShowVisit(hasAsked));
    }

    private void ShowVisit(bool hasAsked)
    {
        if (_closed.IsCancellationRequested)
        {
            return;
        }

        if (_hasAsked && !hasAsked && IsLive && _visit.Right == ShareRight.Preview)
        {
            Message = "The owner did not give you control. You can ask again in a minute.";
        }

        _hasAsked = hasAsked;
        ShowRight();
        ShowHolds();
        OnPropertyChanged(string.Empty);
        CopyAllCommand.NotifyCanExecuteChanged();
        AskCommand.NotifyCanExecuteChanged();
        Wake();
    }

    private void OnStepped(PadVisitStep step)
    {
        _steps.Enqueue(step);
        _ = _bus.RunOnUiAsync(ShowSteps);
    }

    private void ShowSteps()
    {
        while (!_closed.IsCancellationRequested && _steps.TryDequeue(out PadVisitStep? next))
        {
            Show(next);
        }
    }

    private void Show(PadVisitStep step)
    {
        _look = step.Look ?? _look;
        if (!_isShown || step.IsWhole)
        {
            ShowWhole(step);
        }
        else
        {
            HashSet<Guid> gone = [.. step.Gone.Select(Map)];
            HashSet<Guid> lines = [.. gone, .. step.Lines.Select(l => Map(l.Id))];
            Board.MirrorOthers(
                new CanvasChangeSet(
                    "Shared",
                    [.. Board.Items.Where(i => gone.Contains(i.Id)).Select(i => i.Model)],
                    [],
                    // A line is drawn again when it changes.
                    [.. Board.Connections.Where(c => lines.Contains(c.Id)).Select(c => c.Model)],
                    []));
            Board.MirrorOthers(new CanvasChangeSet("Shared", [], [.. step.Cards.Select(ItemOf)], [], [.. step.Lines.Select(LineOf)]), _typedIn);
        }

        if (step.Foreign.Count > 0)
        {
            List<Guid> foreign = [.. step.Foreign.Select(Map)];
            _history.ChangedByOthers(_boardId, foreign, foreign, "somebody else");
        }

        ShowBackground();
        ShowHolds();
        OnPropertyChanged(string.Empty);
        Wake();
    }

    /// <summary>After a lost connection too: what the guest looks at and has selected stays, as far as it is still there.</summary>
    private void ShowWhole(PadVisitStep step)
    {
        if (_isShown)
        {
            Board.MirrorOthers(
                new CanvasChangeSet(
                    "Shared", [.. Board.Items.Select(i => i.Model)], [.. step.Cards.Select(ItemOf)], [.. Board.Connections.Select(c => c.Model)], [.. step.Lines.Select(LineOf)]),
                _typedIn);
            return;
        }

        DateTimeOffset now = _clock.UtcNow;
        Board board = Domain.Entities.Board.Rehydrate(_boardId, Title, null, ViewportState.Default, false, now, now, canvasBackgroundStyle: _background = BackgroundNow());
        Board.LoadSnapshot(new BoardSnapshot(board, [.. step.Cards.Select(ItemOf)], [.. step.Lines.Select(LineOf)]));
        _isShown = true;
        Board.FitToContent();
        ShowRight();
        CopyAllCommand.NotifyCanExecuteChanged();
    }

    private void ShowBackground()
    {
        if (BackgroundNow() is var now && now != _background)
        {
            _background = now;
            Board.ShowBackground(now);
        }
    }

    // ---- Control ----

    /// <summary>Keeps a card for the guest while they type in it. False when somebody else types there.</summary>
    public bool TypeIn(Guid? card)
    {
        Guid? theirs = card is { } id ? Map(id) : null;
        if (theirs is { } wanted && _visit.Locks.ContainsKey(wanted))
        {
            _typedIn = null;
            return false;
        }

        _typedIn = card;
        _ = _visit.TypeInAsync(theirs);
        return true;
    }

    /// <summary>Adds a card in the middle of what the guest sees.</summary>
    public async Task AddAsync(CanvasItemType type)
    {
        if (!MayEdit || !Addable.Any(d => d.Type == type))
        {
            return;
        }

        System.Windows.Point center = Board.GetViewportCenterWorld();
        if (type == CanvasItemType.Link)
        {
            // The app asks for the address in a window; here it is typed in the card.
            CanvasItemViewModel? link = await Board.CreateLinkAtAsync(center.X - 130, center.Y - 60, "https://example.com");
            if (link is not null)
            {
                link.IsEditing = true;
            }

            return;
        }

        await Board.CreateRegisteredElementAsync(type, center, NoQuestions.Instance);
    }

    /// <summary>
    /// Saves what is being typed and waits a moment for the owner's side. False when something is still not saved, or was
    /// not taken and its text is nowhere else; the guest is told, and may close all the same.
    /// </summary>
    public async Task<bool> SaveBeforeLeavingAsync()
    {
        LeaveCards?.Invoke();
        await Board.CommitAllEditsAsync();
        for (int i = 0; i < 30 && (i == 0 || _visit is { UnsavedCount: > 0, State: VisitState.Live }); i++)
        {
            await Task.Delay(100);
        }

        if (_visit.UnsavedCount > 0)
        {
            Message = $"{UnsavedText}. Wait until the owner is reachable, or close again to leave without {(_visit.UnsavedCount == 1 ? "it" : "them")}.";
            return false;
        }

        if (NotSaved.Any(n => n.HasText))
        {
            Message = "The text above is not on the pad. Copy it if you need it, or close again to leave without it.";
            return false;
        }

        return true;
    }

    /// <summary>In the card's own menu, which a guest with control gets.</summary>
    void ICardActionProvider.ContributeCardActions(CanvasItemViewModel element, ActionList actions, ElementActionContext context)
    {
        if (MayCopy && _visit.Card(Map(element.Id)) is { } card)
        {
            actions.Add(new ActionDescriptor(GuestActions.CopyToMyPad, "Copy to My Pad", new AsyncRelayCommand(() => CopyAsync([card])))
            {
                Group = ActionGroups.Edit, Placement = ActionPlacement.ContextMenu, ToolTip = "Puts a copy on the pad that is open in your Maswadda"
            });
        }
    }

    private async Task AskAsync()
    {
        _mayAskAgain = false;
        OnPropertyChanged(string.Empty);
        await _visit.AskForControlAsync();
        _ = Task.Delay(ShareOptions.Default.AskAgain, _closed.Token).ContinueWith(
            _ => _bus.RunOnUiAsync(() =>
            {
                _mayAskAgain = true;
                OnPropertyChanged(string.Empty);
                AskCommand.NotifyCanExecuteChanged();
            }),
            _closed.Token, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);
    }

    private void ShowRight()
    {
        ShareRight right = _visit.Right;
        if (right != _right)
        {
            Message = right == ShareRight.Control ? "The owner lets you change this pad." : "You can only look now. The owner changed that.";
            _mayAskAgain = true;
        }

        _right = right;
        Board.FilesElsewhereText = MayCopy ? "The file stays with the owner. You may copy the card." : "The file stays with the owner.";
        if (_mayEdit == MayEdit)
        {
            return;
        }

        _mayEdit = MayEdit;
        if (!_mayEdit)
        {
            // First, so that what is being typed is still sent, waits for the connection, or is handed back.
            LeaveCards?.Invoke();
            _ = Board.CommitAllEditsAsync();
            Board.CancelConnectMode();
            Board.ClearSelection();
        }
    }

    private void ShowHolds()
    {
        IReadOnlyDictionary<Guid, string> locks = _visit.Locks;
        if (_typedIn is { } mine && locks.ContainsKey(Map(mine)))
        {
            _typedIn = null;
            LeaveCards?.Invoke();
        }

        foreach (CanvasItemViewModel item in Board.Items)
        {
            item.IsFixed = _visit.Card(Map(item.Id)) is { } card && SharedCards.TypeOf(card) is null;
        }

        Board.ShowHolds(id => locks.GetValueOrDefault(Map(id)));
    }

    private void OnUnsent(GuestStore.Unsent unsent)
    {
        ShowSteps();
        ShowAgain(unsent.Ids);
        if (unsent.Why is not null)
        {
            Tell(unsent.Why, unsent.Written?.Title, unsent.Written?.Text, unsent.Written?.Kind);
        }
    }

    private void OnEditRefused(RefusedEdit refused) => _ = _bus.RunOnUiAsync(() =>
    {
        // The step that shows the pad without the refused change came first.
        ShowSteps();
        if (_typedIn is { } typed && refused.Ids.Contains(Map(typed)))
        {
            _typedIn = null;
            ShowAgain([typed]);
            LeaveCards?.Invoke();
        }

        // A running timer goes on at every guest by itself; whoever was second has nothing to know.
        if (refused.Kind != nameof(CanvasItemType.Timer))
        {
            Tell(refused.Why, refused.Title, refused.Text, refused.Kind);
        }
    });

    private void Tell(string why, string? title, string? text, string? kind)
    {
        string reason = why switch
        {
            ShareRefusal.Preview => IsEnded ? "the pad is not shared with you any more" : "you can only look now",
            ShareRefusal.Changed => "somebody changed the card at the same moment",
            ShareRefusal.Locked => "somebody else is typing in the card",
            ShareRefusal.Gone => IsEnded ? "the pad is not shared with you any more" : "somebody deleted the card",
            ShareRefusal.Kind => "guests cannot add or store this here. Pictures and files cannot be added as a guest",
            ShareRefusal.Size => "it is too large",
            ShareRefusal.Full => "the pad is full",
            _ => "the owner's Maswadda could not store it"
        };
        // Many cards keep JSON; the guest wants the words in it.
        string? written = Enum.TryParse(kind, out CanvasItemType type) ? ElementRegistry.Default.Get(type).LoadCore(text)?.ToPlainText() ?? text : text;
        NotSaved.Add(new NotSaved($"“{(string.IsNullOrWhiteSpace(title) ? "Card" : title)}” was not saved: {reason}.", string.IsNullOrWhiteSpace(written) ? null : written));
    }

    /// <summary>Shows cards and lines the way they are for everybody, whatever the guest just did to them.</summary>
    private void ShowAgain(IReadOnlyList<Guid> ids)
    {
        HashSet<Guid> wanted = [.. ids];
        List<CanvasItem> cards = [.. ids.Select(id => _visit.Card(Map(id))).OfType<SharedCard>().Select(ItemOf)];
        foreach (CanvasItemViewModel item in Board.Items.Where(i => wanted.Contains(i.Id)))
        {
            item.IsEditing = false;
        }

        Board.MirrorOthers(new CanvasChangeSet(
            "Shared",
            [.. Board.Items.Where(i => wanted.Contains(i.Id)).Select(i => i.Model)],
            cards,
            [.. Board.Connections.Where(c => wanted.Contains(c.Id)).Select(c => c.Model)],
            [.. _visit.Lines.Select(LineOf).Where(l => wanted.Contains(l.Id) || wanted.Contains(l.SourceItemId) || wanted.Contains(l.TargetItemId))]));
        ShowHolds();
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
                else if (_visit.Cards.FirstOrDefault(c => c.File is { } file && SharedCards.TypeOf(c) is { } type && SharedCards.ShowsPicture(type) && !_files.ContainsKey(file.Tag)) is { } card)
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
            ShowBackground();
            return;
        }

        Board.MirrorOthers(new CanvasChangeSet("Shared", [], [.. _visit.Cards.Where(c => c.File?.Tag == tag).Select(ItemOf)], [], []), _typedIn);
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
        SharedCards.ToItem(card with { In = card.In is { } panel ? Map(panel) : null }, Map(card.Id), _boardId, _clock.UtcNow, card.File is { } file ? _files.GetValueOrDefault(file.Tag) : null);

    private CanvasConnection LineOf(SharedLine line) =>
        CanvasConnection.Rehydrate(Map(line.Id), _boardId, Map(line.From), Map(line.To), line.Label, (ConnectionStyle)line.Style, _clock.UtcNow);

    private BoardViewModel NewBoard(GuestPorts nothing, GuestStore store, IDialogService? dialogs)
    {
        var operations = new OperationTracker(_clock, NullLogger<OperationTracker>.Instance);
        var preview = new QuickPreviewViewModel(new QuickPreviewResolver(_vault), nothing, nothing, _bus, nothing, NullLogger<QuickPreviewViewModel>.Instance);
        return new BoardViewModel(
            new BoardWorkspaceService(nothing, store, store, _vault, _clock, NullLogger<BoardWorkspaceService>.Instance, operations),
            new ItemCaptureService(store, store, _vault, nothing, _clock, NullLogger<ItemCaptureService>.Instance, operations),
            new SpatialSelectionService(store, store, _vault, _clock, operations),
            _vault, nothing, _clock, nothing, operations, _bus, nothing, preview, NullLogger<BoardViewModel>.Instance, dialogService: dialogs, appServices: nothing);
    }

    /// <summary>The app asks for files, folders and pads in its own windows; a guest gets none of them.</summary>
    private sealed class NoQuestions : IElementCreationServices
    {
        public static NoQuestions Instance { get; } = new();

        public Task<string?> PromptAsync(string title, string message, string initialValue = "", string? placeholder = null, string confirmLabel = "Add") => Task.FromResult<string?>(null);

        public Task<ElementBoardChoice?> PickBoardAsync(string title) => Task.FromResult<ElementBoardChoice?>(null);

        public string? PickFolder(string title) => null;

        public string? PickFile(string title, string filter) => null;
    }
}
