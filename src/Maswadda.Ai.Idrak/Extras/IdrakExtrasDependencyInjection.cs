using Maswadda.Application.Ports;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Maswadda.Ai.Idrak.Extras;

/// <summary>Registers the model-free Idrak "extras" (idrak-capabilities.md Part 2), replacing the Infrastructure fallbacks.</summary>
public static class IdrakExtrasDependencyInjection
{
    public static IServiceCollection AddMaswaddaIdrakExtras(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        // Text (S-C1…S-C7)
        services.TryAddSingleton<IdrakTextSearchService>();
        services.TryAddSingleton<IdrakTextToolsService>();
        services.Replace(ServiceDescriptor.Singleton<ITextSearchMatcherPort>(sp => sp.GetRequiredService<IdrakTextSearchService>()));
        services.Replace(ServiceDescriptor.Singleton<IBidiTextPort>(sp => sp.GetRequiredService<IdrakTextToolsService>()));
        services.Replace(ServiceDescriptor.Singleton<ITextCleanerPort>(sp => sp.GetRequiredService<IdrakTextToolsService>()));
        services.Replace(ServiceDescriptor.Singleton<IJsonRepairPort>(sp => sp.GetRequiredService<IdrakTextToolsService>()));
        services.Replace(ServiceDescriptor.Singleton<ITemplateRenderPort>(sp => sp.GetRequiredService<IdrakTextToolsService>()));
        services.Replace(ServiceDescriptor.Singleton<IPlaceholderTextPort>(sp => sp.GetRequiredService<IdrakTextToolsService>()));

        // Audio (S-B1…S-B4)
        services.TryAddSingleton<IdrakAudioToolsService>();
        services.Replace(ServiceDescriptor.Singleton<IAudioEnhancePort>(sp => sp.GetRequiredService<IdrakAudioToolsService>()));
        services.Replace(ServiceDescriptor.Singleton<ILiveAudioCleanupPort>(sp => sp.GetRequiredService<IdrakAudioToolsService>()));
        services.Replace(ServiceDescriptor.Singleton<IAudioClipEditorPort>(sp => sp.GetRequiredService<IdrakAudioToolsService>()));
        services.Replace(ServiceDescriptor.Singleton<ISpectrogramPort, IdrakSpectrogramService>());
        services.Replace(ServiceDescriptor.Singleton<IPcmAudioCodecPort, IdrakPcmAudioCodec>());
        services.TryAddSingleton<ISubtitleWriterPort, IdrakSubtitleWriter>();

        // Images and fonts (S-E1…S-E3)
        services.TryAddSingleton<IdrakImageToolsService>();
        services.Replace(ServiceDescriptor.Singleton<IImageSmartInvertPort>(sp => sp.GetRequiredService<IdrakImageToolsService>()));
        services.Replace(ServiceDescriptor.Singleton<ITextStickerPort>(sp => sp.GetRequiredService<IdrakImageToolsService>()));
        services.Replace(ServiceDescriptor.Singleton<IFontPreviewPort>(sp => sp.GetRequiredService<IdrakImageToolsService>()));

        // Device fit (S-F1…S-F3)
        services.Replace(ServiceDescriptor.Singleton<IModelFitAdvisorPort, IdrakModelFitAdvisor>());
        services.Replace(ServiceDescriptor.Singleton<IEcoModePort, IdrakEcoModeService>());
        services.Replace(ServiceDescriptor.Singleton<IAiDoctorPort, IdrakAiDoctorService>());

        return services;
    }
}
