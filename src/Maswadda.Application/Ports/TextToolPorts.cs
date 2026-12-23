namespace Maswadda.Application.Ports;

// Model-free text tools built on Idrak (idrak-capabilities.md Part 2, group C and S-G3).
// Each port is one concern; the Idrak adapters live in Maswadda.Ai.Idrak/Extras and the fallbacks in
// Maswadda.Infrastructure/Ai/NoOpIdrakExtrasServices.cs.
// WAVE2-MERGE: UI surfaces (no UI is wired yet):
//   B1  Quick Open engine -> ITextSearchMatcherPort (Prepare per card, Find, Rank, Start/Length for the snippet highlight);
//       Copy submenu -> IBidiTextPort ("Bidi-safe" / "Pre-shaped Arabic", visible when ContainsRightToLeft);
//       paste hook "Clean on paste" -> ITextCleanerPort (undo toast text: TextCleanResult.Describe());
//       Quick Open commands "Insert placeholder text (English / Arabic)" -> IPlaceholderTextPort.
//   C/F Code card (json) action "Repair JSON" -> IJsonRepairPort; Code card language "jinja" Template mode ->
//       ITemplateRenderPort + TemplateContextBuilder; Text card action "Clean text" -> ITextCleanerPort;
//       popup Ctrl+F -> ITextSearchMatcherPort.Find(query, prepared, from).
//   D2  DataViewer: offer "Repair JSON" when parsing fails -> IJsonRepairPort.

/// <summary>How a search hit was found (S-C1, S-C3).</summary>
public enum TextSearchMatchKind
{
    /// <summary>The query occurs as typed (case ignored).</summary>
    Exact = 0,

    /// <summary>The query occurs once both sides are folded (Arabic diacritics, tatweel, alef/hamza/yaa forms, width and case).</summary>
    Folded = 1,

    /// <summary>A Latin query matched the romanized form of Arabic text ("taqrir" finds "تقرير").</summary>
    Romanized = 2,

    /// <summary>The query matched with small differences (typos, a missing letter).</summary>
    Fuzzy = 3
}

/// <summary>Switches for <see cref="ITextSearchMatcherPort.Find(string, PreparedSearchText, int, TextSearchOptions?)"/>.</summary>
/// <param name="AllowFolded">Try the folded (Arabic-normalized) form when the exact text does not match.</param>
/// <param name="AllowRomanized">Try a Latin query against the romanized form of Arabic text.</param>
/// <param name="AllowTypos">Fall back to typo-tolerant matching.</param>
/// <param name="MaxErrorRate">The share of the query's letters that may differ in a fuzzy match (0 to 0.5).</param>
/// <param name="WordBoundaries">Fuzzy matches must start and end at word edges.</param>
public sealed record TextSearchOptions(
    bool AllowFolded = true,
    bool AllowRomanized = true,
    bool AllowTypos = true,
    double MaxErrorRate = 0.25,
    bool WordBoundaries = false)
{
    public static TextSearchOptions Default { get; } = new();

    /// <summary>Exact, folded and romanized matching only (no typo tolerance), for strict filters.</summary>
    public static TextSearchOptions NoTypos { get; } = new(AllowTypos: false);
}

/// <summary>A search hit: a span of the ORIGINAL text (so a caller can highlight it) and how it was found.</summary>
/// <param name="Start">The first UTF-16 index of the hit in the original text.</param>
/// <param name="Length">The hit's length in the original text.</param>
/// <param name="Kind">How it was found.</param>
/// <param name="Distance">The edit distance of a fuzzy hit (0 otherwise).</param>
public sealed record TextSearchHit(int Start, int Length, TextSearchMatchKind Kind, int Distance = 0)
{
    public int End => Start + Length;

    /// <summary>A rank where lower is better: exact before folded before romanized before fuzzy, then by distance.</summary>
    public int Rank => ((int)Kind * 1000) + Distance;
}

/// <summary>
/// Folded text with, for each folded character, the index of the original character it came from, so a hit in the
/// folded text maps back to the original.
/// </summary>
public sealed record FoldedText(string Text, IReadOnlyList<int> SourceIndices)
{
    /// <summary>The span of the original text that folded characters [start, start + length) came from.</summary>
    public (int Start, int Length) MapToSource(int start, int length, int sourceLength)
    {
        if (Text.Length == 0 || length <= 0)
        {
            return (0, 0);
        }

        int first = SourceIndices[Math.Clamp(start, 0, SourceIndices.Count - 1)];
        int lastFolded = Math.Clamp(start + length - 1, 0, SourceIndices.Count - 1);
        int afterLast = lastFolded + 1 < SourceIndices.Count ? SourceIndices[lastFolded + 1] : sourceLength;
        int end = Math.Max(afterLast, SourceIndices[lastFolded] + 1);
        return (first, Math.Max(1, end - first));
    }
}

