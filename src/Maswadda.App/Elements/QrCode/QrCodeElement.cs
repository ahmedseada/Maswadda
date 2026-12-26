using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Maswadda.App.Actions;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Application.Variables;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>Live QR code for a link or text: size, error correction, colours, copy image / save PNG, "QR Code from This Link".</summary>
public sealed class QrCodeElementDefinition : ElementDefinition, ICardActionProvider
{
    public override CanvasItemType Type => CanvasItemType.QrCode;
    public override string DisplayName => "QR Code";
    public override IReadOnlyList<string> OtherNames => ["barcode", "scan", "باركود", "رمز"];
    public override string Description => "Live QR code for a link or text: size, error correction, colours (warns on low contrast), copy image, save PNG";
    public override string BadgeText => "QR";
    public override string BadgeColor => "#334155";
    public override string IconKey => "IconElementQrCode";
    public override ElementCategory Category => ElementCategory.Tools;
    public override int SliderOrder => 50;
    public override Size DefaultSize => new(260, 330);
    public override ElementCapabilities Capabilities => ElementCapabilities.TextFormatting;
    public override string? ResourceDictionaryPath => "Elements/QrCode/QrCodeElement.xaml";

    public override IPersistedElementCore? LoadCore(string? storedText) => QrCodeElementCore.Load(storedText);

    protected override string? CreateInitialContent() => new QrCodeElementCore().Save();

    protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) =>
        new QrCodeElementViewModel(this, model, services);

    /// <summary>"QR Code from This Link" on Link cards with an http(s) URL: a QR card next to the link, connected to it.</summary>
    public void ContributeCardActions(CanvasItemViewModel element, ActionList actions, ElementActionContext context)
    {
        ArgumentNullException.ThrowIfNull(actions);
        ArgumentNullException.ThrowIfNull(context);
        if (element is not LinkElementViewModel link || !HttpUrl.TryParse(link.LinkTarget, assumeHttps: false, out Uri? url))
        {
            return;
        }

        BoardViewModel board = context.Board;
        actions.Add(new ActionDescriptor(
            "link.qrCode",
            "QR Code from This Link",
            new AsyncRelayCommand(
                () => CreateFromLinkAsync(board, link, url),
                onError: ex => (board.AppServices?.GetService(typeof(INotificationCenter)) as INotificationCenter)?.ReportCrash("QR Code from Link", ex)))
        {
            Group = ActionGroups.Element,
            Order = 80,
            Placement = ActionPlacement.Popover | ActionPlacement.ContextMenu | ActionPlacement.CommandPalette,
            IconKey = "IconElementQrCode",
            ToolTip = "Make a scannable QR code card for this link, placed next to it and connected"
        });
    }

    private Task CreateFromLinkAsync(BoardViewModel board, LinkElementViewModel link, Uri url) =>
        board.RunAsOneStepAsync($"QR code of “{link.Title}”", () => AddLinkedCodeAsync(board, link, url));

    private async Task AddLinkedCodeAsync(BoardViewModel board, LinkElementViewModel link, Uri url)
    {
        QrCodeElementCore core = QrCodeElementCore.FromLink(url.AbsoluteUri, link.Id);
        Point at = board.FreeSpot(link.X + link.Width + 44, link.Y, DefaultSize.Width, DefaultSize.Height);
        CanvasItemViewModel? card = await board.CreateElementAtAsync(
            Type,
            at.X,
            at.Y,
            title: string.IsNullOrWhiteSpace(link.Title) ? "QR Code" : $"QR: {link.Title}",
            textContent: core.Save(),
            enterEditMode: false,
            size: DefaultSize);
        if (card is not null)
        {
            await board.ConnectCardsAsync(link, card, "QR");
        }
    }
}

/// <summary>An error-correction choice.</summary>
public sealed record QrLevelOption(QrErrorCorrection Level, string Label)
{
    public override string ToString() => Label;
}

