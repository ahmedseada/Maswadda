using Maswadda.Application.Ports;

namespace Maswadda.Infrastructure.Media;

/// <summary>
/// The microphone when Maswadda.Ai.Idrak is not registered: the capture itself is Idrak's (<c>IdrakMicrophoneCapture</c>),
/// so without it voice input and voice notes say why they cannot run.
/// </summary>
public sealed class UnavailableMicrophoneCapture : IMicrophoneCapturePort
{
    private const string Reason = "Microphone capture needs Idrak's audio capture, which this build does not have.";

    /// <inheritdoc />
    public MicrophoneAvailability CheckAvailability() => MicrophoneAvailability.Unavailable(Reason);

    /// <inheritdoc />
    public IReadOnlyList<string> GetMicrophoneNames() => [];

    /// <inheritdoc />
    public IMicrophoneStream Open(MicrophoneCaptureOptions options) => throw new InvalidOperationException(Reason);
}
