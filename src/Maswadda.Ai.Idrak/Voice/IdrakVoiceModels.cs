namespace Maswadda.Ai.Idrak.Voice;

/// <summary>
/// Picks the local voice and speech models the voice experiences use (S-B7, L4.13): the MMS VITS voice that speaks a
/// language (facebook/mms-tts-ara for Arabic, facebook/mms-tts-eng for English), and the sizes of model folders.
/// </summary>
public static class IdrakVoiceModels
{
    /// <summary>About the download size of one MMS VITS voice (≈36M parameters).</summary>
    public const long MmsVoiceBytes = 145L * 1024 * 1024;

    /// <summary>About the size of whisper-tiny (39M parameters).</summary>
    public const long WhisperTinyBytes = 151L * 1024 * 1024;

    /// <summary>About the size of paraphrase-multilingual-MiniLM-L12-v2 (118M parameters).</summary>
    public const long MultilingualMiniLmBytes = 471L * 1024 * 1024;

    /// <summary>About the size of Qwen3-0.6B in bfloat16.</summary>
    public const long TinyChatBytes = 1_200L * 1024 * 1024;

    private static readonly string[] WeightPatterns = ["*.safetensors", "*.gguf", "*.bin", "*.pt", "*.pth", "*.onnx"];

    /// <summary>
    /// The VITS voice for <paramref name="languageHint"/> ("ar…" or "en…"): an installed VITS model whose name carries the
    /// language (ara/arb/arabic, eng/english); otherwise the locator's default VITS model. Null when none is installed.
    /// </summary>
    public static DiscoveredIdrakModel? FindVitsModel(IdrakModelLocator locator, string? languageHint)
    {
        ArgumentNullException.ThrowIfNull(locator);
        return FindVitsModelFor(locator.DiscoverInstalledModels(), languageHint) ?? locator.FindVitsModel();
    }

    /// <summary>The VITS model among <paramref name="installed"/> whose name carries <paramref name="languageHint"/>, or null.</summary>
    public static DiscoveredIdrakModel? FindVitsModelFor(IEnumerable<DiscoveredIdrakModel> installed, string? languageHint)
    {
        ArgumentNullException.ThrowIfNull(installed);
        if (string.IsNullOrWhiteSpace(languageHint))
        {
            return null;
        }

        string[] tags = LanguageTags(languageHint);
        return installed
            .Where(m => m.Role == IdrakModelRole.SpeechVits)
            .OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(m => NameTokens(m.Name).Any(t => tags.Contains(t, StringComparer.OrdinalIgnoreCase)));
    }

    /// <summary>The name tokens that mark a voice's language.</summary>
    public static string[] LanguageTags(string languageHint)
    {
        string hint = languageHint.Trim().ToLowerInvariant();
        return hint.StartsWith("ar", StringComparison.Ordinal) ? ["ara", "arb", "arabic", "ar"]
            : hint.StartsWith("en", StringComparison.Ordinal) ? ["eng", "english", "en"]
            : [hint];
    }

    /// <summary>Bytes of a model's weight files (0 when unreadable).</summary>
    public static long WeightBytes(DiscoveredIdrakModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        try
        {
            if (File.Exists(model.Path))
            {
                return new FileInfo(model.Path).Length;
            }

            if (!Directory.Exists(model.Path))
            {
                return 0;
            }

            long total = 0;
            foreach (string pattern in WeightPatterns)
            {
                foreach (string file in Directory.EnumerateFiles(model.Path, pattern, SearchOption.TopDirectoryOnly))
                {
                    total += new FileInfo(file).Length;
                }
            }

            return total;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private static IEnumerable<string> NameTokens(string name) =>
        name.Split(['/', '\\', '-', '_', '.', ' '], StringSplitOptions.RemoveEmptyEntries);
}
