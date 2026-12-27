using System.Text.RegularExpressions;

namespace Maswadda.Application.Variables;

/// <summary>A text with its variables filled in.</summary>
/// <param name="Missing">Names of the text that no variable has; they stay as written.</param>
/// <param name="HasSecret">A secret value is in <paramref name="Text"/>: do not show, store, log or copy it.</param>
public sealed record VariableText(string Text, IReadOnlyList<string> Missing, bool HasSecret);

/// <summary>
/// The variables a card can use: those of its pad, then those shared with the whole app. A pad's own variable wins over a
/// shared one with the same name.
/// </summary>
public interface IVariableResolver
{
    /// <summary>Raised when any variable changed.</summary>
    event Action? Changed;

    /// <summary>Fills in the {{names}} of <paramref name="text"/> for a card of the pad <paramref name="boardId"/>.</summary>
    /// <param name="withSecrets">
    /// True only to use the text at once in something the user started, such as sending a request. False leaves the names of
    /// secret variables as written, for everything that is shown, copied, exported or stored.
    /// </param>
    Task<VariableText> ResolveAsync(string? text, Guid boardId, bool withSecrets, CancellationToken ct = default);
}

/// <summary>The one form of a variable in a text: {{name}}, in any script, with letters, digits, "_", "-" and ".".</summary>
public static partial class VariableSyntax
{
    public const int MaxName = 64;

    public static bool IsName(string? name) => name is { Length: > 0 and <= MaxName } && Name().IsMatch(name);

    /// <summary>The names used in <paramref name="text"/>, each once, in order.</summary>
    public static IReadOnlyList<string> Names(string? text) =>
        [.. Use().Matches(text ?? string.Empty).Select(m => m.Groups["name"].Value).Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>
    /// Replaces each {{name}} by its value; null keeps it as written. A value is put in once and not read again, so a value
    /// can't bring in others.
    /// </summary>
    public static string Replace(string? text, Func<string, string?> valueOf)
    {
        ArgumentNullException.ThrowIfNull(valueOf);
        return Replace(text, (name, _) => valueOf(name));
    }

    /// <summary>The same, for a value that depends on where its name stands (the index of its "{{").</summary>
    public static string Replace(string? text, Func<string, int, string?> valueOf)
    {
        ArgumentNullException.ThrowIfNull(valueOf);
        return Use().Replace(text ?? string.Empty, m => valueOf(m.Groups["name"].Value, m.Index) ?? m.Value);
    }

    [GeneratedRegex(@"\A[\p{L}_][\p{L}\p{M}\p{Nd}_.\-]*\z")]
    private static partial Regex Name();

    [GeneratedRegex(@"\{\{[ \t]*(?<name>[\p{L}_][\p{L}\p{M}\p{Nd}_.\-]{0,63})[ \t]*\}\}")]
    private static partial Regex Use();
}
