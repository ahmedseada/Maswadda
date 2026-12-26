using System.Windows;
using Maswadda.App.Actions;
using Maswadda.App.Giphy;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Application.Giphy;
using Maswadda.Application.Models;
using Maswadda.Application.Services;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>
/// Shared definition of the GIPHY elements (GIF 46, Sticker 47, Video sticker 48): a vault copy of the media playing
/// in <see cref="AnimatedMediaView"/>, the GIPHY metadata as JSON in <c>TextContent</c> (<see cref="GiphyElementCore"/>).
/// A new card is empty until something is picked for it (<see cref="GiphyPickerLauncher"/>).
/// </summary>
public abstract class GiphyElementDefinitionBase : ElementDefinition
{
    public override ElementCategory Category => ElementCategory.Media;
    public override string IconKey => "IconSparkle";
    public override string BadgeColor => "#9333EA";

    public override string? SettingsKey => nameof(AppSettings.GiphyContentRating);

    /// <summary>Media cards: no text formatting, no caption (TextContent holds the GIPHY metadata).</summary>
    public override ElementCapabilities Capabilities => ElementCapabilities.FileBacked;

    public override MediaFit? DefaultMediaFit => MediaFit.Fit;

    public override string? ResourceDictionaryPath => "Elements/Giphy/GiphyElements.xaml";

    /// <summary>The picker kind this element stores.</summary>
    public abstract GiphyMediaKind Kind { get; }

    public override Size DefaultSize
    {
        get
        {
            (double w, double h) = GiphyCardSizing.Fit(0, 0, Kind);
            return new Size(w, h);
        }
    }

    protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) =>
        new GiphyMediaElementViewModel(this, model, services);

    /// <summary>
    /// Places the empty card, then opens the GIF picker on this kind's tab for it (the picker suggests from the cards that were
    /// selected). When the picker is closed the card stays, and "Choose GIF…" opens it again.
    /// </summary>
    public override async Task<CanvasItemViewModel?> CreateNewAsync(ElementCreationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var launcher = context.Board.AppServices?.GetService(typeof(GiphyPickerLauncher)) as GiphyPickerLauncher;
        GiphyPickerContext? suggestFrom = launcher?.ContextOfSelection(Kind);
        Point origin = context.TopLeftFor(DefaultSize);
        CanvasItemViewModel? card = await context.Board.CreateElementAtAsync(Type, origin.X, origin.Y, title: NewTitle, enterEditMode: false, size: DefaultSize);
        if (card is not null && suggestFrom is not null)
        {
            launcher!.OpenFor(card, suggestFrom);
        }

        return card;
    }

    public override string NewTitle => GiphyMediaKinds.DisplayName(Kind);

    /// <summary>The launcher behind the cross-card GIPHY actions, when the app provides one.</summary>
    protected static GiphyPickerLauncher? LauncherOf(ElementActionContext context) =>
        context.Board.AppServices?.GetService(typeof(GiphyPickerLauncher)) as GiphyPickerLauncher;
}

/// <summary>GIF (46). Its slider / Quick Open entry "GIF / Sticker" opens the picker (tabs for all three kinds).</summary>
public sealed class GifElementDefinition : GiphyElementDefinitionBase, ICardActionProvider
{
    public override CanvasItemType Type => CanvasItemType.Gif;
    public override GiphyMediaKind Kind => GiphyMediaKind.Gif;
    public override string DisplayName => "GIF / Sticker";
    public override IReadOnlyList<string> OtherNames => ["animation", "meme", "giphy", "ملصق", "صورة متحركة"];
    public override string BadgeText => "GIF";
    public override string Description => "Search GIPHY for a GIF, sticker or video sticker (select cards first and AI suggests one); saved in the pad's vault";
    public override int SliderOrder => 50;

    /// <summary>"React with a GIF…" on every card: the pick is placed next to the card and linked to it.</summary>
    public void ContributeCardActions(CanvasItemViewModel element, ActionList actions, ElementActionContext context)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(actions);
        if (LauncherOf(context) is not { } launcher)
        {
            return;
        }

        actions.Add(new ActionDescriptor("card.reactGif", "React with a GIF…", launcher.ReactWithGifCommand, element)
        {
            Group = ActionGroups.Card,
            Order = 52,
            Placement = ActionPlacement.Popover | ActionPlacement.ContextMenu | ActionPlacement.CommandPalette,
            IconKey = "IconSparkle",
            ToolTip = "Pick a GIF, sticker or video sticker (AI suggests from this card); it is placed next to the card and linked"
        });
    }
}

