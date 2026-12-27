using System.Globalization;
using System.Windows;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.ScreenTools;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Application.Giphy;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>Records an area of the screen as a GIF.</summary>
public sealed class ScreenGifElementDefinition : ElementDefinition
{
    public override CanvasItemType Type => CanvasItemType.ScreenGif;
    public override string DisplayName => "Screen to GIF";
    public override IReadOnlyList<string> OtherNames => ["record screen", "screen recorder", "capture", "gif recorder", "screencast", "تسجيل الشاشة", "تصوير الشاشة"];
    public override string Description => "Record a part of the screen as a GIF, up to 30 seconds and without sound. It records only after your click";
    public override string BadgeText => "SCREEN";
    public override string BadgeColor => "#DC2626";
    public override string IconKey => "IconElementScreenGif";
    public override ElementCategory Category => ElementCategory.Tools;
    public override int SliderOrder => 18;
    public override Size DefaultSize => new(320, 220);
    public override string? ResourceDictionaryPath => "Elements/ScreenGif/ScreenGifElement.xaml";

    public override IPersistedElementCore? LoadCore(string? storedText) => ScreenGifElementCore.Load(storedText);

    protected override string? CreateInitialContent() => new ScreenGifElementCore().Save();

    protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) => new ScreenGifElementViewModel(this, model, services);
}

/// <summary>
/// Shows what <see cref="ScreenGifs"/> has for this card. Only <see cref="RecordCommand"/> starts a recording: loading, copying, undo, a
/// hook and an agent never do, so it is not in the command palette and the card has no <c>ICardRunner</c>.
/// </summary>
public sealed class ScreenGifElementViewModel : CoreElementViewModel<ScreenGifElementCore>
{
    private ScreenGifState _state = new();

