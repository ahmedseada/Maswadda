using System.Windows;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Microsoft.Extensions.Logging;

namespace Maswadda.App.Elements;

/// <summary>Capabilities an element declares; the base element view model and the chrome read them.</summary>
[Flags]
public enum ElementCapabilities
{
    None = 0,

    /// <summary>Font family, size, bold, italic and alignment apply to the body.</summary>
    TextFormatting = 1,

    /// <summary>The body text can be edited in place (Edit command, double-click).</summary>
    EditableText = 2,

    /// <summary>The card has an editable caption under its content.</summary>
    Caption = 4,

    /// <summary>The RTL/LTR toggle is meaningful (hidden for code, URLs, paths).</summary>
    Direction = 8,

    /// <summary>The body shows a line-number gutter.</summary>
    LineNumbers = 16,

    /// <summary>The card points at a file or folder on disk (open, reveal, copy to vault).</summary>
    FileBacked = 32,

    /// <summary>The card can switch to the header-less minimal look.</summary>
    Minimal = 64
}

/// <summary>How <see cref="ElementChrome"/> frames the element.</summary>
public enum ElementChromeMode
{
    /// <summary>Card look: background, border, header with badge and title, accent bar.</summary>
    Standard = 0,

    /// <summary>
    /// No background, border or header until the card is hovered or selected (stickers, cut-outs); the body fills the
    /// card, which stays selectable, movable and resizable.
    /// </summary>
    Frameless = 1
}

/// <summary>Slider groups, in display order.</summary>
public enum ElementCategory
{
    Text = 0,
    Lists = 1,
    Media = 2,
    Web = 3,
    Structure = 4,
    Data = 5,
    Tools = 6,
    Shortcuts = 7
}

/// <summary>The constructor dependencies every element view model receives.</summary>
/// <param name="AppServices">
/// The application's service provider (null in unit tests that do not need it). Elements resolve optional
/// app services from it (clipboard, JSON repair, the GIF picker…) through <c>CanvasItemViewModel.GetAppService</c>,
/// so an element that needs a service touches no shared file.
/// </param>
public sealed record ElementServices(
    IVaultStorageService Vault,
    IUiDeliveryBus DeliveryBus,
    INotificationCenter Notifications,
    ILogger Logger,
    IServiceProvider? AppServices = null)
{
    /// <summary>Optional model-free tools and dialogs for element actions (null in most unit tests).</summary>
    public ElementTools? Tools { get; init; }
}

/// <summary>
/// Describes one element type: how it looks in the slider, its default size and capabilities, which view model
/// and body template it uses, and how a new card is created. Subclass it once per element, in the element's own
/// file; <see cref="ElementRegistry"/> discovers every non-abstract subclass automatically.
/// </summary>
public abstract class ElementDefinition
{
    /// <summary>The persisted element type this definition renders.</summary>
    public abstract CanvasItemType Type { get; }

    /// <summary>Slider label and default card title ("Note", "Code").</summary>
    public abstract string DisplayName { get; }

    /// <summary>The title of a new card.</summary>
    public virtual string NewTitle => DisplayName;

    /// <summary>Tooltip in the slider and second line in Quick Open.</summary>
    public virtual string Description => DisplayName;

    /// <summary>Other plain words people search for, in English and Arabic ("photo", "صورة").</summary>
    public virtual IReadOnlyList<string> OtherNames => [];

    /// <summary>
    /// The types that are one element for the user, with a switch between them; empty for an element without modes. The first
    /// one is what can be added, under the element's name; the others are found by their own words and by the switch.
    /// </summary>
    public virtual IReadOnlyList<CanvasItemType> Modes => [];

    /// <summary>The name on the switch.</summary>
    public virtual string ModeName => DisplayName;

    /// <summary>What Quick Open adds for somebody who found this element with <paramref name="word"/>.</summary>
    public virtual ElementDefinition SearchedAs(string word) => this;

    /// <summary>Header badge text ("NOTE").</summary>
    public virtual string BadgeText => DisplayName.ToUpperInvariant();

    /// <summary>Header badge colour.</summary>
    public virtual string BadgeColor => "#475569";

