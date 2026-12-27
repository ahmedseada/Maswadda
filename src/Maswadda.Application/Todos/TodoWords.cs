using System.Buffers;
using Maswadda.Application.Calendar;

namespace Maswadda.Application.Todos;

/// <summary>One line with a word that marks open work.</summary>
/// <param name="Line">Counted from 1.</param>
/// <param name="Text">The line from the word on, without its indent and what is before.</param>
public sealed record TodoHit(int Line, string Word, string Text);

/// <summary>Finds whole words in a text, as they are written: "TODO" is not in "TODOS", "MY_TODO" or "todo".</summary>
public sealed class TodoWords
{
    public const int MaxWords = 20;
    public const int MaxWord = 40;
    public const int MaxText = 300;

    public static readonly IReadOnlyList<string> Default = ["TODO", "FIXME", "HACK"];

    private readonly IReadOnlyList<string> _words;
    private readonly SearchValues<string> _any;

    public TodoWords(IReadOnlyList<string> words)
    {
        _words = Clean(words);
        _any = SearchValues.Create([.. _words], StringComparison.Ordinal);
    }

    /// <summary>The words that can be looked for: no spaces, no hidden characters, each once.</summary>
    public static IReadOnlyList<string> Clean(IEnumerable<string>? words) =>
        [.. (words ?? []).Select(w => w?.Trim() ?? string.Empty)
            .Where(w => w.Length is > 0 and <= MaxWord && !w.Any(char.IsWhiteSpace) && OutsideText.Clean(w, MaxWord) == w)
            .Distinct(StringComparer.Ordinal).Take(MaxWords)];

    /// <summary>The words of a list that the user typed.</summary>
    public static IReadOnlyList<string> Parse(string typed) => Clean(typed.Split([',', ';', '،', ' ', '\t', '\r', '\n']));

    /// <summary>One hit for each line, at the first of its words.</summary>
    public IReadOnlyList<TodoHit> Find(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (_words.Count == 0 || !text.AsSpan().ContainsAny(_any))
        {
            return [];
        }

        List<TodoHit> hits = [];
        ReadOnlySpan<char> rest = text;
        for (int number = 1; ; number++)
        {
            int end = rest.IndexOfAny('\r', '\n');
            ReadOnlySpan<char> line = end < 0 ? rest : rest[..end];
            if (First(line) is ({ } word, int at))
            {
                string shown = OutsideText.Clean(line[at..Math.Min(line.Length, at + MaxText)].ToString(), MaxText).Trim();
                hits.Add(new TodoHit(number, word, WithoutEnd(shown)));
            }

            if (end < 0)
            {
                return hits;
            }

            rest = rest[(end + (rest[end] == '\r' && end + 1 < rest.Length && rest[end + 1] == '\n' ? 2 : 1))..];
        }
    }

    private (string? Word, int At) First(ReadOnlySpan<char> line)
    {
        (string? Word, int At) first = (null, int.MaxValue);
        if (!line.ContainsAny(_any))
        {
            return first;
        }

        foreach (string word in _words)
        {
            for (int from = 0; line[from..].IndexOf(word, StringComparison.Ordinal) is >= 0 and int found; from += found + 1)
            {
                int at = from + found;
                if (at >= first.At)
                {
                    break;
                }

                if (IsAlone(line, at, word))
                {
                    first = (word, at);
                    break;
                }
            }
        }

        return first;
    }

    /// <summary>No letter, digit or underscore goes on where the word begins or ends with one.</summary>
    private static bool IsAlone(ReadOnlySpan<char> line, int at, string word)
    {
        int end = at + word.Length;
        return !(at > 0 && IsPart(word[0]) && IsPart(line[at - 1])) && !(end < line.Length && IsPart(word[^1]) && IsPart(line[end]));
    }

    private static bool IsPart(char c) => char.IsLetterOrDigit(c) || c == '_';

    private static string WithoutEnd(string text)
    {
        foreach (string end in new[] { "*/", "-->", "*@", "#}" })
        {
            if (text.EndsWith(end, StringComparison.Ordinal))
            {
                return text[..^end.Length].TrimEnd();
            }
        }

        return text;
    }
}