/// <summary>Sticker (47): frameless, so only the transparent artwork shows until the card is hovered or selected.</summary>
public sealed class StickerElementDefinition : GiphyElementDefinitionBase
{
    public override CanvasItemType Type => CanvasItemType.Sticker;
    public override GiphyMediaKind Kind => GiphyMediaKind.Sticker;
    public override string DisplayName => "Sticker";
    public override string Description => "Transparent GIPHY sticker";
    public override ElementChromeMode ChromeMode => ElementChromeMode.Frameless;

    /// <summary>The picker's single slider entry lives on the GIF definition.</summary>
    public override bool ShowInSlider => false;
}

/// <summary>Video sticker (48): a looping MP4, muted until the card's speaker button is used.</summary>
public sealed class VideoStickerElementDefinition : GiphyElementDefinitionBase
{
    public override CanvasItemType Type => CanvasItemType.VideoSticker;
    public override GiphyMediaKind Kind => GiphyMediaKind.VideoSticker;
    public override string DisplayName => "Video sticker";
    public override string BadgeText => "VIDEO";
    public override string Description => "Looping GIPHY video sticker (muted by default)";
    public override bool ShowInSlider => false;
}

/// <summary>
/// View model of the three GIPHY elements: the vault file, its sound flag and the "via GIPHY" attribution from the
/// element core; Copy plain / with format come from <see cref="GiphyElementCore"/>.
/// </summary>
public sealed class GiphyMediaElementViewModel : CanvasItemViewModel
{
    private GiphyElementCore _giphy;

    public GiphyMediaElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
        _giphy = LoadGiphy();
    }

    /// <summary>The picker kind of this card.</summary>
    public GiphyMediaKind Kind => GiphyMediaKinds.FromItemType(ItemType) ?? GiphyMediaKind.Gif;

    /// <summary>Video stickers with an audio track get a speaker button.</summary>
    public bool HasSound => _giphy.Data.HasSound;

    /// <summary>"via GIPHY · @user", or null for stickers cut out of the user's own images.</summary>
    public string? Attribution => _giphy.Attribution;

    public bool HasAttribution => Attribution is not null && !NeedsTarget;

    protected override bool NeedsTarget => string.IsNullOrWhiteSpace(Model.FilePath);

    protected override bool TakesDrop => false;

    public override bool CanPreviewInApp => !AsksForTarget;

    public override string ChooseLabel => $"Choose {(Kind == GiphyMediaKind.Gif ? "GIF" : GiphyMediaKinds.DisplayName(Kind).ToLowerInvariant())}…";

    protected override Task ChooseAsync()
    {
        if (GetAppService<GiphyPickerLauncher>() is { } launcher)
        {
            launcher.OpenFor(this, new GiphyPickerContext([], PreferredKind: Kind));
        }

        return Task.CompletedTask;
    }

    public override ActionDescriptor? GetPrimaryAction(ElementActionContext context) =>
        AsksForTarget ? new ActionDescriptor("card.choose", ChooseLabel, ChooseCommand) : base.GetPrimaryAction(context);

    protected override void ContributeActions(ActionList actions, ElementActionContext context)
    {
        base.ContributeActions(actions, context);
        AddChooseAction(actions);
    }

    /// <summary>GIPHY metadata is not editable text: no Edit and no caption.</summary>
    public override bool CanEditText => false;

    public override bool CanEditCaption => false;

    protected override IElementCore? Core => _giphy;

    /// <summary>Only the title is shared with AI (the JSON metadata says nothing useful).</summary>
    public override string? AiContextText => Title;

    public override string SearchText =>
        string.Join('\n', new[] { Title, _giphy.Data.SearchPhrase, _giphy.KindLabel }.Where(s => !string.IsNullOrWhiteSpace(s)));

    protected override void OnTextContentChanged()
    {
        base.OnTextContentChanged();
        _giphy = LoadGiphy();
        OnPropertyChanged(nameof(HasSound));
        OnPropertyChanged(nameof(Attribution));
        OnPropertyChanged(nameof(HasAttribution));
    }

    protected override void OnModelRefreshed()
    {
        OnPropertyChanged(nameof(ResolvedFilePath));
        OnPropertyChanged(nameof(HasAttribution));
        NotifyTarget();
    }

    private GiphyElementCore LoadGiphy() => GiphyElementCore.Load(TextContent, Kind);
}
