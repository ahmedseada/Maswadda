namespace Maswadda.App.AppWindows;

public enum AppTargetKind
{
    Card = 0,
    Pad = 1
}

/// <summary>
/// The card or pad that a window shows. Its text (<c>card:&lt;id&gt;</c>, <c>pad:&lt;id&gt;</c>) is all that a shortcut or another
/// program can say to Maswadda: it names something that exists already and carries no content and no command.
/// </summary>
public readonly record struct AppTarget(AppTargetKind Kind, Guid Id)
{
    /// <summary>The argument before the target, as shortcuts write it.</summary>
    public const string Argument = "--app";

    public const int MaxLength = 41;

    private const string CardPrefix = "card:";
    private const string PadPrefix = "pad:";

    public static AppTarget Card(Guid id) => new(AppTargetKind.Card, id);

    public static AppTarget Pad(Guid id) => new(AppTargetKind.Pad, id);

    /// <summary>Exactly what <see cref="ToString"/> writes; anything else is null.</summary>
    public static AppTarget? Parse(string? text)
    {
        if (text is not { Length: <= MaxLength })
        {
            return null;
        }

        AppTarget? found = text.StartsWith(CardPrefix, StringComparison.Ordinal) && Guid.TryParseExact(text.AsSpan(CardPrefix.Length), "D", out Guid card) ? Card(card)
            : text.StartsWith(PadPrefix, StringComparison.Ordinal) && Guid.TryParseExact(text.AsSpan(PadPrefix.Length), "D", out Guid pad) ? Pad(pad)
            : null;
        return found is { } target && target.Id != Guid.Empty && target.ToString() == text ? found : null;
    }

    /// <summary>The target of a start with <c>--app &lt;target&gt;</c> and nothing else.</summary>
    public static AppTarget? FromArguments(IReadOnlyList<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        return arguments is [Argument, var target] ? Parse(target) : null;
    }

    public override string ToString() => (Kind == AppTargetKind.Card ? CardPrefix : PadPrefix) + Id.ToString("D");
}
