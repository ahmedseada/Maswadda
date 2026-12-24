using Maswadda.Application.Ports;
using Maswadda.Application.Services.Voice;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Maswadda.Infrastructure.Media;

/// <summary>Registers the one voice input pipeline (microphone → cleanup → Idrak's live transcription).</summary>
public static class VoiceInputServiceCollectionExtensions
{
    public static IServiceCollection AddMaswaddaVoiceInput(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        // Replaced by Idrak's audio capture in Maswadda.Ai.Idrak.
        services.TryAddSingleton<IMicrophoneCapturePort, UnavailableMicrophoneCapture>();

        // Replaced by Idrak's live transcriber in Maswadda.Ai.Idrak.
        services.TryAddSingleton<ILiveTranscriptionPort, UnavailableLiveTranscription>();
        services.TryAddSingleton<IVoiceInputService, VoiceInputService>();
        return services;
    }
}
