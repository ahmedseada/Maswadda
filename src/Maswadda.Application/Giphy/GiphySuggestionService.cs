using System.Text;
using System.Text.RegularExpressions;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Maswadda.Application.Giphy;

/// <summary>Short GIPHY search phrases and a mood proposed for some cards or a typed description.</summary>
/// <param name="Phrases">2–3 phrases of at most four words; the only text that is ever sent to GIPHY.</param>
/// <param name="Mood">One mood word, when one was found.</param>
/// <param name="FromModel">True when the local model produced it, false for the keyword fallback.</param>
/// <param name="Notice">Where the suggestion came from and, for the fallback, why the model was not used.</param>
public sealed record GiphySuggestion(IReadOnlyList<string> Phrases, string? Mood, bool FromModel, string? Notice);

/// <summary>
/// Proposes GIF search phrases with the local tiny text model (through <see cref="IAiTextAssistant"/>), falling back to
/// <see cref="GiphyKeywordExtractor"/> when AI is off, no model is installed or the reply cannot be used. Card text only
/// goes to the local model; GIPHY receives nothing but the resulting short phrase.
/// </summary>
public sealed class GiphySuggestionService
{
    /// <summary>Longest text handed to the local model (tiny models have small context windows).</summary>
    public const int MaxModelInputChars = 2000;

    internal const string Instruction =
        "Suggest 3 short GIF search phrases (1 to 3 words each) that capture the reaction, emotion or topic of the text, " +
        "and one mood word. Use English unless the text is Arabic. Reply in exactly two lines and nothing else:\n" +
        "PHRASES: phrase one | phrase two | phrase three\n" +
        "MOOD: word";

    public const string ModelNotice = "Suggested by the local text model on this PC.";

    public const string AiOffNotice =
        "AI features are off (Settings → AI), so keywords were picked without a model. Turn AI on for smarter suggestions.";

    public const string NoModelNotice =
        "No local text model is installed, so keywords were picked without a model (works on any PC). " +
        "Add a tiny chat model (about 1B parameters, runs on CPU) in Settings → AI for smarter suggestions.";

    public const string KeywordOnlyNotice = "Keywords picked without a model.";

    private readonly IAiTextAssistant? _textAssistant;
    private readonly ISettingsService? _settings;
    private readonly ILogger _logger;

    public GiphySuggestionService(
        IAiTextAssistant? textAssistant = null,
        ISettingsService? settings = null,
        ILogger<GiphySuggestionService>? logger = null)
    {
        _textAssistant = textAssistant;
        _settings = settings;
        _logger = (ILogger?)logger ?? NullLogger.Instance;
    }

    /// <summary>True when AI features are switched on, so the model will at least be tried.</summary>
    public bool IsModelEnabled
    {
        get
        {
            AppSettings? current = _settings?.Current;
            return _textAssistant is not null && current is { EnableAiFeatures: true, EnableSmartSummariesAndRewrite: true };
        }
    }

    /// <summary>Suggests phrases for the given card texts or typed description.</summary>
    public async Task<GiphySuggestion> SuggestAsync(IReadOnlyList<string> texts, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(texts);
        string combined = Combine(texts);
        if (combined.Length == 0)
        {
            return new GiphySuggestion(["trending reaction"], null, false, "Select cards or type a few words to get suggestions.");
        }

        if (_textAssistant is null)
        {
            return GiphyKeywordExtractor.Extract(combined, KeywordOnlyNotice);
        }

        if (!IsModelEnabled)
        {
            return GiphyKeywordExtractor.Extract(combined, AiOffNotice);
        }

        try
        {
            AiResult<string> reply = await _textAssistant.RewriteAsync(combined, Instruction, ct).ConfigureAwait(false);
            if (reply.IsSuccess && GiphySuggestionParser.TryParse(reply.Value!, out GiphySuggestion? parsed))
            {
                return parsed! with { Notice = ModelNotice };
            }

            string notice = reply.Status switch
            {
                AiCapabilityStatus.NotConfigured => NoModelNotice,
                AiCapabilityStatus.Failed => $"The local model could not help ({Shorten(reply.Message)}), so keywords were picked without a model.",
                _ => "The local model's reply was not usable, so keywords were picked without a model."
            };
            return GiphyKeywordExtractor.Extract(combined, notice);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "GIF suggestion via the local model failed; using keyword extraction.");
            return GiphyKeywordExtractor.Extract(combined, $"The local model failed ({Shorten(ex.Message)}), so keywords were picked without a model.");
        }
    }

    internal static string Combine(IReadOnlyList<string> texts)
    {
        var sb = new StringBuilder();
        foreach (string text in texts)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                continue;
            }

            if (sb.Length > 0)
            {
                sb.Append('\n');
            }

            sb.Append(text.Trim());
            if (sb.Length >= MaxModelInputChars)
            {
                break;
            }
        }

        return sb.Length <= MaxModelInputChars ? sb.ToString() : sb.ToString(0, MaxModelInputChars);
    }

    private static string Shorten(string? message)
    {
        string text = string.IsNullOrWhiteSpace(message) ? "unknown error" : message.Trim();
        return text.Length <= 80 ? text : text[..80] + "…";
    }
}