    /// <summary>Geometry resource key in Themes/Styles.xaml used by the slider and menus.</summary>
    public virtual string IconKey => "IconNote";

    public virtual ElementCategory Category => ElementCategory.Text;

    /// <summary>Order inside the category (lower first).</summary>
    public virtual int SliderOrder => 100;

    /// <summary>False hides the element from the slider and Quick Open "New …" (legacy types, and other modes).</summary>
    public virtual bool ShowInSlider => Modes.Count == 0 || Modes[0] == Type;

    /// <summary>True draws the slider button in the accent style (only Note).</summary>
    public virtual bool IsPrimaryInSlider => false;

    /// <summary>Display-only shortcut that creates this element ("Ctrl+N").</summary>
    public virtual string? Shortcut => null;

    /// <summary>
    /// The setting that "Settings…" of this element's cards opens (an <c>AppSettings</c> property or an action of
    /// <c>SettingsCatalog</c>). Null: the Elements page, which holds the common ones and those of Code cards.
    /// </summary>
    public virtual string? SettingsKey => null;

    /// <summary>Default card size on creation.</summary>
    public virtual Size DefaultSize
    {
        get
        {
            (double w, double h) = FileTypeClassifier.GetDefaultSize(Type);
            return new Size(w, h);
        }
    }

    public virtual ElementCapabilities Capabilities => ElementCapabilities.TextFormatting | ElementCapabilities.Direction;

    /// <summary>How the chrome frames this element (default: the standard card).</summary>
    public virtual ElementChromeMode ChromeMode => ElementChromeMode.Standard;

    /// <summary>How the element's picture or video lies in a card that has no choice of its own; null: there is nothing to choose.</summary>
    public virtual MediaFit? DefaultMediaFit => null;

    /// <summary>
    /// Path of the element's ResourceDictionary (body DataTemplate keyed by the view-model type), relative to the
    /// App project, e.g. <c>Elements/Text/TextElement.xaml</c>. Merged into application resources at startup.
    /// </summary>
    public virtual string? ResourceDictionaryPath => null;

    public bool Has(ElementCapabilities capability) => (Capabilities & capability) == capability;

    /// <summary>
    /// Loads the element's UI-free core from stored text (<c>CanvasItem.TextContent</c>), or null for elements without
    /// one. Override with the core's tolerant <c>Load</c> factory, e.g. <c>=> TableElementCore.Load(stored)</c>; the base
    /// element view model then delegates plain text / Markdown to it and saves it with <see cref="IPersistedElementCore.Save"/>.
    /// </summary>
    public virtual IPersistedElementCore? LoadCore(string? storedText) => null;

    /// <summary>Creates and initializes the element view model for a stored item.</summary>
    public CanvasItemViewModel CreateViewModel(CanvasItem model, ElementServices services)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(services);
        CanvasItemViewModel vm = Create(model, services);
        vm.InitializeElement();
        return vm;
    }

    /// <summary>Constructs the element's view model (do not call virtual members here; use LoadElementData).</summary>
    protected abstract CanvasItemViewModel Create(CanvasItem model, ElementServices services);

    /// <summary>
    /// Creates a new card of this type at the context's position (slider, Quick Open). The default creates an
    /// element titled <see cref="NewTitle"/> with <see cref="CreateInitialContent"/> as its text.
    /// Override for prompts or pickers; return null when the user cancels.
    /// </summary>
    public virtual Task<CanvasItemViewModel?> CreateNewAsync(ElementCreationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        Point origin = context.TopLeftFor(DefaultSize);
        return context.Board.CreateElementAtAsync(
            Type,
            origin.X,
            origin.Y,
            title: NewTitle,
            textContent: CreateInitialContent(),
            size: DefaultSize);
    }

    /// <summary>
    /// The stored text of a new card. It holds no words, colours or numbers of ours, only what the card needs to work, such as
    /// an empty grid. A core whose default is a sample (for cards of earlier versions without a text) is saved empty here.
    /// </summary>
    protected virtual string? CreateInitialContent() => null;

    /// <summary>The text of a card made now; what Clear puts back.</summary>
    internal string? InitialContent => CreateInitialContent();

    public override string ToString() => $"{Type} ({DisplayName})";
}
