using Maswadda.App.ViewModels;
using Maswadda.Application.Ports;
using Maswadda.Application.Services.Voice;
using Microsoft.Extensions.DependencyInjection;

namespace Maswadda.App.Services.Voice;

/// <summary>Registers voice input's UI side: command routing, the indicator/hotkey view model and the settings panel.</summary>
public static class VoiceUiServiceCollectionExtensions
{
    public static IServiceCollection AddMaswaddaVoiceUi(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        // WAVE2-MERGE: F's action registry and B1's Quick Open replace this adapter; K2 registers IVoiceCommandPlanner.
        services.AddSingleton<QuickOpenVoiceActionSource>();
        services.AddSingleton<IVoiceActionSource>(sp => sp.GetRequiredService<QuickOpenVoiceActionSource>());
        services.AddSingleton<IVoiceQuickOpenPort>(sp => sp.GetRequiredService<QuickOpenVoiceActionSource>());
        services.AddSingleton<IVoiceCommandRouter, VoiceCommandRouter>();

        services.AddSingleton<VoiceInputViewModel>();
        services.AddSingleton<VoiceSettingsViewModel>();
        return services;
    }
}
