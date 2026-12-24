using Idrak.Audio.Abstractions;
using Maswadda.Ai.Idrak;
using Maswadda.Application.Models;
using Xunit;

namespace Maswadda.Tests.Voice;

/// <summary>How recordings are transcribed: Idrak's no-speech check is on for plain text and for timestamps.</summary>
[Trait("Category", "Voice")]
public sealed class FileTranscriptionOptionsTests
{
    private static ScriptedRecognizer Recognizer(params string[] languages) =>
        new((_, _) => (string.Empty, null)) { Languages = languages.ToHashSet() };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SilenceIsLeftOut_WithAndWithoutTimestamps(bool timestamps)
    {
        TranscriptionOptions options = IdrakAudioTranscriptionService.FileOptions(Recognizer("ar", "en"), AppSettings.Default, timestamps);

        Assert.Equal(timestamps, options.Timestamps);
        Assert.Equal(0.6f, options.NoSpeechThreshold);
        Assert.Equal(0f, options.LogProbThreshold); // the no-speech check alone decides
        Assert.Empty(options.TemperatureFallback);  // any segment would be sampled again with that threshold
        Assert.Equal("transcribe", options.Task);
    }

    [Fact]
    public void ArabicIsAskedFor_OnlyWhenPreferred_AndKnownToTheModel()
    {
        AppSettings arabic = AppSettings.Default with { DefaultRtlText = true };

        TranscriptionOptions options = IdrakAudioTranscriptionService.FileOptions(Recognizer("ar", "en"), arabic, timestamps: false);
        Assert.Equal("ar", options.Language);
        Assert.NotNull(options.Prompt);

        TranscriptionOptions englishOnly = IdrakAudioTranscriptionService.FileOptions(Recognizer("en"), arabic, timestamps: false);
        Assert.Null(englishOnly.Language);
        Assert.Null(englishOnly.Prompt);
        Assert.Null(IdrakAudioTranscriptionService.FileOptions(Recognizer("ar", "en"), AppSettings.Default with { DefaultRtlText = false }, timestamps: false).Language);
    }
}
