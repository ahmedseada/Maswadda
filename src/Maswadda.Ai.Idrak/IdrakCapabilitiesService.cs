using Maswadda.Application.Ports;

namespace Maswadda.Ai.Idrak;

/// <summary>Reports active Idrak local AI availability to the UI.</summary>
public sealed class IdrakCapabilitiesService : IAiCapabilities
{
    private readonly ISettingsService _settingsService;
    private readonly IdrakModelLocator _modelLocator;

    public IdrakCapabilitiesService(ISettingsService settingsService, IdrakModelLocator modelLocator)
    {
        _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
        _modelLocator = modelLocator ?? throw new ArgumentNullException(nameof(modelLocator));
    }

    /// <inheritdoc />
    public bool IsConfigured =>
        _settingsService.Current.EnableAiFeatures && _modelLocator.DiscoverInstalledModels().Count > 0;

    /// <inheritdoc />
    public string ProviderName => "Idrak (Local AI)";
}