    public ScreenGifElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
        RecordCommand = new AsyncRelayCommand(RecordAsync, () => CanRecord, ex => Notifications.ReportCrash("Record", ex));
        StopCommand = new RelayCommand(() => Gifs?.Stop(Id), onError: ex => Notifications.ReportCrash("Stop Recording", ex));
        PutOnPadCommand = new AsyncRelayCommand(PutOnPadAsync, () => HasGif && !IsHeld, ex => Notifications.ReportCrash("Put on the Pad", ex));
        DropCommand = new RelayCommand(() => Gifs?.Drop(Id), () => HasGif, ex => Notifications.ReportCrash("Delete Recording", ex));
        ToggleWindowCommand = CoreCommand(core => core.Data.KeepsWindow = !core.Data.KeepsWindow, "Hide Maswadda While Recording");
        if (Gifs is { } gifs)
        {
            gifs.Changed += OnChanged;
            _state = gifs.Of(Id);
        }
    }

    public ICommand RecordCommand { get; }

    public ICommand StopCommand { get; }

    public ICommand PutOnPadCommand { get; }

    private ICommand DropCommand { get; }

    private ICommand ToggleWindowCommand { get; }

    /// <summary>This is the user's own pad, and nothing is recorded here now.</summary>
    public bool CanRecord => _state.Phase == ScreenGifPhase.Rest && !IsHeld && Host is BoardViewModel { IsGuestPad: false } && Gifs is not null;

    public bool IsMarking => _state.Phase == ScreenGifPhase.Marking;

    public bool IsRecording => _state.Phase is ScreenGifPhase.Recording or ScreenGifPhase.Finishing;

    public bool IsEmpty => _state is { Phase: ScreenGifPhase.Rest or ScreenGifPhase.Marking, Gif: null };

    public bool HasGif => _state is { Phase: ScreenGifPhase.Rest, Gif: not null };

    public string Time => _state.Phase == ScreenGifPhase.Finishing ? "Saving…" : $"{RecordingSign.TimeOf(_state.Elapsed)} / {RecordingSign.TimeOf(Gifs?.Longest ?? default)}";

    /// <summary>The recording, a temporary file; null while there is none.</summary>
    public string? GifPath => HasGif ? _state.Gif!.Path : null;

    public string GifText => _state.Gif is { } gif
        ? string.Create(CultureInfo.InvariantCulture, $"{gif.Width} × {gif.Height} · {gif.Length.TotalSeconds:0.0} s · {SizeOf(gif.Bytes)}")
        : string.Empty;

    /// <summary>What the limits changed, or why there is no recording.</summary>
    public string? Notice => _state.Notice ?? (_state.Gif is { } gif && HasGif ? LimitsOf(gif) : null);

    public bool HasNotice => Notice is not null;

    public override bool CanPreviewInApp => false;

    /// <summary>What was on the screen is private: no model and no agent hears of it.</summary>
    public override string? AiContextText => null;

    /// <summary>Clear promises that undo brings the content back, which a deleted file does not; the menu has "Delete Recording".</summary>
    public override bool CanClear => false;

    private ScreenGifs? Gifs => GetAppService<ScreenGifs>();

    /// <summary>A double-click does nothing: only the button records.</summary>
    public override ActionDescriptor? GetPrimaryAction(ElementActionContext context) => null;

    protected override void OnCoreReloaded() => NotifyState();

    protected override void OnDisposing()
    {
        if (Gifs is { } gifs)
        {
            gifs.Changed -= OnChanged; // the recording goes on: only this view of the card is gone
        }

        base.OnDisposing();
    }

    private void OnChanged(Guid card)
    {
        if (card == Id && !IsDisposed && Gifs is { } gifs)
        {
            _state = gifs.Of(Id);
            NotifyState();
        }
    }

    private void NotifyState()
    {
        Notify(nameof(CanRecord), nameof(IsMarking), nameof(IsRecording), nameof(IsEmpty), nameof(HasGif), nameof(Time), nameof(GifPath), nameof(GifText), nameof(Notice), nameof(HasNotice));
        RaiseCanExecute(RecordCommand, PutOnPadCommand, DropCommand);
    }

    private async Task RecordAsync()
    {
        if (CanRecord && Gifs is { } gifs)
        {
            await gifs.RecordAsync(Id, hidesWindow: !ElementCore.Data.KeepsWindow);
        }
    }

    private async Task PutOnPadAsync()
    {
        if (!HasGif || _state.Gif is not { } gif || Host is not BoardViewModel board)
        {
            return;
        }

        string file = await Task.Run(() => Vault.CopyFileToVaultAsync(BoardId, gif.Path));
        var data = new GiphyElementData { Kind = GiphyMediaKind.Gif, Source = GiphyElementData.SourceScreen, Title = Title, Width = gif.Width, Height = gif.Height };
        (double width, double height) = GiphyCardSizing.Fit(gif.Width, gif.Height, GiphyMediaKind.Gif);
        Point place = board.FreeSpot(X + Width + 44, Y, width, height);
        if (await board.CreateElementAtAsync(CanvasItemType.Gif, place.X, place.Y, title: "Screen recording", textContent: new GiphyElementCore(data).Save(), filePath: file,
                originalFileName: "screen-recording.gif", enterEditMode: false, size: new Size(width, height)) is not null)
        {
            Gifs?.Drop(Id);
        }
    }

    internal static string? LimitsOf(ScreenGif gif)
    {
        List<string> parts = [];
        if ((gif.Width, gif.Height) != gif.Area)
        {
            parts.Add($"Made smaller: it was {gif.Area.Width} × {gif.Area.Height}.");
        }

        if (gif.HasFewerPictures)
        {
            parts.Add("Fewer pictures a second, so that the file stays small enough.");
        }

        if (gif.IsCut)
        {
            parts.Add("It ended at the limit.");
        }

        return parts.Count == 0 ? null : string.Join(' ', parts);
    }

    private static string SizeOf(long bytes) => bytes < 1024 * 1024
        ? $"{Math.Max(1, bytes / 1024)} KB"
        : string.Create(CultureInfo.InvariantCulture, $"{bytes / 1024.0 / 1024.0:0.0} MB");

    protected override void ContributeActions(ActionList actions, ElementActionContext context)
    {
        base.ContributeActions(actions, context);
        if (HasGif)
        {
            actions.Add("screenGif.again", "Record Again", RecordCommand, ActionGroups.Element, 0, ActionPlacement.ContextMenu, toolTip: "Marks a new area; the new recording takes the place of this one");
            actions.Add("screenGif.drop", "Delete Recording", DropCommand, ActionGroups.Element, 1, ActionPlacement.ContextMenu, toolTip: "It is not on the pad yet, so it does not come back");
        }

        actions.Add(new ActionDescriptor("screenGif.hides", "Hide Maswadda While Recording", ToggleWindowCommand)
        {
            Group = ActionGroups.Element, Order = 2, Placement = ActionPlacement.ContextMenu, IsChecked = !ElementCore.Data.KeepsWindow, IsEnabled = !IsHeld, ToolTip = "Off: also record Maswadda itself"
        });
    }
}
