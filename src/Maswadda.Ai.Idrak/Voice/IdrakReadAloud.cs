using Idrak.Abstraction.Serving;
using Idrak.Audio.Abstractions;
using Maswadda.Application.Ai;
using Maswadda.Application.Ports;

namespace Maswadda.Ai.Idrak.Voice;

/// <summary>
/// Reads text aloud with Idrak: the voice speaks piece by piece (<see cref="ISpeechSynthesizer.SpeakStream"/>) into the
/// system's sound output (<see cref="AudioPlaybacks.ForThisMachine"/>), so the first piece plays while the next is made.
/// </summary>
public sealed class IdrakReadAloud : IdrakAiServiceBase, IReadAloudPort
{
    // As Idrak's own app cuts a text it speaks aloud, so the first sentences are heard while the rest is made.
    private const int PieceCharacters = 160;

    // The sound Idrak holds ahead of the speaker: a whole piece fits, so making the next one starts at once.
    private const double AheadSeconds = 30;

    private readonly IdrakVoiceHost _voices;
    private readonly IAudioPlayback? _playback;

    public IdrakReadAloud(IdrakAiContext ai, IdrakVoiceHost voices, IAudioPlayback? playback = null)
        : base(ai)
    {
        _voices = voices ?? throw new ArgumentNullException(nameof(voices));
        _playback = playback;
    }

    /// <inheritdoc />
    public Task<AiResult<string>> SpeakAsync(string text, string? languageHint = null, CancellationToken ct = default) =>
        string.IsNullOrWhiteSpace(text)
            ? Task.FromResult(AiResult<string>.Fail("Text to speak cannot be empty."))
            : RunAsync<string>(AiFeatureId.TextToSpeech, null, async run =>
            {
                DiscoveredIdrakModel voice = IdrakVoiceModels.FindVitsModelFor(Ai.Locator.DiscoverInstalledModels(), languageHint) ?? run.Model!;
                try
                {
                    using ModelHost<ISpeechSynthesizer>.Lease lease = await Task.Run(() => _voices.Acquire(voice.Path), ct).ConfigureAwait(false);
                    using IAudioOutput output = (_playback ?? AudioPlaybacks.ForThisMachine()).Open(new AudioPlaybackOptions { BufferSeconds = AheadSeconds });

                    // Closing the output stops the sound at once, also while the next piece is being made.
                    using CancellationTokenRegistration stop = ct.Register(() => _ = Task.Run(output.Dispose));
                    var options = new SpeechSynthesisOptions { MaxCharacters = PieceCharacters };
                    await foreach (AudioData piece in lease.Model.SpeakStream(SpokenNumbers.KeepDecimals(text.Trim()), options, ct).ConfigureAwait(false))
                    {
                        await output.WriteAsync(piece, ct).ConfigureAwait(false);
                    }

                    await output.DrainAsync(ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (ct.IsCancellationRequested && (ex is OperationCanceledException or ObjectDisposedException))
                {
                    // Stopped by the user: the read ends here.
                }

                return AiResult<string>.Ok(voice.Name);
            }, ct);
}
