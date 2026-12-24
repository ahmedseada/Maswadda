using Maswadda.Application.Ports;
using Maswadda.Application.Services.Voice;
using Maswadda.Infrastructure.Ai;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Maswadda.Infrastructure.Media;

/// <summary>Registers the one voice input pipeline (microphone → cleanup → pause detection → transcription).</summary>
public static class VoiceInputServiceCollectionExtensions
{
    public static IServiceCollection AddMaswaddaVoiceInput(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        // Replaced by Idrak's audio capture in Maswadda.Ai.Idrak.
        services.TryAddSingleton<IMicrophoneCapturePort, UnavailableMicrophoneCapture>();

        // Replaced by the in-memory Whisper transcriber in Maswadda.Ai.Idrak.
        services.TryAddSingleton<ISpeechClipTranscriptionPort, TranscriptionPortClipTranscriber>();
        services.TryAddSingleton<IVoiceInputService, VoiceInputService>();
        return services;
    }
}