/// <summary>
/// Text prepared once for repeated searching (cache it per card and rebuild it when the card's text changes): the
/// original, its folded form, and the romanized form of its Arabic words with a map back to the original words.
/// </summary>
public sealed record PreparedSearchText(
    string Original,
    FoldedText Folded,
    string? Romanized,
    IReadOnlyList<int>? RomanizedWordStarts,
    IReadOnlyList<int>? RomanizedWordEnds);

/// <summary>
/// Arabic-aware, typo-tolerant text matching (S-C1 Romanized Arabic Search + S-C3 Typo-Tolerant Find &amp; Quote Locator):
/// one engine for Quick Open, Ctrl+F inside the popup, "Find quote" and the MCP text tool.
/// </summary>
public interface ITextSearchMatcherPort
{
    /// <summary>
    /// The text folded for matching: NFKC, case folded, Arabic harakat and tatweel removed, alef/hamza forms unified
    /// (أ إ آ ٱ → ا, ؤ → و, ئ → ي), ى → ي, ة → ه, and Arabic-Indic digits → ASCII digits.
    /// </summary>
    FoldedText Fold(string text);

    /// <summary>The Latin romanization of the Arabic in <paramref name="text"/> (uroman), or null when it has none.</summary>
    string? Romanize(string text);

    /// <summary>Prepares <paramref name="text"/> for repeated <see cref="Find(string, PreparedSearchText, int, TextSearchOptions?)"/> calls.</summary>
    PreparedSearchText Prepare(string text);

    /// <summary>
    /// The best hit of <paramref name="query"/> in <paramref name="text"/> at or after <paramref name="from"/> (an index
    /// of the original text), trying exact, folded, romanized, then fuzzy matching as the options allow; null when none.
    /// A long query (a pasted quote) is located with the same rules, so small differences still find it.
    /// </summary>
    TextSearchHit? Find(string query, PreparedSearchText text, int from = 0, TextSearchOptions? options = null);

    /// <summary>Shorthand for <see cref="Find(string, PreparedSearchText, int, TextSearchOptions?)"/> on unprepared text.</summary>
    TextSearchHit? Find(string query, string text, int from = 0, TextSearchOptions? options = null);
}

/// <summary>
/// Bidi-safe and pre-shaped copies of mixed Arabic/English text (S-C2): what "Copy plain" offers for text with
/// right-to-left runs, and what the integrated terminal can paste.
/// </summary>
public interface IBidiTextPort
{
    /// <summary>Whether <paramref name="text"/> has any right-to-left (Arabic or Hebrew) letters.</summary>
    bool ContainsRightToLeft(string text);

    /// <summary>
    /// The text with Unicode marks so it shows the same in apps that guess direction from the first letter: each line
    /// starts with RLM or LRM for its direction (<paramref name="rightToLeft"/>, or each line's own first strong letter
    /// when null), and each run of the other direction is wrapped in an isolate (LRI/RLI … PDI) so the numbers and
    /// punctuation at its edges stay where they belong. Visually identical in Maswadda.
    /// </summary>
    string ToBidiSafe(string text, bool? rightToLeft = null);

    /// <summary>
    /// The text with Arabic letters replaced by their joined presentation forms, each line in visual (left-to-right
    /// display) order, for apps that cannot join or reorder Arabic (some terminals, older design tools).
    /// </summary>
    string ToPreShaped(string text, bool? rightToLeft = null);
}

/// <summary>The outcome of <see cref="IJsonRepairPort.Repair"/> (S-C4).</summary>
/// <param name="IsValid">Whether the result is valid JSON.</param>
/// <param name="WasRepaired">Whether the input needed repairs (trailing commas, quotes, comments, unquoted keys, truncation).</param>
/// <param name="Text">The JSON (indented when asked); the input unchanged when it could not be repaired.</param>
/// <param name="Error">Why it could not be repaired, when <see cref="IsValid"/> is false.</param>
public sealed record JsonRepairOutcome(bool IsValid, bool WasRepaired, string Text, string? Error = null);

/// <summary>One-click JSON repair for Code cards (language json), the DataViewer and pasted text (S-C4).</summary>
public interface IJsonRepairPort
{
    /// <summary>Whether <paramref name="text"/> parses as strict JSON already.</summary>
    bool IsValidJson(string text);

    /// <summary>Repairs <paramref name="text"/> into valid JSON when it can.</summary>
    JsonRepairOutcome Repair(string text, bool indent = true);
}

/// <summary>The outcome of rendering a Jinja template (S-C5).</summary>
/// <param name="Succeeded">Whether it rendered.</param>
/// <param name="Output">The rendered text ("" on failure).</param>
/// <param name="Error">The parse or render error, when it failed.</param>
public sealed record TemplateRenderOutcome(bool Succeeded, string Output, string? Error = null);

/// <summary>Deterministic Jinja templates rendered from connected cards (S-C5 Jinja Template Cards).</summary>
public interface ITemplateRenderPort
{
    /// <summary>Checks that <paramref name="template"/> parses; the error names the line when it does not.</summary>
    TemplateRenderOutcome Validate(string template);

