using System.Globalization;
using Maswadda.Application.Models;

namespace Maswadda.App.Settings;

/// <summary>Left-hand categories of the Settings page, in display order.</summary>
public enum SettingCategory
{
    General = 0,
    Appearance = 1,
    Canvas = 2,
    Elements = 3,
    Pads = 4,
    AiModels = 5,
    Shortcuts = 6,
    LogsAbout = 7,
    Performance = 8,
    Diagnostics = 9,
    Integrations = 10
}

/// <summary>Title, one-line description and icon of a settings category.</summary>
public sealed record SettingCategoryInfo(SettingCategory Id, string Title, string Description, string IconKey);

/// <summary>A selectable value of a <see cref="ChoiceSettingDescriptor"/>.</summary>
/// <param name="Value">Stored value (an enum member or a string id).</param>
/// <param name="Label">Text shown in the list.</param>
/// <param name="Description">Optional second line / tooltip.</param>
/// <param name="Preview">Optional visual (for example a background swatch mask).</param>
public sealed record ChoiceOption(object Value, string Label, string? Description = null, object? Preview = null)
{
    public override string ToString() => Label;
}

/// <summary>
/// Describes one setting once: where it lives, how it is labelled and explained, its type and range, and how to read
/// and write it on <see cref="AppSettings"/>. The Settings page, its search, validation and persistence are all
/// generated from these descriptors (see <see cref="SettingsCatalog"/>), so adding a setting is one entry.
/// </summary>
public abstract class SettingDescriptor
{
    protected SettingDescriptor(string key, SettingCategory category, string label, string description)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        Key = key;
        Category = category;
        Label = label;
        Description = description ?? string.Empty;
    }

    /// <summary>Stable id (the <see cref="AppSettings"/> property name for value settings).</summary>
    public string Key { get; }

    public SettingCategory Category { get; }

    public string Label { get; }

    /// <summary>Explains what the setting does; shown under the label and as the tooltip.</summary>
    public string Description { get; }

    /// <summary>Optional sub-heading inside the category.</summary>
    public string? Section { get; init; }

    /// <summary>Extra words that should find this setting in the search box.</summary>
    public IReadOnlyList<string> Keywords { get; init; } = [];

    /// <summary>When set, the row is disabled unless this returns true (for example the AI master switch).</summary>
    public Func<AppSettings, bool>? EnabledWhen { get; init; }

    /// <summary>True when every word of <paramref name="query"/> appears in the label, description, section, keywords or category title.</summary>
    public bool Matches(string? query, string? categoryTitle = null)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return true;
        }

        string haystack = string.Join(
            ' ',
            [Label, Description, Section ?? string.Empty, categoryTitle ?? string.Empty, Key, .. Keywords]);
        return query
            .Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries)
            .All(term => haystack.Contains(term, StringComparison.OrdinalIgnoreCase));
    }
}

/// <summary>
/// A value setting on a model (<see cref="AppSettings"/> for the Settings page, or another record such as a pad's
/// background) with a typed getter and a non-destructive setter (<c>with</c>). The same row types and templates render
/// any model's descriptors.
/// </summary>
public abstract class ValueSettingDescriptor<TModel, T> : SettingDescriptor
{
    protected ValueSettingDescriptor(
        string key,
        SettingCategory category,
        string label,
        string description,
        Func<TModel, T> get,
        Func<TModel, T, TModel> set)
        : base(key, category, label, description)
    {
        Get = get ?? throw new ArgumentNullException(nameof(get));
        Set = set ?? throw new ArgumentNullException(nameof(set));
    }

    public Func<TModel, T> Get { get; }

    public Func<TModel, T, TModel> Set { get; }
}

/// <summary>On/off setting (check box).</summary>
public class ToggleSettingDescriptor<TModel> : ValueSettingDescriptor<TModel, bool>
{
    public ToggleSettingDescriptor(string key, SettingCategory category, string label, string description, Func<TModel, bool> get, Func<TModel, bool, TModel> set)
        : base(key, category, label, description, get, set)
    {
    }
}

