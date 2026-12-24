using Maswadda.Application.Ai;
using Maswadda.Application.Ports;

namespace Maswadda.Ai.Idrak;

/// <summary>Reports whether local AI can run here: AI is on and a chat model is installed.</summary>
public sealed class IdrakCapabilitiesService : IAiCapabilities
{
    private readonly IAiFeatureReadinessPort _readiness;

    public IdrakCapabilitiesService(IAiFeatureReadinessPort readiness)
    {
        _readiness = readiness ?? throw new ArgumentNullException(nameof(readiness));
    }

    /// <inheritdoc />
    public bool IsConfigured => _readiness.Check(AiFeatureId.Summarize).CanRun;

    /// <inheritdoc />
    public string ProviderName => "Idrak (Local AI)";
}
