using Maswadda.Domain.Enums;

namespace Maswadda.Application.Elements.Conversion;

/// <summary>
/// Every element type's <see cref="IElementContentAdapter"/>, in "Convert to ▸" menu order. Legacy types are readable
/// (as their replacement) but never offered as targets.
/// </summary>
// WAVE2-MERGE: once F's element registry lands, build this list from the ElementDefinitions (display name, icon, default
// size, slider order) instead of the table below, so a new element registers its conversion in its own file.
public sealed class ElementConversionRegistry
{
    private readonly List<IElementContentAdapter> _adapters = [];
    private readonly Dictionary<CanvasItemType, IElementContentAdapter> _byType = [];

    /// <summary>Adapters in menu order (legacy aliases excluded).</summary>
    public IReadOnlyList<IElementContentAdapter> Adapters => _adapters;

    /// <summary>The registry with every built-in element type.</summary>
    public static ElementConversionRegistry CreateDefault()
    {
        var registry = new ElementConversionRegistry();
        var text = new TextContentAdapter();
        var code = new CodeContentAdapter();
        var link = new LinkContentAdapter();
        var frame = new CoreContentAdapter<FrameElementCore>(CanvasItemType.Frame, "Frame", (640, 420), ContentShape.Text);

        registry.Register(text);
        registry.Register(code);
        registry.Register(new BulletListContentAdapter());
        registry.Register(new TaskListContentAdapter());
        registry.Register(new TreeViewContentAdapter());
        registry.Register(new CoreContentAdapter<TableElementCore>(CanvasItemType.Table, "Table", (420, 220), ContentShape.Table, growsWithRows: true));
        registry.Register(link);
        registry.Register(new CoreContentAdapter<QrCodeElementCore>(CanvasItemType.QrCode, "QR code", (240, 280), ContentShape.Single));
        registry.Register(new CoreContentAdapter<MermaidElementCore>(CanvasItemType.Mermaid, "Mermaid diagram", (420, 300), ContentShape.Outline));
        registry.Register(new CoreContentAdapter<LatexElementCore>(CanvasItemType.Latex, "LaTeX formula", (320, 140), ContentShape.Single));
        registry.Register(new CoreContentAdapter<DataViewerElementCore>(CanvasItemType.DataViewer, "Data viewer (JSON/YAML)", (380, 300), ContentShape.Outline));
        registry.Register(new CoreContentAdapter<TextDiffElementCore>(CanvasItemType.TextDiff, "Text diff", (520, 320), ContentShape.Text));
        registry.Register(new CoreContentAdapter<DecisionMatrixElementCore>(CanvasItemType.DecisionMatrix, "Decision matrix", (480, 260), ContentShape.Table, growsWithRows: true));
        registry.Register(frame);
        registry.Register(new CoreContentAdapter<FlowShapeElementCore>(CanvasItemType.FlowShape, "Flow shape", (190, 100), ContentShape.Single));
        registry.Register(new CoreContentAdapter<ReminderElementCore>(CanvasItemType.Reminder, "Reminder", (300, 150), ContentShape.Single));
        registry.Register(new CoreContentAdapter<CalendarElementCore>(CanvasItemType.Calendar, "Calendar", (560, 460), ContentShape.Outline));
        registry.Register(new CoreContentAdapter<CalendarElementCore>(CanvasItemType.Agenda, "Agenda", (340, 420), ContentShape.Outline));
        registry.Register(new CoreContentAdapter<TimerElementCore>(CanvasItemType.Timer, "Timer", (260, 160), ContentShape.Single));
        registry.Register(new CoreContentAdapter<CounterElementCore>(CanvasItemType.Counter, "Counter", (220, 140), ContentShape.Single));
        registry.Register(new CoreContentAdapter<ColorPaletteElementCore>(CanvasItemType.ColorPalette, "Colour palette", (360, 160), ContentShape.Outline));
        registry.Register(new CoreContentAdapter<ContactElementCore>(CanvasItemType.Contact, "Contact", (300, 220), ContentShape.Outline));
        registry.Register(new CoreContentAdapter<SecretElementCore>(
            CanvasItemType.Secret,
            "Secret",
            (280, 140),
            ContentShape.Single,
            sourceBlockReason: ConversionMessages.SecretRefused));
        registry.Register(new CoreContentAdapter<InkElementCore>(
            CanvasItemType.Ink,
            "Ink drawing",
            (360, 260),
            ContentShape.Single,
            sourceBlockReason: InkElementCore.ConversionBlockReason,
            targetBlockReason: "Drawings are made with the pen, not from text."));

        registry.Register(new MediaContentAdapter(CanvasItemType.Image, "Image", (300, 220)));
        registry.Register(new MediaContentAdapter(CanvasItemType.Audio, "Audio", (320, 148)));
        registry.Register(new MediaContentAdapter(CanvasItemType.Video, "Video", (320, 224)));
        registry.Register(new MediaContentAdapter(CanvasItemType.Pdf, "PDF", (260, 145)));
        registry.Register(new MediaContentAdapter(CanvasItemType.File, "File", (250, 120)));
        registry.Register(new MediaContentAdapter(CanvasItemType.FolderShortcut, "Folder shortcut", (280, 124)));
        registry.Register(new MediaContentAdapter(CanvasItemType.AppShortcut, "App shortcut", (280, 124)));
        registry.Register(new MediaContentAdapter(CanvasItemType.BoardPortal, "Pad portal", (280, 134)));

        registry.RegisterAlias(new LegacyAliasAdapter(CanvasItemType.Markdown, new CodeContentAdapter(CanvasItemType.Markdown, "Markdown", fixedLanguage: CodeLanguageDetector.Markdown)));
        registry.RegisterAlias(new LegacyAliasAdapter(CanvasItemType.Callout, text));
        registry.RegisterAlias(new LegacyAliasAdapter(CanvasItemType.EmbedBrowser, link));
        registry.RegisterAlias(new LegacyAliasAdapter(CanvasItemType.SectionHeader, frame));
        return registry;
    }

    /// <summary>Adds or replaces the adapter for its type (menu order follows registration order).</summary>
    public void Register(IElementContentAdapter adapter)
    {
        ArgumentNullException.ThrowIfNull(adapter);
        if (_byType.TryGetValue(adapter.Type, out IElementContentAdapter? existing))
        {
            _adapters[_adapters.IndexOf(existing)] = adapter;
        }
        else
        {
            _adapters.Add(adapter);
        }

        _byType[adapter.Type] = adapter;
    }

    /// <summary>The adapter for <paramref name="type"/> (legacy types resolve to their replacement's reader), or null.</summary>
    public IElementContentAdapter? Find(CanvasItemType type) => _byType.GetValueOrDefault(type);

    /// <summary>Adapters that can receive converted content (offered in menus, possibly greyed out per card).</summary>
    public IEnumerable<IElementContentAdapter> Targets => _adapters.Where(a => a.TargetBlockReason is null);

    private void RegisterAlias(IElementContentAdapter alias) => _byType[alias.Type] = alias;
}
