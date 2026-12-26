using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Maswadda.App.Actions;
using Maswadda.App.Behaviors;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>Colour palette: swatches with HEX / RGB / HSL, copy, reorder, a WCAG contrast pair, "Apply Palette Colour" on cards.</summary>
public sealed class ColorPaletteElementDefinition : ElementDefinition, ICardActionProvider
{
    public override CanvasItemType Type => CanvasItemType.ColorPalette;
    public override string DisplayName => "Color Palette";
    public override IReadOnlyList<string> OtherNames => ["colour", "swatch", "hex", "ألوان", "لون"];
    public override string Description => "Swatches with HEX / RGB / HSL, click to copy, drag to reorder, WCAG contrast check; apply a colour to any card";
    public override string BadgeText => "PALETTE";
    public override string BadgeColor => "#DB2777";
    public override string IconKey => "IconPalette";
    public override ElementCategory Category => ElementCategory.Tools;
    public override int SliderOrder => 30;
    public override Size DefaultSize => new(460, 300);
    public override ElementCapabilities Capabilities => ElementCapabilities.TextFormatting;
    public override string? ResourceDictionaryPath => "Elements/ColorPalette/ColorPaletteElement.xaml";

    public override IPersistedElementCore? LoadCore(string? storedText) => ColorPaletteElementCore.Load(storedText);

    protected override string? CreateInitialContent() => new ColorPaletteElementCore(new ColorPaletteElementData()).Save();

    protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) =>
        new ColorPaletteElementViewModel(this, model, services);

    /// <summary>
    /// "Apply Palette Colour ▸ swatch ▸ Text / Background / Border / Accent" on every other selected card, for each
    /// palette on the pad (a submenu per palette when there are several).
    /// </summary>
    public void ContributeCardActions(CanvasItemViewModel element, ActionList actions, ElementActionContext context)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(actions);
        ArgumentNullException.ThrowIfNull(context);
        if (element is ColorPaletteElementViewModel)
        {
            return;
        }

        List<ColorPaletteElementViewModel> palettes = context.Board.Items.OfType<ColorPaletteElementViewModel>()
            .Where(p => p.Swatches.Count > 0)
            .ToList();
        if (palettes.Count == 0)
        {
            return;
        }

        BoardViewModel board = context.Board;
        IReadOnlyList<ActionDescriptor> children = palettes.Count == 1
            ? SwatchActions(palettes[0], board)
            : palettes.Select((p, i) => new ActionDescriptor($"palette.apply.p{i}", string.IsNullOrWhiteSpace(p.Title) ? $"Palette {i + 1}" : p.Title)
            {
                Children = SwatchActions(p, board)
            }).ToList();

        actions.Add(new ActionDescriptor("palette.apply", "Apply Palette Colour")
        {
            Group = ActionGroups.Format,
            Order = 45,
            Placement = ActionPlacement.Popover | ActionPlacement.ContextMenu | ActionPlacement.CommandPalette,
            IconKey = "IconPalette",
            ToolTip = "Colour the selected card(s) from a palette on this pad",
            Children = children
        });
    }

    /// <summary>The board command that applies a colour to the selected cards for each target.</summary>
    public static ICommand CommandFor(BoardViewModel board, ColorApplyTarget target)
    {
        ArgumentNullException.ThrowIfNull(board);
        return target switch
        {
            ColorApplyTarget.Text => board.SetPrimaryTextColorCommand,
            ColorApplyTarget.Background => board.SetPrimaryBackgroundColorCommand,
            ColorApplyTarget.Border => board.SetPrimaryBorderColorCommand,
            _ => board.SetAccentColorCommand
        };
    }

    public static string TargetLabel(ColorApplyTarget target) => target switch
    {
        ColorApplyTarget.Text => "Text",
        ColorApplyTarget.Background => "Background",
        ColorApplyTarget.Border => "Border",
        _ => "Accent"
    };

    private static List<ActionDescriptor> SwatchActions(ColorPaletteElementViewModel palette, BoardViewModel board) =>
        palette.Swatches.Select(s => new ActionDescriptor($"palette.apply.{palette.Id:N}.{s.Id}", s.MenuLabel)
        {
            Children = Enum.GetValues<ColorApplyTarget>()
                .Select(t => new ActionDescriptor($"palette.apply.{palette.Id:N}.{s.Id}.{t}", TargetLabel(t), CommandFor(board, t), s.Hex))
                .ToList()
        }).ToList();
}

/// <summary>One swatch tile.</summary>
public sealed class PaletteSwatchViewModel : ObservableObject
{
    private readonly ColorPaletteElementViewModel _owner;
    private string? _name;

    public PaletteSwatchViewModel(ColorPaletteElementViewModel owner, SwatchInfo info, int index, bool isForeground, bool isBackground)
    {
        _owner = owner;
        Id = info.Id;
        Hex = info.Hex;
        Rgb = info.Rgb;
        Hsl = info.Hsl;
        _name = info.Name;
        Index = index;
        IsContrastForeground = isForeground;
        IsContrastBackground = isBackground;
        Brush = Frozen(info.Color);
        LabelBrush = Frozen(info.Color.ReadableForeground());
    }

