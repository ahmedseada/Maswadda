using Idrak.Audio;
using Idrak.Audio.Abstractions;
using Maswadda.Application.Ports;

namespace Maswadda.Ai.Idrak.Extras;

/// <summary><see cref="ISubtitleWriterPort"/> on Idrak's <see cref="Subtitles.Vtt"/>.</summary>
public sealed class IdrakSubtitleWriter : ISubtitleWriterPort
{
    /// <inheritdoc />
    public string Vtt(IReadOnlyList<SubtitleCue> cues)
    {
        ArgumentNullException.ThrowIfNull(cues);
        TranscriptSegment[] segments = [.. cues.Select(c => new TranscriptSegment(c.Start.TotalSeconds, c.End.TotalSeconds, c.Text, 0f, []))];
        var stats = new TranscriptionStats(TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero, 0, segments.Length, 1);
        return Subtitles.Vtt(new Transcription(string.Empty, null, segments, stats));
    }
}
