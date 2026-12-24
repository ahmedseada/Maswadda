using Maswadda.Application.Models;
using Maswadda.Application.Ports;

namespace Maswadda.Infrastructure.Media;

/// <summary>
/// Live transcription when Maswadda.Ai.Idrak is not registered: the transcription itself is Idrak's
/// (<c>IdrakLiveTranscriber</c>), so without it voice input says why it cannot run.
/// </summary>
public sealed class UnavailableLiveTranscription : ILiveTranscriptionPort
{
    private const string Reason = "Voice input needs Idrak's live transcription, which this build does not have.";

    /// <inheritdoc />
    public VoiceReadiness CheckReadiness() => VoiceReadiness.Blocked(Reason, null);

    /// <inheritdoc />
    public IAsyncEnumerable<LiveTranscriptionUpdate> TranscribeAsync(
        IAsyncEnumerable<byte[]> pcm16Blocks,
        int sampleRate,
        int channels,
        VoiceLanguage language,
        CancellationToken ct = default) => throw new LiveTranscriptionException(Reason);
}