/// <summary>QR code view model: the live image from <see cref="QrCodeElementCore.RenderPng"/> and its options.</summary>
public sealed class QrCodeElementViewModel : CoreElementViewModel<QrCodeElementCore>
{
    private byte[]? _png;
    private ImageSource? _image;
    private string? _renderError;
    private string _darkColorText = "#000000";
    private string _lightColorText = "#FFFFFF";

    public QrCodeElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
        CopyImageCommand = new RelayCommand(() => CopyPng(_png, "QR code image"), () => _png is not null, ex => Notifications.ReportCrash("Copy QR Image", ex));
        SavePngCommand = new RelayCommand(SavePng, () => _png is not null, ex => Notifications.ReportCrash("Save QR PNG", ex));
        ToggleQuietZoneCommand = CoreCommand(core => core.QuietZone = !core.QuietZone, "QR Quiet Zone");
        CommitColorsCommand = new AsyncRelayCommand(CommitColorsAsync, onError: ex => Notifications.ReportCrash("QR Colours", ex), allowReentrancy: true);
        ResetColorsCommand = CoreCommand(core =>
        {
            core.DarkColor = "#000000";
            core.LightColor = "#FFFFFF";
        }, "QR Colours");
    }

    public static IReadOnlyList<int> SizeOptions => QrCodeElementCore.SizeOptions;

    public static IReadOnlyList<QrLevelOption> LevelOptions { get; } =
    [
        new(QrErrorCorrection.L, "L: 7% (smallest)"),
        new(QrErrorCorrection.M, "M: 15% (default)"),
        new(QrErrorCorrection.Q, "Q: 25%"),
        new(QrErrorCorrection.H, "H: 30% (survives a logo)")
    ];

    public ICommand CopyImageCommand { get; }
    public ICommand SavePngCommand { get; }
    public ICommand ToggleQuietZoneCommand { get; }

    /// <summary>Applies the dark / light colour boxes (their LostFocus and Enter).</summary>
    public ICommand CommitColorsCommand { get; }
    public ICommand ResetColorsCommand { get; }

    /// <summary>The encoded link or text; the image updates as you type.</summary>
    public string Content
    {
        get => ElementCore.Content;
        set
        {
            if (value == ElementCore.Content)
            {
                return;
            }

            ElementCore.Content = value ?? string.Empty;
            OnPropertyChanged();
            Render();
            Notify(nameof(IsUrl));
        }
    }

    public bool IsUrl => ElementCore.IsUrl;

    /// <summary>PNG export size in pixels (128, 256, 512, 1024).</summary>
    public int SelectedSize
    {
        get => ElementCore.SizePx;
        set
        {
            if (value != ElementCore.SizePx)
            {
                _ = ApplyAsync(core => core.SizePx = value);
            }
        }
    }

    public QrLevelOption? SelectedLevel
    {
        get => LevelOptions.FirstOrDefault(o => o.Level == ElementCore.ErrorCorrection);
        set
        {
            if (value is not null && value.Level != ElementCore.ErrorCorrection)
            {
                _ = ApplyAsync(core => core.ErrorCorrection = value.Level);
            }
        }
    }

    public bool QuietZone => ElementCore.QuietZone;

    public string DarkColorText
    {
        get => _darkColorText;
        set => SetProperty(ref _darkColorText, value ?? string.Empty);
    }

    public string LightColorText
    {
        get => _lightColorText;
        set => SetProperty(ref _lightColorText, value ?? string.Empty);
    }

    public string DarkColor => ElementCore.DarkColor;

    public string LightColor => ElementCore.LightColor;

    /// <summary>True when the modules and background are too close to scan reliably (contrast below 3:1).</summary>
    public bool HasLowContrast => ElementCore.HasLowContrast;

    public string LowContrastWarning =>
        $"Low contrast: scanners may fail. Use dark modules on a light background (contrast of at least {InvariantNumber.Format(QrCodeElementCore.MinimumScanContrast, 1)}:1).";

    /// <summary>The PNG bytes of the current code (null when empty or too long).</summary>
    public byte[]? Png => _png;

    public bool HasImage => _png is not null;

    /// <summary>The rendered image (built on first use from <see cref="Png"/>).</summary>
    public ImageSource? QrImage => _image ??= _png is null ? null : Decode(_png);

    /// <summary>"Type a link or text…", "Too long for a QR code…", or null.</summary>
    public string? RenderError => _renderError;

    public bool HasRenderError => _renderError is not null;

    protected override void OnCoreReloaded()
    {
        DarkColorText = ElementCore.DarkColor;
        LightColorText = ElementCore.LightColor;
        Render();
        Notify(nameof(Content), nameof(IsUrl), nameof(SelectedSize), nameof(SelectedLevel), nameof(QuietZone), nameof(DarkColor), nameof(LightColor));
    }

    protected override string ContentName => "its text or link";

    protected override string? ClearNote => "The code of a new card takes its place; size and colours stay.";

    /// <summary>The size and the colours stay: they are how the code looks.</summary>
    protected override string? EmptyContent => new QrCodeElementCore(new QrCodeElementData
    {
        Content = QrCodeElementCore.CreateDefaultData().Content,
        SizePx = ElementCore.SizePx,
        ErrorCorrection = ElementCore.ErrorCorrection,
        QuietZone = ElementCore.QuietZone,
        DarkColor = ElementCore.DarkColor,
        LightColor = ElementCore.LightColor
    }).Save();

    protected override void ContributeActions(ActionList actions, ElementActionContext context)
    {
        base.ContributeActions(actions, context);
        const ActionPlacement Menus = ActionPlacement.Popover | ActionPlacement.ContextMenu | ActionPlacement.CommandPalette;
        actions.Add(new ActionDescriptor("qr.copyImage", "Copy QR Image", CopyImageCommand) { Group = ActionGroups.Element, Order = 0, Placement = Menus, IsEnabled = HasImage, ToolTip = HasImage ? "Copy the QR code as a picture" : RenderError });
        actions.Add(new ActionDescriptor("qr.savePng", "Save QR as PNG…", SavePngCommand) { Group = ActionGroups.Element, Order = 10, Placement = Menus, IsEnabled = HasImage, ToolTip = HasImage ? $"Save a {ElementCore.SizePx} px PNG" : RenderError });
        actions.Add(new ActionDescriptor("qr.errorCorrection", "Error Correction")
        {
            Group = ActionGroups.Element, Order = 20, Placement = Menus,
            Children = LevelOptions.Select(o => new ActionDescriptor($"qr.errorCorrection.{o.Level}", o.Label,
                new AsyncRelayCommand(() => ApplyAsync(core => core.ErrorCorrection = o.Level), onError: ex => Notifications.ReportCrash("QR Error Correction", ex)))
            {
                IsChecked = o.Level == ElementCore.ErrorCorrection ? true : null
            }).ToList()
        });
    }

    protected override void OnVariablesChanged() => Render();

    private void Render()
    {
        QrCodeElementCore drawn = ElementCore;
        if (PadVariables.MayUse(drawn.Content))
        {
            drawn = QrCodeElementCore.Load(ElementCore.Save());
            drawn.Content = Filled(ElementCore.Content);
        }

        QrRenderResult result = drawn.RenderPng();
        _png = result.IsSuccess ? result.Png : null;
        _image = null;
        _renderError = result.Error;
        Notify(nameof(Png), nameof(HasImage), nameof(QrImage), nameof(RenderError), nameof(HasRenderError), nameof(HasLowContrast));
        RaiseCanExecute(CopyImageCommand, SavePngCommand);
    }

    private void SavePng()
    {
        if (_png is not null)
        {
            SaveFile(_png, "Save QR code", "PNG image (*.png)|*.png", ElementCore.SuggestedFileName(Title), "QR code");
        }
    }

    private Task CommitColorsAsync() => ApplyAsync(core =>
    {
        core.DarkColor = _darkColorText;
        core.LightColor = _lightColorText;
    });

    private static BitmapImage Decode(byte[] png)
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = new MemoryStream(png, writable: false);
        image.EndInit();
        image.Freeze();
        return image;
    }
}
