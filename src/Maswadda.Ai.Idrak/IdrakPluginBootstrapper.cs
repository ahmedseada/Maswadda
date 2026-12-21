using Idrak.Audio.Plugins;
using Idrak.Text.Plugins;
using Idrak.Vision.Plugins;
using Microsoft.Extensions.Logging;

namespace Maswadda.Ai.Idrak;

/// <summary>
/// Ensures Idrak text, vision, and audio plugin families are registered once in a thread-safe manner.
/// </summary>
public static class IdrakPluginBootstrapper
{
    private static readonly Lock Gate = new();
    private static bool s_registered;

    /// <summary>Registers all Idrak plugin families (Text, Vision, Audio) if not already registered.</summary>
    public static void EnsureRegistered(ILogger? logger = null)
    {
        if (s_registered)
        {
            return;
        }

        lock (Gate)
        {
            if (s_registered)
            {
                return;
            }

            try
            {
                TextPlugins.RegisterAll();
                VisionPlugins.RegisterAll();
                AudioPlugins.RegisterAll();
                s_registered = true;
            }
            catch (Exception ex)
            {
                logger?.LogWarning(ex, "Failed to register one or more Idrak plugin families.");
            }
        }
    }
}
