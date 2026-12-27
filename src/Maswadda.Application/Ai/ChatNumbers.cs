using System.Globalization;

namespace Maswadda.Application.Ai;

/// <summary>Reads the numbers a user types for a chat's model. An empty box is the default. The limits are what each setting means to Idrak.</summary>
public static class ChatNumbers
{
    /// <summary>Less leaves no room for the chat's own instructions, a card and an answer.</summary>
    public const int LeastContext = 512;

    public static bool Temperature(string? text, out float? value, out string? error) =>
        Read(text, v => v >= 0, "Temperature is 0 or more. 0 always takes the likeliest word.", out value, out error);

    public static bool TopP(string? text, out float? value, out string? error) =>
        Read(text, v => v is > 0 and <= 1, "Top-p is more than 0 and at most 1. 1 turns it off.", out value, out error);

    public static bool TopK(string? text, out int? value, out string? error) =>
        Read(text, v => v >= 0, "Top-k is a whole number, 0 or more. 0 turns it off.", out value, out error);

    public static bool LongestAnswer(string? text, out int? value, out string? error) =>
        Read(text, v => v >= 1, "The longest answer is a whole number of tokens, 1 or more.", out value, out error);

    public static bool RepeatPenalty(string? text, out float? value, out string? error) =>
        Read(text, v => v > 0, "The repeat penalty is more than 0. 1 turns it off.", out value, out error);

    public static bool Seed(string? text, out int? value, out string? error) =>
        Read(text, _ => true, "The seed is a whole number.", out value, out error);

    public static bool Context(string? text, int most, out int? value, out string? error) =>
        Read(text, v => v >= LeastContext && v <= most, $"The context is a whole number from {LeastContext} to {most}, the most this model can read.", out value, out error);

    private static bool Read(string? text, Func<float, bool> isRight, string wrong, out float? value, out string? error)
    {
        string plain = Plain(text);
        bool isNumber = float.TryParse(plain, NumberStyles.Float, CultureInfo.InvariantCulture, out float read) && float.IsFinite(read);
        return Take(plain, isNumber, read, isRight, wrong, out value, out error);
    }

    private static bool Read(string? text, Func<int, bool> isRight, string wrong, out int? value, out string? error)
    {
        string plain = Plain(text);
        return Take(plain, int.TryParse(plain, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int read), read, isRight, wrong, out value, out error);
    }

    private static bool Take<T>(string plain, bool isNumber, T read, Func<T, bool> isRight, string wrong, out T? value, out string? error)
        where T : struct
    {
        bool isEmpty = plain.Length == 0, isGood = isNumber && isRight(read);
        value = isGood ? read : null;
        error = isEmpty || isGood ? null : wrong;
        return error is null;
    }

    // Arabic digits and both decimal commas are typed as well.
    private static string Plain(string? text) =>
        string.Concat((text ?? string.Empty).Trim().Select(c => char.IsDigit(c) ? (char)('0' + (int)char.GetNumericValue(c)) : c is ',' or '٫' ? '.' : c));
}