    public string Id { get; }
    public string Hex { get; }
    public string Rgb { get; }
    public string Hsl { get; }
    public int Index { get; }
    public bool IsContrastForeground { get; }
    public bool IsContrastBackground { get; }
    public Brush Brush { get; }

    /// <summary>Black or white, whichever reads better on the swatch (WCAG contrast).</summary>
    public Brush LabelBrush { get; }

    /// <summary>Optional swatch name; committed when its box loses focus.</summary>
    public string? Name
    {
        get => _name;
        set => SetProperty(ref _name, value);
    }

    public string DisplayName => string.IsNullOrWhiteSpace(_name) ? Hex : _name!;

    public string MenuLabel => string.IsNullOrWhiteSpace(_name) ? Hex : $"{_name}  {Hex}";

    public string ToolTip => $"{DisplayName}\n{Hex} · {Rgb} · {Hsl}\nClick to copy HEX · right-click for more · drag to reorder";

    public ColorPaletteElementViewModel Owner => _owner;

    private static SolidColorBrush Frozen(ColorValue color)
    {
        var brush = new SolidColorBrush(Color.FromRgb(color.R, color.G, color.B));
        brush.Freeze();
        return brush;
    }
}

/// <summary>Colour palette view model.</summary>
public sealed class ColorPaletteElementViewModel : CoreElementViewModel<ColorPaletteElementCore>
{
    private IReadOnlyList<PaletteSwatchViewModel> _swatches = [];
    private string _newColorText = string.Empty;