/// <summary>Parses and sanitizes a model reply into search phrases (tolerant of small models' formatting).</summary>
public static partial class GiphySuggestionParser
{
    public const int MaxWordsPerPhrase = 4;
    public const int MaxPhraseLength = 40;

    public static bool TryParse(string reply, out GiphySuggestion? suggestion)
    {
        suggestion = null;
        if (string.IsNullOrWhiteSpace(reply))
        {
            return false;
        }

        var phrases = new List<string>();
        string? mood = null;
        var looseLines = new List<string>();

        foreach (string rawLine in reply.Replace("\r", string.Empty).Split('\n'))
        {
            string line = rawLine.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            Match labelled = LabelRegex().Match(line);
            if (labelled.Success)
            {
                string label = labelled.Groups["label"].Value.ToLowerInvariant();
                string value = labelled.Groups["value"].Value;
                if (label.StartsWith("mood", StringComparison.Ordinal) || label is "المزاج" or "الشعور")
                {
                    mood ??= CleanPhrase(value.Split([',', '|', '،'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? value);
                }
                else
                {
                    phrases.AddRange(SplitList(value));
                }

                continue;
            }

            looseLines.Add(line);
        }

        if (phrases.Count == 0)
        {
            // Small models often answer with a bullet or numbered list, or one comma-separated line.
            foreach (string line in looseLines)
            {
                string stripped = BulletRegex().Replace(line, string.Empty);
                phrases.AddRange(stripped.Contains('|') || stripped.Contains(',') || stripped.Contains('،') ? SplitList(stripped) : [stripped]);
            }
        }

        List<string> clean = Sanitize(phrases);
        if (clean.Count == 0)
        {
            return false;
        }

        suggestion = new GiphySuggestion(clean, string.IsNullOrWhiteSpace(mood) ? null : mood, FromModel: true, Notice: null);
        return true;
    }

    /// <summary>Trims, de-duplicates and caps phrases so only short search terms can reach GIPHY.</summary>
    public static List<string> Sanitize(IEnumerable<string> phrases)
    {
        var result = new List<string>();
        foreach (string phrase in phrases)
        {
            string clean = CleanPhrase(phrase);
            if (clean.Length == 0 || clean.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length > MaxWordsPerPhrase)
            {
                continue;
            }

            if (clean.Length > MaxPhraseLength)
            {
                continue;
            }

            if (!result.Contains(clean, StringComparer.OrdinalIgnoreCase))
            {
                result.Add(clean);
            }

            if (result.Count == GiphyKeywordExtractor.MaxPhrases)
            {
                break;
            }
        }

        return result;
    }

    private static IEnumerable<string> SplitList(string value) =>
        value.Split(['|', ',', '،', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static string CleanPhrase(string value)
    {
        string text = QuoteRegex().Replace(value, " ");
        text = SpaceRegex().Replace(text, " ").Trim().Trim('.', '!', '?', ':', '-', '*').Trim();
        return text.ToLowerInvariant();
    }

    [GeneratedRegex(@"^\W*(?<label>phrases?|search(?:\s+phrases?)?|queries|mood|المزاج|الشعور|عبارات)\s*[:：\-]\s*(?<value>.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex LabelRegex();

    [GeneratedRegex(@"^\s*(?:[-*•]|\d+[.)])\s*")]
    private static partial Regex BulletRegex();

    [GeneratedRegex("[\"“”`«»#]")]
    private static partial Regex QuoteRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex SpaceRegex();
}
