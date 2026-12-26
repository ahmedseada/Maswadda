using System.ComponentModel;
using System.Diagnostics;

namespace Maswadda.App.Services;

/// <summary>Opens an address in the user's browser. Windows takes a moment to find and start one, so not on the window's thread.</summary>
public static class Browser
{
    /// <summary>Callers pass only checked addresses.</summary>
    public static void Open(string address) => _ = Task.Run(() =>
    {
        try
        {
            Process.Start(new ProcessStartInfo(address) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            // No default browser: nothing to open.
        }
    });
}
