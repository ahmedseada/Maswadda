using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Idrak.Abstraction.Text;
using Idrak.Imaging.Shaping;
using Idrak.Text;
using Idrak.Text.Abstractions;
using Maswadda.Application.Ports;
using Microsoft.Extensions.Logging;

namespace Maswadda.Ai.Idrak.Extras;

/// <summary>
/// Model-free text tools on Idrak: bidi-safe and pre-shaped copies (S-C2, <see cref="Bidi"/>,
/// <see cref="ArabicPresentationForms"/>), the paste cleaner (S-C6, <see cref="UnicodeNormalization"/>), JSON repair
/// (S-C4, <see cref="JsonRepairs"/>), Jinja template cards (S-C5, <see cref="JinjaTemplate"/>) and placeholder text
/// (S-C7, <see cref="RandomTextSources"/>).
/// </summary>
public sealed class IdrakTextToolsService : IBidiTextPort, ITextCleanerPort, IJsonRepairPort, ITemplateRenderPort, IPlaceholderTextPort
{
    private const char Lrm = '\u200E', Rlm = '\u200F', Lri = '\u2066', Rli = '\u2067', Pdi = '\u2069';

    private static readonly JinjaOptions TemplateLimits = new() { MaxSteps = 2_000_000, MaxOutputChars = 2_000_000 };

