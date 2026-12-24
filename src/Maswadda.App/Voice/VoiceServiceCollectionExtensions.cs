using Microsoft.Extensions.DependencyInjection;

namespace Maswadda.App.Voice;

/// <summary>Registers the voice experiences' view models and playback (agent M2).</summary>
public static class VoiceServiceCollectionExtensions
{
    public static IServiceCollection AddMaswaddaVoiceExperiences(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<SpeechPlaybackService>();
        services.AddSingleton<NarratedTourViewModel>();
        services.AddSingleton<FlashcardQuizViewModel>();
        services.AddSingleton<ReadAloudNowViewModel>();
        services.AddSingleton<VoiceExperiencesViewModel>();
        return services;
    }
}
