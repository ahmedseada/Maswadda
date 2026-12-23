namespace Maswadda.Application.Ports;

// WAVE2-MERGE: bind to G's ports. Agent G builds the media and text utility cores behind Application ports; these are
// the minimal contracts the MCP tools maswadda_media_process and maswadda_text_utils need. At merge, either have G's
// services implement these interfaces or replace these with G's ports and adapt the two tools (one file each side).

/// <summary>What maswadda_media_process can do to a card's file.</summary>
public enum MediaProcessOperation
{
    TranscodeMp3 = 0,
    TranscodeWav16k = 1,
    Denoise = 2,
    NormalizeLoudness = 3,
    EnhanceImage = 4,
    CompactImage = 5
}

/// <summary>One processing job: read <see cref="InputPath"/>, write the result to <see cref="OutputPath"/> (always in the vault).</summary>
public sealed record MediaProcessRequest(
    string InputPath,
    string OutputPath,
    MediaProcessOperation Operation,
    ImageEnhancementPreset? Preset = null,
    double? TargetLoudnessLufs = null);

/// <summary>The written file.</summary>
public sealed record MediaProcessResult(string OutputPath, long Bytes, string? Detail = null);

/// <summary>Audio and image processing utilities (transcode, denoise, loudness, enhance, compact).</summary>
public interface IMediaProcessingPort
{
    Task<AiResult<MediaProcessResult>> ProcessAsync(MediaProcessRequest request, CancellationToken ct = default);
}

/// <summary>A located span of text.</summary>
public sealed record TextMatch(int Start, int Length, string Matched, double Score);

/// <summary>Text utilities: fuzzy find / quote locate, romanized Arabic matching, JSON repair, bidi-safe text.</summary>
public interface ITextUtilitiesPort
{
    /// <summary>Best approximate occurrences of <paramref name="query"/> (a word or a whole quote) in <paramref name="text"/>.</summary>
    IReadOnlyList<TextMatch> FuzzyFind(string text, string query, int maxResults);

    /// <summary>Arabic spans matching a romanized (Latin letters, e.g. "marhaba") query.</summary>
    IReadOnlyList<TextMatch> RomanizedArabicFind(string text, string romanizedQuery, int maxResults);

    /// <summary>The text repaired into valid JSON, or null when it cannot be.</summary>
    string? RepairJson(string text);

    /// <summary>The text with directional isolates so mixed Arabic/English renders in the right order.</summary>
    string MakeBidiSafe(string text);
}