    /// <summary>
    /// Renders <paramref name="template"/> with <paramref name="variables"/> (nested values are
    /// <c>Dictionary&lt;string, object?&gt;</c> and <c>List&lt;object?&gt;</c>, as
    /// <see cref="Services.Extras.TemplateContextBuilder"/> builds them). Rendering is bounded in steps and output.
    /// </summary>
    TemplateRenderOutcome Render(string template, IReadOnlyDictionary<string, object?> variables);
}

/// <summary>What <see cref="ITextCleanerPort.Clean"/> fixes (S-C6). <see cref="Default"/> is safe for any paste.</summary>
[Flags]
public enum TextCleanOptions
{
    None = 0,

    /// <summary>Zero-width space, word joiner, soft hyphen and other invisible format characters (ZWJ and ZWNJ are kept: emoji and Persian need them).</summary>
    InvisibleCharacters = 1,

    /// <summary>Byte-order marks (U+FEFF) anywhere in the text.</summary>
    ByteOrderMarks = 2,

    /// <summary>No-break, thin, em, ideographic and other odd spaces become plain spaces.</summary>
    OddSpaces = 4,

    /// <summary>Control characters other than tab, line feed and carriage return.</summary>
    ControlCharacters = 8,

    /// <summary>Decomposed letters composed (Unicode NFC), so "é" typed two ways matches.</summary>
    ComposeCharacters = 16,

    /// <summary>Arabic tatweel (kashida, ـ) removed.</summary>
    Tatweel = 32,

    /// <summary>Bidi control marks (LRM, RLM, LRE … PDI) removed.</summary>
    BidiControls = 64,

    /// <summary>Spaces and tabs at line ends removed; Windows and old Mac line breaks become "\n".</summary>
    LineEnds = 128,

    Default = InvisibleCharacters | ByteOrderMarks | OddSpaces | ControlCharacters | ComposeCharacters,
    All = Default | Tatweel | BidiControls | LineEnds
}

/// <summary>The outcome of <see cref="ITextCleanerPort.Clean"/>: the clean text and a count per kind of fix.</summary>
public sealed record TextCleanResult(string Text, IReadOnlyDictionary<TextCleanOptions, int> Fixes)
{
    public int TotalFixes => Fixes.Values.Sum();

    public bool Changed => TotalFixes > 0;

    /// <summary>A short summary for an undo toast, e.g. "Removed 3 invisible characters, fixed 2 odd spaces".</summary>
    public string Describe()
    {
        if (!Changed)
        {
            return "Text was already clean";
        }

        var parts = new List<string>();
        foreach ((TextCleanOptions kind, int count) in Fixes.Where(f => f.Value > 0).OrderBy(f => (int)f.Key))
        {
            parts.Add(kind switch
            {
                TextCleanOptions.InvisibleCharacters => $"removed {count} invisible character{Plural(count)}",
                TextCleanOptions.ByteOrderMarks => $"removed {count} byte-order mark{Plural(count)}",
                TextCleanOptions.OddSpaces => $"fixed {count} odd space{Plural(count)}",
                TextCleanOptions.ControlCharacters => $"removed {count} control character{Plural(count)}",
                TextCleanOptions.ComposeCharacters => $"composed {count} letter{Plural(count)}",
                TextCleanOptions.Tatweel => $"removed {count} tatweel",
                TextCleanOptions.BidiControls => $"removed {count} direction mark{Plural(count)}",
                TextCleanOptions.LineEnds => $"fixed {count} line end{Plural(count)}",
                _ => $"{count} {kind}"
            });
        }

        string joined = string.Join(", ", parts);
        return char.ToUpperInvariant(joined[0]) + joined[1..];
    }

    private static string Plural(int count) => count == 1 ? string.Empty : "s";
}

/// <summary>Paste cleaner and Unicode normalizer (S-C6): "Clean on paste" and the card action "Clean text".</summary>
public interface ITextCleanerPort
{
    TextCleanResult Clean(string text, TextCleanOptions options = TextCleanOptions.Default);
}

/// <summary>Language of placeholder text (S-C7).</summary>
public enum PlaceholderLanguage
{
    English = 0,
    Arabic = 1
}

/// <summary>What placeholder text is counted in (S-C7).</summary>
public enum PlaceholderUnit
{
    Words = 0,
    Lines = 1,
    Paragraphs = 2
}

/// <summary>Arabic/English placeholder text for mock-ups (S-C7): a Quick Open command and a "/lorem" slash command.</summary>
public interface IPlaceholderTextPort
{
    /// <summary>
    /// <paramref name="count"/> words, lines or paragraphs (1 to 200) of realistic filler in
    /// <paramref name="language"/>; the same seed gives the same text.
    /// </summary>
    string Generate(PlaceholderLanguage language, PlaceholderUnit unit, int count, int? seed = null);
}
