using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.Json;

namespace Maswadda.Application.RequestChains;

/// <summary>A value that goes into a request. A class without a text of its own, so that no log or message prints it by accident.</summary>
/// <param name="text">The value.</param>
/// <param name="isSecret">It must not be shown.</param>
/// <param name="isText">A text in the answer it came from, in contrast to a number or true.</param>
/// <param name="variables">The secret variables of the pad or the app that are in it.</param>
public sealed class ChainValue(string text, bool isSecret, bool isText = true, IReadOnlyList<string>? variables = null)
{
    public string Text { get; } = text;

    public bool IsSecret { get; } = isSecret;

    public bool IsText { get; } = isText;

    public IReadOnlyList<string> Variables { get; } = variables ?? [];
}

/// <summary>
/// The values a chain kept, and everything that must not be shown. It lives in memory only: never write it to a card, a file or a log.
/// </summary>
public sealed class ChainMemory
{
    public const string Hidden = "••••••";

    /// <summary>Shorter values are hidden where they stand alone, but not looked for inside other text: "1" is everywhere.</summary>
    private const int ShortestInside = 4;

    private readonly ConcurrentDictionary<string, ChainValue> _kept = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, bool> _hidden = new(StringComparer.Ordinal);

    public IReadOnlyCollection<string> Names => [.. _kept.Keys];

    public bool TryGet(string name, [NotNullWhen(true)] out ChainValue? value) => _kept.TryGetValue(name, out value);

    public void Keep(string name, ChainValue value)
    {
        ArgumentNullException.ThrowIfNull(value);
        _kept[name] = value;
        if (value.IsSecret)
        {
            Hide(value.Text);
        }
    }

    public void Forget(string name) => _kept.TryRemove(name, out _);

    /// <summary>From now on this value is masked in everything that is shown.</summary>
    public void Hide(string? value)
    {
        if (!string.IsNullOrEmpty(value))
        {
            _hidden[value] = true;
        }
    }

    public ChainMemory Copy()
    {
        var copy = new ChainMemory();
        copy.Add(this);
        return copy;
    }

    public void Add(ChainMemory other)
    {
        ArgumentNullException.ThrowIfNull(other);
        foreach ((string name, ChainValue value) in other._kept)
        {
            _kept[name] = value;
        }

        foreach (string value in other._hidden.Keys)
        {
            _hidden[value] = true;
        }
    }

    public bool IsHidden(string text) => _hidden.ContainsKey(text);

    /// <summary><paramref name="text"/> with every hidden value masked, also as it is written in an address or in JSON.</summary>
    public string Mask(string? text)
    {
        if (string.IsNullOrEmpty(text) || _hidden.IsEmpty)
        {
            return text ?? string.Empty;
        }

        if (IsHidden(text))
        {
            return Hidden;
        }

        var shown = new StringBuilder(text);
        foreach (string value in _hidden.Keys.Where(v => v.Length >= ShortestInside).SelectMany(Written).Distinct(StringComparer.Ordinal).OrderByDescending(v => v.Length))
        {
            shown.Replace(value, Hidden);
        }

        return shown.ToString();
    }

    private static string[] Written(string value) => [value, Uri.EscapeDataString(value), JsonEncodedText.Encode(value).ToString()];
}