/// <summary>Numeric setting typed into a box and validated when committed (Enter or leaving the box).</summary>
public class NumberSettingDescriptor<TModel> : ValueSettingDescriptor<TModel, double>
{
    public NumberSettingDescriptor(string key, SettingCategory category, string label, string description, NumberRange range, Func<TModel, double> get, Func<TModel, double, TModel> set)
        : base(key, category, label, description, get, set)
    {
        Range = range ?? throw new ArgumentNullException(nameof(range));
    }

    public NumberRange Range { get; }
}

/// <summary>Pick-one setting (drop-down, or a swatch gallery when the options carry previews).</summary>
public class ChoiceSettingDescriptor<TModel> : ValueSettingDescriptor<TModel, object>
{
    public ChoiceSettingDescriptor(string key, SettingCategory category, string label, string description, IReadOnlyList<ChoiceOption> options, Func<TModel, object> get, Func<TModel, object, TModel> set)
        : base(key, category, label, description, get, set)
    {
        Options = options ?? throw new ArgumentNullException(nameof(options));
    }

    public IReadOnlyList<ChoiceOption> Options { get; }

    /// <summary>Adapts a typed enum setter to the boxed setter of a choice (ignores values of another type).</summary>
    public static Func<TModel, object, TModel> EnumSetter<TEnum>(Func<TModel, TEnum, TModel> set)
        where TEnum : struct, Enum =>
        (m, v) => v is TEnum typed ? set(m, typed) : m;
}

/// <summary>Free text setting; <see cref="IsPath"/> adds a folder picker.</summary>
public class TextSettingDescriptor<TModel> : ValueSettingDescriptor<TModel, string?>
{
    public TextSettingDescriptor(string key, SettingCategory category, string label, string description, Func<TModel, string?> get, Func<TModel, string?, TModel> set)
        : base(key, category, label, description, get, set)
    {
    }

    public bool IsPath { get; init; }

    public string? Placeholder { get; init; }

    /// <summary>What is wrong with a typed text, or null when it can be saved. Empty text is not asked about.</summary>
    public Func<string, string?>? Check { get; init; }
}

/// <summary>An <see cref="AppSettings"/> on/off setting.</summary>
public sealed class ToggleSettingDescriptor : ToggleSettingDescriptor<AppSettings>
{
    public ToggleSettingDescriptor(string key, SettingCategory category, string label, string description, Func<AppSettings, bool> get, Func<AppSettings, bool, AppSettings> set)
        : base(key, category, label, description, get, set)
    {
    }
}

/// <summary>An <see cref="AppSettings"/> number setting.</summary>
public sealed class NumberSettingDescriptor : NumberSettingDescriptor<AppSettings>
{
    public NumberSettingDescriptor(string key, SettingCategory category, string label, string description, NumberRange range, Func<AppSettings, double> get, Func<AppSettings, double, AppSettings> set)
        : base(key, category, label, description, range, get, set)
    {
    }
}

/// <summary>An <see cref="AppSettings"/> pick-one setting.</summary>
public sealed class ChoiceSettingDescriptor : ChoiceSettingDescriptor<AppSettings>
{
    public ChoiceSettingDescriptor(string key, SettingCategory category, string label, string description, IReadOnlyList<ChoiceOption> options, Func<AppSettings, object> get, Func<AppSettings, object, AppSettings> set)
        : base(key, category, label, description, options, get, set)
    {
    }

    /// <summary>One option per member of an enum, labelled by <paramref name="optionLabel"/>.</summary>
    public static IReadOnlyList<ChoiceOption> EnumOptions<TEnum>(Func<TEnum, string> optionLabel)
        where TEnum : struct, Enum =>
        Enum.GetValues<TEnum>().Select(v => new ChoiceOption(v, optionLabel(v))).ToList();
}

/// <summary>An <see cref="AppSettings"/> text setting.</summary>
public sealed class TextSettingDescriptor : TextSettingDescriptor<AppSettings>
{
    public TextSettingDescriptor(string key, SettingCategory category, string label, string description, Func<AppSettings, string?> get, Func<AppSettings, string?, AppSettings> set)
        : base(key, category, label, description, get, set)
    {
    }

    /// <summary>Trims the input and turns blank text into null.</summary>
    public static string? Normalize(string? text) =>
        string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}