    private static readonly JsonWriterOptions IndentedWriter = new()
    {
        Indented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly JsonSerializerOptions NodeWriter = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly JsonSerializerOptions CompactNodeWriter = new()
    {
        WriteIndented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly ILogger<IdrakTextToolsService> _logger;

    public IdrakTextToolsService(ILogger<IdrakTextToolsService> logger)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    // ---- S-C2: bidi-safe and pre-shaped copies ---------------------------------------------------------------

    /// <inheritdoc />
    public bool ContainsRightToLeft(string text) => !string.IsNullOrEmpty(text) && IdrakArabicText.ContainsRightToLeft(text);

    /// <inheritdoc />
    public string ToBidiSafe(string text, bool? rightToLeft = null)
    {
        if (!ContainsRightToLeft(text))
        {
            return text ?? string.Empty;
        }

        return MapLines(text, line =>
        {
            (byte[] levels, _, bool rtl) = Bidi.Resolve(line, rightToLeft);
            int paragraph = rtl ? 1 : 0;
            var builder = new StringBuilder(line.Length + 8);
            builder.Append(rtl ? Rlm : Lrm);

            int i = 0;
            while (i < line.Length)
            {
                if (levels[i] <= paragraph)
                {
                    builder.Append(line[i]);
                    i++;
                    continue;
                }

                int runStart = i;
                int lowest = levels[i];
                while (i < line.Length && levels[i] > paragraph)
                {
                    lowest = Math.Min(lowest, levels[i]);
                    i++;
                }

                builder.Append((lowest & 1) == 1 ? Rli : Lri);
                builder.Append(line, runStart, i - runStart);
                builder.Append(Pdi);
            }

            return builder.ToString();
        });
    }

    /// <inheritdoc />
    public string ToPreShaped(string text, bool? rightToLeft = null)
    {
        if (string.IsNullOrEmpty(text) || !ContainsRightToLeft(text))
        {
            return text ?? string.Empty;
        }

        return MapLines(text, line =>
        {
            string shaped = ArabicPresentationForms.Shape(line);
            (byte[] levels, _, _) = Bidi.Resolve(shaped, rightToLeft);
            sbyte[] signed = Array.ConvertAll(levels, l => (sbyte)l);
            int[] order = Bidi.VisualOrder(signed);

            var visual = new StringBuilder(shaped.Length);
            foreach (int logical in order)
            {
                char c = shaped[logical];
                visual.Append((levels[logical] & 1) == 1 && !char.IsSurrogate(c) ? (char)Bidi.Mirror(c) : c);
            }

            // Reordering reverses UTF-16 surrogate pairs inside right-to-left runs; put them back in order.
            for (int k = 0; k + 1 < visual.Length; k++)
            {
                if (char.IsLowSurrogate(visual[k]) && char.IsHighSurrogate(visual[k + 1]))
                {
                    (visual[k], visual[k + 1]) = (visual[k + 1], visual[k]);
                    k++;
                }
            }

            return visual.ToString();
        });
    }

    /// <summary>Applies <paramref name="map"/> to each line, keeping the line breaks as they were.</summary>
    private static string MapLines(string text, Func<string, string> map)
    {
        var builder = new StringBuilder(text.Length + 16);
        int start = 0;
        for (int i = 0; i <= text.Length; i++)
        {
            bool end = i == text.Length;
            if (!end && text[i] is not ('\n' or '\r' or '\u2028' or '\u2029'))
            {
                continue;
            }

            if (i > start)
            {
                builder.Append(map(text[start..i]));
            }

            if (!end)
            {
                builder.Append(text[i]);
            }

            start = i + 1;
        }

        return builder.ToString();
    }

    // ---- S-C6: paste cleaner ----------------------------------------------------------------------------------

    /// <inheritdoc />
    public TextCleanResult Clean(string text, TextCleanOptions options = TextCleanOptions.Default)
    {
        var fixes = new Dictionary<TextCleanOptions, int>();
        if (string.IsNullOrEmpty(text) || options == TextCleanOptions.None)
        {
            return new TextCleanResult(text ?? string.Empty, fixes);
        }

        void Count(TextCleanOptions kind, int amount = 1) => fixes[kind] = fixes.GetValueOrDefault(kind) + amount;

        var builder = new StringBuilder(text.Length);
        foreach (Rune rune in text.EnumerateRunes())
        {
            int cp = rune.Value;
            TextCleanOptions? kind = Classify(cp);
            if (kind is { } k && options.HasFlag(k))
            {
                Count(k);
                if (k == TextCleanOptions.OddSpaces)
                {
                    builder.Append(' ');
                }
                else if (k == TextCleanOptions.LineEnds)
                {
                    builder.Append('\n');
                }

                continue;
            }

            builder.Append(rune.ToString());
        }

        string result = builder.ToString();
        if (options.HasFlag(TextCleanOptions.LineEnds))
        {
            result = FixLineEnds(result, out int fixedEnds);
            if (fixedEnds > 0)
            {
                Count(TextCleanOptions.LineEnds, fixedEnds);
            }
        }

        if (options.HasFlag(TextCleanOptions.ComposeCharacters) && !UnicodeNormalization.IsNormalized(result, NormalizationForm.FormC))
        {
            string composed = UnicodeNormalization.Normalize(result, NormalizationForm.FormC);
            Count(TextCleanOptions.ComposeCharacters, Math.Max(1, result.Length - composed.Length));
            result = composed;
        }

        return new TextCleanResult(result, fixes);
    }

    /// <summary>Which fix applies to a code point, or null for none.</summary>
    private static TextCleanOptions? Classify(int cp) => cp switch
    {
        0xFEFF => TextCleanOptions.ByteOrderMarks,
        0x200B or 0x2060 or 0x00AD or 0x180E or 0x034F or (>= 0x2061 and <= 0x2064) or (>= 0xFFF9 and <= 0xFFFB) => TextCleanOptions.InvisibleCharacters,
        0x00A0 or 0x1680 or (>= 0x2000 and <= 0x200A) or 0x202F or 0x205F or 0x3000 => TextCleanOptions.OddSpaces,
        0x0640 => TextCleanOptions.Tatweel,
        0x200E or 0x200F or 0x061C or (>= 0x202A and <= 0x202E) or (>= 0x2066 and <= 0x2069) => TextCleanOptions.BidiControls,
        0x2028 or 0x2029 or 0x0085 => TextCleanOptions.LineEnds,
        '\t' or '\n' or '\r' => null,
        (>= 0x00 and <= 0x1F) or 0x7F or (>= 0x80 and <= 0x9F) => TextCleanOptions.ControlCharacters,
        _ => null,
    };

    /// <summary>"\r\n" and lone "\r" become "\n"; spaces and tabs before a line end are removed.</summary>
    private static string FixLineEnds(string text, out int fixes)
    {
        fixes = 0;
        var builder = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\r')
            {
                TrimTrailing(builder, ref fixes);
                builder.Append('\n');
                fixes++;
                if (i + 1 < text.Length && text[i + 1] == '\n')
                {
                    i++;
                }

                continue;
            }

            if (c == '\n')
            {
                TrimTrailing(builder, ref fixes);
            }

            builder.Append(c);
        }

        TrimTrailing(builder, ref fixes);
        return builder.ToString();

        static void TrimTrailing(StringBuilder b, ref int count)
        {
            bool trimmed = false;
            while (b.Length > 0 && b[^1] is ' ' or '\t')
            {
                b.Length--;
                trimmed = true;
            }

            if (trimmed)
            {
                count++;
            }
        }
    }

    // ---- S-C4: JSON repair ------------------------------------------------------------------------------------

    /// <inheritdoc />
    public bool IsValidJson(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        try
        {
            using JsonDocument _ = JsonDocument.Parse(text);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <inheritdoc />
    public JsonRepairOutcome Repair(string text, bool indent = true)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return new JsonRepairOutcome(false, false, text ?? string.Empty, "The text is empty.");
        }

        string? strictError;
        try
        {
            using JsonDocument document = JsonDocument.Parse(text);
            return new JsonRepairOutcome(true, false, indent ? Indent(document.RootElement) : text);
        }
        catch (JsonException ex)
        {
            strictError = ex.Message;
        }

        try
        {
            IdrakPluginBootstrapper.EnsureRegistered(_logger);
            JsonRepairResult? repaired = JsonRepairs.Parse(text, JsonRepairs.Lenient);
            if (repaired?.Json is { } node)
            {
                return new JsonRepairOutcome(true, true, node.ToJsonString(indent ? NodeWriter : CompactNodeWriter));
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogDebug(ex, "Lenient JSON repair failed.");
        }

        return new JsonRepairOutcome(false, false, text, $"Could not repair the JSON: {strictError}");
    }

    private static string Indent(JsonElement element)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, IndentedWriter))
        {
            element.WriteTo(writer);
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    // ---- S-C5: Jinja template cards ---------------------------------------------------------------------------

    /// <inheritdoc />
    public TemplateRenderOutcome Validate(string template)
    {
        try
        {
            _ = JinjaTemplate.Parse(template ?? string.Empty, "template card");
            return new TemplateRenderOutcome(true, string.Empty);
        }
        catch (Exception ex) when (ex is FormatException or InvalidOperationException or ArgumentException)
        {
            return new TemplateRenderOutcome(false, string.Empty, ex.Message);
        }
    }

    /// <inheritdoc />
    public TemplateRenderOutcome Render(string template, IReadOnlyDictionary<string, object?> variables)
    {
        ArgumentNullException.ThrowIfNull(variables);
        try
        {
            JinjaTemplate parsed = JinjaTemplate.Parse(template ?? string.Empty, "template card");
            return new TemplateRenderOutcome(true, parsed.Render(variables, TemplateLimits));
        }
        catch (Exception ex) when (ex is FormatException or InvalidOperationException or ArgumentException or KeyNotFoundException or InvalidCastException)
        {
            return new TemplateRenderOutcome(false, string.Empty, ex.Message);
        }
    }

    // ---- S-C7: placeholder text -------------------------------------------------------------------------------

    /// <inheritdoc />
    public string Generate(PlaceholderLanguage language, PlaceholderUnit unit, int count, int? seed = null)
    {
        int n = Math.Clamp(count, 1, 200);
        int actualSeed = seed ?? Random.Shared.Next();
        var random = new Random(actualSeed);
        IRandomTextSource source = RandomTextSources.Get(language == PlaceholderLanguage.Arabic ? "ar" : "en");
        var options = new RandomTextOptions
        {
            Seed = actualSeed,
            NativeDigits = 0,
            Diacritics = 0,
            Punctuation = 0.3,
        };

        string Sentence(int words) => Capitalize(source.Line(random, words, options).Trim());

        return unit switch
        {
            PlaceholderUnit.Words => source.Line(random, n, options with { Punctuation = 0 }).Trim(),
            PlaceholderUnit.Lines => string.Join("\n", Enumerable.Range(0, n).Select(_ => Sentence(random.Next(6, 15)))),
            _ => string.Join("\n\n", Enumerable.Range(0, n).Select(_ =>
                string.Join(" ", Enumerable.Range(0, random.Next(3, 7)).Select(_ => EndSentence(Sentence(random.Next(6, 15))))))),
        };

        static string Capitalize(string s) => s.Length > 0 && char.IsLower(s[0]) ? char.ToUpperInvariant(s[0]) + s[1..] : s;

        static string EndSentence(string s) => s.Length == 0 || char.IsPunctuation(s[^1]) ? s : s + ".";
    }
}