    public ColorPaletteElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
        AddCommand = new AsyncRelayCommand(AddAsync, () => !string.IsNullOrWhiteSpace(_newColorText), ex => Notifications.ReportCrash("Add Colour", ex), allowReentrancy: true);
        RemoveCommand = CoreCommand<PaletteSwatchViewModel>((core, s) => core.Remove(s.Id), "Remove Colour");
        MoveLeftCommand = CoreCommand<PaletteSwatchViewModel>((core, s) => core.MoveLeft(s.Id), "Move Colour");
        MoveRightCommand = CoreCommand<PaletteSwatchViewModel>((core, s) => core.MoveRight(s.Id), "Move Colour");
        UseAsForegroundCommand = CoreCommand<PaletteSwatchViewModel>((core, s) => core.SetContrastPair(s.Id, core.ContrastBackgroundId ?? s.Id), "Contrast Pair");
        UseAsBackgroundCommand = CoreCommand<PaletteSwatchViewModel>((core, s) => core.SetContrastPair(core.ContrastForegroundId ?? s.Id, s.Id), "Contrast Pair");
        SwapContrastCommand = CoreCommand(core =>
        {
            if (core.ContrastForegroundId is { } fg && core.ContrastBackgroundId is { } bg)
            {
                core.SetContrastPair(bg, fg);
            }
        }, "Swap Contrast Pair");
        RenameCommand = new AsyncRelayCommand<PaletteSwatchViewModel>(
            s => s is null ? Task.CompletedTask : ApplyAsync(core => core.Rename(s.Id, s.Name), reload: false),
            onError: ex => Notifications.ReportCrash("Rename Colour", ex),
            allowReentrancy: true);
        CopyHexCommand = new RelayCommand<PaletteSwatchViewModel>(s => CopyText(s?.Hex, s?.Hex ?? "Colour"), onError: ex => Notifications.ReportCrash("Copy Colour", ex));
        CopyRgbCommand = new RelayCommand<PaletteSwatchViewModel>(s => CopyText(s?.Rgb, s?.Rgb ?? "Colour"), onError: ex => Notifications.ReportCrash("Copy Colour", ex));
        CopyHslCommand = new RelayCommand<PaletteSwatchViewModel>(s => CopyText(s?.Hsl, s?.Hsl ?? "Colour"), onError: ex => Notifications.ReportCrash("Copy Colour", ex));
        ReorderCommand = new AsyncRelayCommand<DropRequest>(
            r => r is null ? Task.CompletedTask : ReorderAsync(r),
            r => r is { Payload: PaletteSwatchViewModel source, Target: PaletteSwatchViewModel target } && ReferenceEquals(source.Owner, this) && source.Id != target.Id,
            ex => Notifications.ReportCrash("Reorder Colours", ex),
            allowReentrancy: true);
    }

    public ICommand AddCommand { get; }
    public ICommand RemoveCommand { get; }
    public ICommand MoveLeftCommand { get; }
    public ICommand MoveRightCommand { get; }
    public ICommand UseAsForegroundCommand { get; }
    public ICommand UseAsBackgroundCommand { get; }
    public ICommand SwapContrastCommand { get; }
    public ICommand RenameCommand { get; }
    public ICommand CopyHexCommand { get; }
    public ICommand CopyRgbCommand { get; }
    public ICommand CopyHslCommand { get; }

    /// <summary>Drop target command of the shared DragReorder behaviour (horizontal).</summary>
    public ICommand ReorderCommand { get; }

    public bool HasSwatches => _swatches.Count > 0;

    public IReadOnlyList<PaletteSwatchViewModel> Swatches
    {
        get => _swatches;
        private set
        {
            if (SetProperty(ref _swatches, value))
            {
                OnPropertyChanged(nameof(HasSwatches));
            }
        }
    }

    /// <summary>"#hex", "rgb(…)", "hsl(…)" or a colour name; several separated by ";" (hex codes also by spaces or commas).</summary>
    public string NewColorText
    {
        get => _newColorText;
        set
        {
            if (SetProperty(ref _newColorText, value ?? string.Empty))
            {
                RaiseCanExecute(AddCommand);
            }
        }
    }

    public PaletteSwatchViewModel? ContrastForeground
    {
        get => _swatches.FirstOrDefault(s => s.IsContrastForeground);
        set
        {
            if (value is not null && value.Id != ElementCore.ContrastForegroundId)
            {
                _ = ApplyAsync(core => core.SetContrastPair(value.Id, core.ContrastBackgroundId ?? value.Id));
            }
        }
    }

    public PaletteSwatchViewModel? ContrastBackground
    {
        get => _swatches.FirstOrDefault(s => s.IsContrastBackground);
        set
        {
            if (value is not null && value.Id != ElementCore.ContrastBackgroundId)
            {
                _ = ApplyAsync(core => core.SetContrastPair(core.ContrastForegroundId ?? value.Id, value.Id));
            }
        }
    }

    public bool HasContrast => ElementCore.GetContrast() is not null;

    /// <summary>"7.12:1".</summary>
    public string ContrastRatioText => ElementCore.GetContrast()?.RatioText ?? string.Empty;

    /// <summary>"AAA", "AA", "AA Large" or "Fail".</summary>
    public string ContrastRating => ElementCore.GetContrast()?.Rating ?? string.Empty;

    public bool PassesAA => ElementCore.GetContrast()?.PassesAA == true;

    public bool PassesAAA => ElementCore.GetContrast()?.PassesAAA == true;

    public string ContrastExplanation => ElementCore.GetContrast() is { } report
        ? $"Contrast {report.RatioText}. WCAG AA needs 4.5:1 for body text (3:1 for large text); AAA needs 7:1."
        : "Add at least two colours to check their contrast.";

    public override bool CanFormat => true;

    /// <summary>Loading writes every colour as #RRGGBB.</summary>
    protected override TidyResult Tidy(string text) => new(text.Length == 0 ? text : ColorPaletteElementCore.Load(text).Save());

    protected override string ContentName => Counted(Swatches.Count, "swatch", "swatches");

    /// <summary>The swatches of every new palette have new ids, so their names and colours are compared.</summary>
    protected override bool HasOwnContent => Swatches.Count > 0;

    protected override void OnCoreReloaded()
    {
        ColorPaletteElementCore core = ElementCore;
        Swatches = core.Swatches
            .Select((s, i) => new PaletteSwatchViewModel(this, s, i, s.Id == core.ContrastForegroundId, s.Id == core.ContrastBackgroundId))
            .ToList();
        Notify(nameof(ContrastForeground), nameof(ContrastBackground), nameof(HasContrast), nameof(ContrastRatioText), nameof(ContrastRating),
            nameof(PassesAA), nameof(PassesAAA), nameof(ContrastExplanation));
    }

    protected override void ContributeActions(ActionList actions, ElementActionContext context)
    {
        base.ContributeActions(actions, context);
        actions.Add(new ActionDescriptor("palette.swapContrast", "Swap Contrast Colours", SwapContrastCommand)
        {
            Group = ActionGroups.Element, Order = 0,
            Placement = ActionPlacement.Popover | ActionPlacement.ContextMenu | ActionPlacement.CommandPalette,
            IsEnabled = HasContrast,
            ToolTip = "Swap the text and background colours of the contrast check"
        });
    }

    private async Task AddAsync()
    {
        string text = _newColorText;
        int added = 0;
        await ApplyAsync(core => added = core.AddMany(text));
        if (added == 0)
        {
            Notifications.Publish(Definition.DisplayName, $"\"{text.Trim()}\" is not a colour. Use #RRGGBB, rgb(…), hsl(…) or a colour name.", ToastSeverity.Warning, NotificationCategory.Feature);
            return;
        }

        NewColorText = string.Empty;
    }

    private Task ReorderAsync(DropRequest request)
    {
        if (request is not { Payload: PaletteSwatchViewModel source, Target: PaletteSwatchViewModel target })
        {
            return Task.CompletedTask;
        }

        int insertAt = target.Index + (request.Placement == DropPlacement.After ? 1 : 0);
        if (source.Index < insertAt)
        {
            insertAt--;
        }

        return ApplyAsync(core => core.Move(source.Id, insertAt));
    }
}