/// <summary>Helpers for <see cref="AppSettings"/> descriptors.</summary>
public static class SettingDescriptorExtensions
{
    /// <summary>The value the setting has in <see cref="AppSettings.Default"/>.</summary>
    public static T DefaultValue<T>(this ValueSettingDescriptor<AppSettings, T> descriptor) =>
        descriptor.Get(AppSettings.Default);
}

/// <summary>A button that runs an action (open a folder, probe hardware, reset). The view model maps <see cref="ActionId"/> to a command.</summary>
public sealed class ActionSettingDescriptor : SettingDescriptor
{
    public ActionSettingDescriptor(string key, SettingCategory category, string label, string description, string buttonLabel)
        : base(key, category, label, description)
    {
        ButtonLabel = buttonLabel;
    }

    public string ButtonLabel { get; }

    public string ActionId => Key;
}

/// <summary>Read-only information row (version, folders, a keyboard shortcut).</summary>
public sealed class InfoSettingDescriptor : SettingDescriptor
{
    public InfoSettingDescriptor(string key, SettingCategory category, string label, string description, Func<AppSettings, string> value)
        : base(key, category, label, description)
    {
        Value = value ?? throw new ArgumentNullException(nameof(value));
    }

    public Func<AppSettings, string> Value { get; }

    /// <summary>Render the value as a key chord badge (Shortcuts page).</summary>
    public bool IsShortcut { get; init; }
}

/// <summary>Colour of an information badge (model verdicts, AI Doctor results).</summary>
public enum BadgeTone
{
    Neutral = 0,
    Good = 1,
    Warning = 2,
    Problem = 3
}

/// <summary>Allowed range of a number setting, with parsing and validation used when the value is committed.</summary>
/// <param name="Min">Smallest allowed value.</param>
/// <param name="Max">Largest allowed value.</param>
/// <param name="WholeNumber">Only integers are allowed.</param>
/// <param name="Unit">Unit shown after the box (px, s, KB, min).</param>
/// <param name="Decimals">Decimals kept when formatting.</param>
public sealed record NumberRange(double Min, double Max, bool WholeNumber = false, string? Unit = null, int Decimals = 2)
{
    /// <summary>Human-readable range, for example "8 – 96 px".</summary>
    public string Hint => $"{Format(Min)} – {Format(Max)}{(string.IsNullOrEmpty(Unit) ? string.Empty : " " + Unit)}";

    /// <summary>
    /// Parses what the user typed. Accepts "." or "," as the decimal separator and surrounding spaces. Returns false with a
    /// plain-language message when the text is not a number, not a whole number when one is required, or out of range.
    /// Values are never clamped silently.
    /// </summary>
    public bool TryParse(string? text, out double value, out string? error)
    {
        value = 0;
        string normalized = (text ?? string.Empty).Trim().Replace('\u066B', '.');
        if (normalized.Contains(',', StringComparison.Ordinal) && !normalized.Contains('.', StringComparison.Ordinal))
        {
            normalized = normalized.Replace(',', '.');
        }

        if (normalized.Length == 0
            || !double.TryParse(normalized, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed)
            || double.IsNaN(parsed)
            || double.IsInfinity(parsed))
        {
            error = $"Enter a {(WholeNumber ? "whole number" : "number")} from {Format(Min)} to {Format(Max)}.";
            return false;
        }

        if (WholeNumber && Math.Abs(parsed - Math.Round(parsed)) > 1e-9)
        {
            error = $"Enter a whole number from {Format(Min)} to {Format(Max)}.";
            return false;
        }

        if (parsed < Min - 1e-9 || parsed > Max + 1e-9)
        {
            error = $"Must be between {Format(Min)} and {Format(Max)}{(string.IsNullOrEmpty(Unit) ? string.Empty : " " + Unit)}.";
            return false;
        }

        value = WholeNumber ? Math.Round(parsed) : Math.Round(parsed, Decimals);
        error = null;
        return true;
    }

    /// <summary>Formats a value the way the box shows it (invariant culture, no trailing zeros).</summary>
    public string Format(double value) =>
        WholeNumber
            ? Math.Round(value).ToString("0", CultureInfo.InvariantCulture)
            : Math.Round(value, Decimals).ToString("0.##########", CultureInfo.InvariantCulture);
}
