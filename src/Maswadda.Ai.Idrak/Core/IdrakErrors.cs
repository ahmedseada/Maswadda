using Idrak.Abstraction;
using Maswadda.Application.Ai;

namespace Maswadda.Ai.Idrak;

/// <summary>Idrak's errors as short messages for the user; callers log the full text.</summary>
public static class IdrakErrors
{
    /// <summary>"Speak a card failed: …", or what to do when the device has no memory left.</summary>
    public static string Failed(string feature, Exception exception) =>
        exception is ResourceLimitExceededException or InsufficientMemoryException
            ? $"{feature} can't run now: {Reason(exception)}"
            : AiGuidance.Failed(feature, exception);

    /// <summary>Why it failed, in one or two sentences.</summary>
    public static string Reason(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return exception switch
        {
            ResourceLimitExceededException =>
                $"the memory of the device is full. Close other programs that use it, or choose the CPU or a smaller model in {AiGuidance.SettingsPath}.",
            // Idrak says first what the model needs and what is free; its settings for developers follow after the semicolon.
            InsufficientMemoryException =>
                $"{exception.Message.Split("; ")[0].TrimEnd('.')}. Choose a smaller model or another device in {AiGuidance.SettingsPath}.",
            _ => exception.Message
        };
    }
}
