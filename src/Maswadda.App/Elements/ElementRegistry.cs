using System.Reflection;
using System.Windows;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>
/// The catalogue of element types. Built by discovering every non-abstract <see cref="ElementDefinition"/>
/// subclass, so adding an element means adding its own files only. Drives the elements slider, creation,
/// Quick Open "New …" commands, view-model creation, body templates and legacy-type resolution.
/// </summary>
public sealed class ElementRegistry
{
    private static readonly Lazy<ElementRegistry> LazyDefault = new(() => Discover(typeof(ElementRegistry).Assembly));

    private readonly Dictionary<CanvasItemType, ElementDefinition> _byType;
    private readonly ElementDefinition _fallback;

    public ElementRegistry(IEnumerable<ElementDefinition> definitions)
    {
        ArgumentNullException.ThrowIfNull(definitions);
        _byType = [];
        foreach (ElementDefinition definition in definitions)
        {
            if (LegacyElementMigration.IsLegacy(definition.Type))
            {
                throw new InvalidOperationException(
                    $"{definition.GetType().Name} registers legacy type {definition.Type}; legacy types are migrated on load and need no definition.");
            }

            if (_byType.TryGetValue(definition.Type, out ElementDefinition? existing))
            {
                if (existing.IsPlaceholder == definition.IsPlaceholder)
                {
                    throw new InvalidOperationException(
                        $"Element type {definition.Type} is registered twice ({existing.GetType().Name} and {definition.GetType().Name}).");
                }

                if (existing.IsPlaceholder)
                {
                    _byType[definition.Type] = definition;
                }

                continue;
            }

            _byType[definition.Type] = definition;
        }

        All = _byType.Values.OrderBy(d => d.Category).ThenBy(d => d.SliderOrder).ThenBy(d => d.DisplayName, StringComparer.Ordinal).ToList();
        SliderEntries = All.Where(d => d.ShowInSlider).ToList();
        SearchEntries = All.Where(d => d.ShowInSlider || d is FileElementDefinition).ToList();
        GroupedSliderEntries =
        [
            .. SliderEntries.Where(d => d.IsPrimaryInSlider),
            .. SliderEntries.Where(d => !d.IsPrimaryInSlider)
                .GroupBy(d => d.Category)
                .Select(g => g.Count() == 1 ? (object)g.First() : new ElementGroup(g.Key, g.ToList()))
        ];
        _fallback = new GenericElementDefinition();
    }

    /// <summary>The application registry, discovered from the App assembly.</summary>
    public static ElementRegistry Default => LazyDefault.Value;

    /// <summary>Every registered definition, in slider order.</summary>
    public IReadOnlyList<ElementDefinition> All { get; }

    /// <summary>Definitions shown in the elements slider and as Quick Open "New …" commands.</summary>
    public IReadOnlyList<ElementDefinition> SliderEntries { get; }

    /// <summary>
    /// What "Add an element" in Quick Open finds: the slider's elements, and the file elements (image, video, PDF…), which
    /// have no slider button and ask for a file.
    /// </summary>
    public IReadOnlyList<ElementDefinition> SearchEntries { get; }

    /// <summary>
    /// The grouped slider: the primary element, then one entry per category in order, either an <see cref="ElementGroup"/>
    /// or, when the category has a single element, that <see cref="ElementDefinition"/> itself.
    /// </summary>
    public IReadOnlyList<object> GroupedSliderEntries { get; }

    /// <summary>Discovers every non-abstract <see cref="ElementDefinition"/> with a public parameterless constructor.</summary>
    public static ElementRegistry Discover(params Assembly[] assemblies)
    {
        IEnumerable<ElementDefinition> found = assemblies
            .SelectMany(SafeGetTypes)
            .Where(t => t is { IsAbstract: false, IsClass: true } &&
                        typeof(ElementDefinition).IsAssignableFrom(t) &&
                        t != typeof(GenericElementDefinition) &&
                        t.GetConstructor(Type.EmptyTypes) is not null)
            .Select(t => (ElementDefinition)Activator.CreateInstance(t)!);
        return new ElementRegistry(found);
    }

    /// <summary>The definition for <paramref name="type"/>; legacy types resolve to their replacement.</summary>
    public ElementDefinition? Find(CanvasItemType type) =>
        _byType.GetValueOrDefault(LegacyElementMigration.TargetOf(type));

    /// <summary>Like <see cref="Find"/>, but falls back to a generic text element for types nobody registered yet.</summary>
    public ElementDefinition Get(CanvasItemType type) => Find(type) ?? _fallback;

    public bool IsRegistered(CanvasItemType type) => Find(type) is not null;

    /// <summary>Migrates a legacy item if needed and creates its element view model.</summary>
    public CanvasItemViewModel CreateViewModel(CanvasItem model, ElementServices services)
    {
        ArgumentNullException.ThrowIfNull(model);
        CanvasItem current = LegacyElementMigration.Migrate(model);
        return Get(current.ItemType).CreateViewModel(current, services);
    }

    /// <summary>Loads the core of a stored item without a view model (copy, search, AI over raw items); null when the type has none.</summary>
    public IPersistedElementCore? LoadCore(CanvasItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return Get(item.ItemType).LoadCore(item.TextContent);
    }

    /// <summary>Merges the chrome and every element's ResourceDictionary into <paramref name="target"/> (app startup).</summary>
    public void MergeResources(ResourceDictionary target)
    {
        ArgumentNullException.ThrowIfNull(target);
        IEnumerable<string> paths = new[] { ElementChrome.ResourceDictionaryPath, _fallback.ResourceDictionaryPath }
            .Concat(All.Select(d => d.ResourceDictionaryPath))
            .OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase);

        foreach (string path in paths)
        {
            target.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri($"pack://application:,,,/Maswadda.App;component/{path.TrimStart('/')}", UriKind.Absolute)
            });
        }
    }

    private static IEnumerable<Type> SafeGetTypes(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            return ex.Types.OfType<Type>();
        }
    }
}
